using PhotoGallery.Core;
using PhotoGallery.Core.Library;
using PhotoGallery.Core.Music;
using PhotoGallery.Core.Slideshow;
using static PhotoGallery.Core.Localization.Strings;

namespace PhotoGallery.App.ViewModels;

/// <summary>
/// The mood of the user's own songs: the mood model (downloaded once when the user agrees), the quiet background job
/// that listens to each song, and the choice of songs that suit the mood of a show's photos.
/// </summary>
public sealed partial class MainViewModel
{
    // a property, not a field: static fields of the parts of this class start in file order, and DataFolder must exist first
    private static string ClapModelFolder => ClapModel.DefaultFolder(DataFolder);
    private static readonly Lazy<MoodSet> s_moods = new(() => MoodSet.Load(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "music", "moods.json")));
    private bool _findingMoods;
    private bool _findMoodsAgain;
    private int _moodsDone;
    private int _moodsToDo;
    private float[][]? _moodPromptVectors;
    private readonly HashSet<string> _recentSongs = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _openers = []; // the song each show of this session began with, oldest first

    public static bool IsClapModelInstalled => ClapModel.IsInstalled(ClapModelFolder);

    /// <summary>Downloads the mood model once (about 80 MB); progress is a fraction from 0 to 1. The mood search starts when it is there.</summary>
    public async Task<bool> DownloadClapModelAsync(IProgress<double>? shown = null, CancellationToken cancel = default)
    {
        try
        {
            await ClapModel.DownloadAsync(ClapModelFolder, shown, cancellationToken: cancel);
            _ = FindMoodsAsync();
            return true;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or TaskCanceledException)
        {
            ErrorMessage = Tr("The AI model could not be downloaded ({0}). Check the internet connection and try again.", ex.Message);
            return false;
        }
    }

    /// <summary>Listens to the songs in the music index that have no mood yet, quietly and one song at a time among the other background jobs.</summary>
    public async Task FindMoodsAsync()
    {
        if (!IsClapModelInstalled || !MusicIndexHasFiles())
            return;
        if (_findingMoods)
        {
            _findMoodsAgain = true;
            return;
        }
        _findingMoods = true;
        try
        {
            do
            {
                _findMoodsAgain = false;
                _ = WarmMoodPromptsAsync();
                if (await Task.Run(() => MusicIndex.GetWithoutMood().Count) == 0)
                    break;
                // Loaded now and then held only for each song, as for the beats.
                ClapFinder Load() => ClapFinder.Load(ClapModel.ModelPath(ClapModelFolder), ModelThreads.ForBackground);
                await Task.Run(() => _moodFinder.Use(Load).Dispose());
                await MoodScanner.ScanAsync(MusicIndex, (samples, token) =>
                    {
                        using var finder = _moodFinder.Use(Load);
                        return finder.Model.Embed(samples, token);
                    }, new WindowsAudioDecoder(),
                    async () => await BackgroundTurnAsync(),
                    (n, total) =>
                    {
                        _moodsDone = n;
                        _moodsToDo = total;
                        ShowBackground("moods", ProgressLabel.Of(Tr("Listening to songs"), n, total));
                    });
            }
            while (_findMoodsAgain);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException
                                       or Microsoft.ML.OnnxRuntime.OnnxRuntimeException or OperationCanceledException)
        {
            App.Trace($"moods: {ex.Message}");
        }
        finally
        {
            _moodsDone = _moodsToDo = 0;
            ShowBackground("moods", null);
            _findingMoods = false;
        }
    }

    /// <summary>The line under the music folders: whether the mood finder is there and how many songs have their mood.</summary>
    public async Task<string> MoodStatusTextAsync()
    {
        if (!IsClapModelInstalled)
            return Tr("Slideshows pick your songs by the mood of the photos once the mood finder is installed.");
        if (_findingMoods && _moodsToDo > 0)
            return ProgressLabel.Of(Tr("Listening to songs"), _moodsDone, _moodsToDo);
        var left = await Task.Run(() => MusicIndex.GetWithoutMood().Count);
        return left == 0 ? Tr("Slideshows pick your songs by the mood of the photos.") : Tr("{0:N0} songs wait for their mood to be found.", left);
    }

    /// <summary>
    /// Works out (in the background) what the moods' photo phrases look like to the tagging model, which the photo side
    /// needs; a show started before that falls back to a shuffle once.
    /// </summary>
    private async Task WarmMoodPromptsAsync()
    {
        if (_moodPromptVectors is not null || !IsTagModelInstalled || s_moods.Value.Moods.Count == 0)
            return;
        try
        {
            using var tagger = await UseTaggerAsync();
            var prompts = s_moods.Value.Moods.Select(m => m.PhotoPrompt).ToList();
            _moodPromptVectors = await Task.Run(() => tagger.Model.EmbedTexts(prompts));
        }
        catch (Exception ex) when (ex is Microsoft.ML.OnnxRuntime.OnnxRuntimeException or IOException or InvalidDataException)
        {
            App.Trace($"mood prompts: {ex.Message}");
        }
    }

    /// <summary>The mood of the slides' photos, or null (with the reason noted) when it can't be told.</summary>
    private MoodProfile? PhotoMood(IReadOnlyList<Slide> slides)
    {
        if (slides.Count == 0)
            return null;
        if (!IsClapModelInstalled)
        {
            _whyShuffle = Tr("the mood finder is not installed (Settings › Slideshow)");
            return null;
        }
        if (_moodPromptVectors is null)
        {
            App.Trace("slideshow mood: shuffled, the mood finder is still getting ready");
            _whyShuffle = IsTagModelInstalled
                ? Tr("matching by mood was still getting ready; the next show can use it")
                : Tr("the automatic tagging model is not installed");
            _ = WarmMoodPromptsAsync();
            return null;
        }
        var moods = s_moods.Value;
        var step = Math.Max(1, slides.Count / 80);
        var pictures = new List<float[]>();
        for (var i = 0; i < slides.Count; i += step)
            if (_index.GetPictureVector(slides[i].Path) is { } v)
                pictures.Add(v);
        var photos = MoodProfile.FromPhotos(pictures, _moodPromptVectors);
        if (photos.Shares.Count == 0)
        {
            App.Trace($"slideshow mood: shuffled, no analysed photos among {slides.Count}");
            _whyShuffle = Tr("these photos have not been analysed by automatic tagging yet");
            return null;
        }
        return photos;
    }

    /// <summary>
    /// The own songs that suit the mood of these slides: from the pictures' vectors the tagging model made earlier (a
    /// sample of up to 80 photos). Empty when something is missing (mood model, moods not found yet, no picture
    /// vectors); the caller then shuffles.
    /// </summary>
    private MusicPlan MoodPlan(IReadOnlyList<Slide> slides, int seed, bool withBuiltIn, IReadOnlyDictionary<string, NameMatch> names)
    {
        if (PhotoMood(slides) is not { } photos)
            return MusicPlan.None;
        var moods = s_moods.Value;
        var embeddings = MusicIndex.GetMoods();
        var songs = MusicIndex.GetUsable().Where(t => embeddings.ContainsKey(t.Path) && File.Exists(t.Path))
            .Select(t => (t, moods.ProfileOf(embeddings[t.Path])));
        var years = slides.Select(s => s.Taken?.Year).Where(y => y is not null).Select(y => y!.Value).OrderBy(y => y).ToList();
        var seconds = slides.Count * SlideshowPhotoTime.TotalSeconds;
        var moodIds = moods.Moods.Select(m => m.Id).ToList();
        var scored = MoodChooser.RankScored(photos, songs, moodIds, years.Count > 0 ? years[years.Count / 2] : null,
                                            seconds, _recentSongs, seed, int.MaxValue);
        // The best by score, and every song named after the show however it scores.
        scored = scored.Where((r, i) => i < OwnMusic.Candidates || names.ContainsKey(OwnMusic.ToSong(r.Track).Id)).ToList();
        // The built-in songs compete on mood too (their vectors ship with the app), so a calm trip may get a built-in song
        // when it suits better than anything in the music folder.
        var built = withBuiltIn
            ? MoodChooser.RankBuiltIn(photos, MusicSource.Tracks.Where(t => MusicSource.PathOf(t) is not null && !t.Pending && moods.BuiltInSongs.ContainsKey(t.Id))
                .Select(t => (t, moods.ProfileOf(moods.BuiltInSongs[t.Id]))), moodIds, seed, OwnMusic.Candidates)
            : [];
        var ownFits = scored.Select(r => (OwnMusic.ToSong(r.Track), r.Fit)).ToList();
        var best = Math.Max(ownFits.Count > 0 ? ownFits.Max(x => x.Fit) : 0, built.Count > 0 ? built.Max(x => x.Fit) : 0);
        var named = NamedSongs(MusicIndex.GetUsable().Where(t => !embeddings.ContainsKey(t.Path)), names);
        if (best < MoodChooser.GoodFit * 0.5f)
        {
            App.Trace($"slideshow mood: shuffled, best fit only {best:0.00} of {ownFits.Count} own songs with a mood");
            _whyShuffle = ownFits.Count == 0
                ? Tr("the moods of your songs have not been found yet")
                : Tr("no song’s mood suits these photos well enough");
            return MusicPlan.None;
        }
        var ranked = SongNames.Boost(ownFits, built, names);
        var merged = SongNames.Order(ranked, named, new Random(seed), _openers);
        if (SlideshowWhySong)
        {
            // Best fit first, own songs ahead of built-in ones among equals; the note puts the song that plays on top.
            var entries = scored.Select(r => new WhyEntry(r.Track.Title, true, r.Fit, r.Parts, r.Mood, OwnMusic.ToSong(r.Track).Id))
                .Concat(built.Select(b => new WhyEntry(b.Song.Title, false, b.Fit, null, moods.ProfileOf(moods.BuiltInSongs[b.Song.Id]), b.Song.Id)))
                .OrderByDescending(e => e.Fit).ToList();
            _why = entries;
            _whyPhotos = photos;
        }
        var reason = MusicReason.OwnMusic; // "chosen by mood": built-in and own songs mixed
        return new MusicPlan(merged, reason, SongNames.OpensByName(merged, ranked, named, names));
    }
}
