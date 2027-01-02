using PhotoGallery.Core.Music;
using PhotoGallery.Core.Slideshow;
using static PhotoGallery.Core.Localization.Strings;

namespace PhotoGallery.App.ViewModels;

/// <summary>Own songs whose title, album or folder names the show's place or theme.</summary>
public partial class MainViewModel
{
    /// <summary>The songs of the last show's plan that are named after it, by song id (also for the "why this song" note).</summary>
    private IReadOnlyDictionary<string, NameMatch> _nameMatches = new Dictionary<string, NameMatch>();

    private IReadOnlyDictionary<string, NameMatch> NameMatches(IReadOnlyList<Slide> slides)
    {
        try
        {
            _nameMatches = SongNames.Find(ShowSubjects.Of(slides, HomeCountry()), MusicIndex.GetUsable());
        }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException)
        {
            App.Trace($"slideshow song names: {ex.Message}");
        }
        return _nameMatches;
    }

    /// <summary>The songs of <paramref name="tracks"/> named after the show whose file is there.</summary>
    private static List<Song> NamedSongs(IEnumerable<MusicTrack> tracks, IReadOnlyDictionary<string, NameMatch> names)
        => tracks.Where(t => t.Seconds > 1 && names.ContainsKey(OwnMusic.ToSong(t).Id) && File.Exists(t.Path)).Select(OwnMusic.ToSong).ToList();

    /// <summary>
    /// The plan when the built-in songs really fit: the own songs named after the show first (unless their mood is
    /// clearly wrong), then the built-in ones.
    /// </summary>
    private MusicPlan NamedFirstPlan(IReadOnlyList<Slide> slides, int seed, IReadOnlyDictionary<string, NameMatch> names, MusicPlan builtIn)
    {
        try
        {
            if (names.Count == 0)
                return builtIn;
            var tracks = MusicIndex.GetUsable().Where(t => t.Seconds > 1 && names.ContainsKey(OwnMusic.ToSong(t).Id) && File.Exists(t.Path)).ToList();
            var fits = new List<(Song Song, float Fit)>();
            var unrated = new List<Song>();
            var photos = PhotoMood(slides);
            _whyShuffle = null; // built-in songs follow, not a shuffle
            if (photos is null)
            {
                unrated = tracks.Select(OwnMusic.ToSong).ToList();
            }
            else
            {
                var moods = s_moods.Value;
                var embeddings = MusicIndex.GetMoods();
                var songs = tracks.Where(t => embeddings.ContainsKey(t.Path)).Select(t => (t, moods.ProfileOf(embeddings[t.Path])));
                fits = MoodChooser.RankScored(photos, songs, moods.Moods.Select(m => m.Id).ToList(), null, 0, null, seed, int.MaxValue)
                    .Where(r => r.Fit >= SongNames.LowestFit).Select(r => (OwnMusic.ToSong(r.Track), r.Fit)).ToList();
                unrated = tracks.Where(t => !embeddings.ContainsKey(t.Path)).Select(OwnMusic.ToSong).ToList();
            }
            var front = SongNames.Order(SongNames.Boost(fits, [], names), unrated, new Random(seed), _openers);
            return front.Count == 0 ? builtIn : new MusicPlan([.. front, .. builtIn.Tracks], MusicReason.OwnMusic, true);
        }
        catch (Exception ex)
        {
            App.Trace($"slideshow song names: {ex.Message}");
            return builtIn;
        }
    }

    private static string NameLine(NameMatch match)
    {
        var line = match.Where switch
        {
            NameWhere.Folder => Tr("Its folder name mentions {0}", match.Word),
            NameWhere.Album => Tr("The album name mentions {0}", match.Word),
            NameWhere.Genre => Tr("Its genre mentions {0}", match.Word),
            _ => Tr("The title mentions {0}", match.Word),
        };
        return match.Theme is { } theme
            ? Tr("{0}, and {1} % of the photos show {2}", line, (match.Share * 100).ToString("0"), ThemeName(theme))
            : line;
    }

    private static string ThemeName(string theme) => theme switch
    {
        "safari" => Tr("safari animals"),
        "beach" => Tr("a beach"),
        "sea" => Tr("the sea"),
        "snow" => Tr("snow or winter"),
        "rain" => Tr("rain"),
        "sun" => Tr("sunsets or sunshine"),
        "mountains" => Tr("mountains"),
        "desert" => Tr("a desert"),
        "river" => Tr("a river"),
        "lake" => Tr("a lake"),
        "flowers" => Tr("flowers"),
        "horses" => Tr("horses"),
        "dogs" => Tr("dogs"),
        "cats" => Tr("cats"),
        "bicycles" => Tr("bicycles"),
        "trains" => Tr("trains"),
        "boats" => Tr("boats"),
        "night" => Tr("night scenes"),
        "wedding" => Tr("a wedding"),
        "love" => Tr("couples or a wedding"),
        "birthday" => Tr("a birthday"),
        "christmas" => Tr("Christmas"),
        "kids" => Tr("children"),
        _ => theme,
    };
}
