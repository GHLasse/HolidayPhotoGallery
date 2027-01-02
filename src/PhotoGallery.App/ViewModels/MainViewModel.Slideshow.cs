using PhotoGallery.Core.Settings;
using PhotoGallery.Core.Culling;
using PhotoGallery.Core.Discover;
using PhotoGallery.Core.Library;
using PhotoGallery.Core.Music;
using PhotoGallery.Core.Slideshow;
using static PhotoGallery.Core.Localization.Strings;

namespace PhotoGallery.App.ViewModels;

/// <summary>
/// Slideshows (AL-3): which photos a show plays, from an album, the current filter or the selection, and its
/// settings (Settings › App). The rules for what is shown are Core's <see cref="SlidePlaylist"/>.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>The times per photo offered in Settings, in seconds.</summary>
    public static readonly int[] SlideshowSecondChoices = [2, 3, 5, 8, 10, 15, 20, 30];

    public int SlideshowSeconds => _settings.SlideshowSeconds;

    public int SlideshowMinRating => Math.Clamp(_settings.SlideshowMinRating, 0, 5);

    public TimeSpan SlideshowPhotoTime => SlideshowSession.PhotoTimeOf(_settings.SlideshowSeconds);

    /// <summary>Whether slideshows use the light table and page-turn moves (DS-2) instead of dissolving.</summary>
    /// <summary>Where a photo was taken, for the slideshow's travel move: its position and a short name (city, else region or country).</summary>
    internal static SlidePlace? PlaceOf(IndexedPhoto photo) =>
        photo.Location is { IsValid: true } g
            ? new SlidePlace(g.Latitude, g.Longitude, photo.Place?.City ?? photo.Place?.State ?? photo.Place?.Country, photo.Place?.Country,
                          photo.Place?.City, photo.Place?.State)
            : null;

    /// <summary>The named faces of a photo for the face to face move: upright, the people hidden in Discover left out.</summary>
    internal IReadOnlyList<SlideFace> FacesOf(IndexedPhoto photo) => SlideFaces.Of(photo.People, photo.Orientation, HiddenPeople);

    /// <summary>
    /// The loose "same scene" test for two neighbouring slides, from the picture vectors and fingerprints kept in the index
    /// (loaded in the background); the time between the shots is checked first, so only close pairs cost anything.
    /// </summary>
    public async Task<Func<Slide, Slide, bool>> SceneCheckAsync()
    {
        var vectors = await VectorsAsync();
        var hashes = await Task.Run(_index.GetPictureHashes);
        return (a, b) =>
        {
            TimeSpan? apart = a.Taken is { } x && b.Taken is { } y ? y - x : null;
            if (apart is not { } span || span.Duration() > SameScene.MaxGap)
                return false;
            int? distance = hashes.GetValueOrDefault(a.Path) is { } ha && hashes.GetValueOrDefault(b.Path) is { } hb ? PhotoGallery.Core.Duplicates.PictureHash.Distance(ha, hb) : null;
            return SameScene.Alike(apart, SimilarShots.Closeness(vectors.Get(a.Path), vectors.Get(b.Path)), distance);
        };
    }

    public bool SlideshowLightTable => _settings.SlideshowLightTable;

    public bool SlideshowTitleCard => _settings.SlideshowTitleCard;

    public int SlideshowSpecialGap => _settings.SlideshowSpecialGap;

    public bool SlideshowMoveOn(string key) => !_settings.SlideshowOffMoves.Contains(key, StringComparer.OrdinalIgnoreCase);

    /// <summary>Which special moves a show may use, and how often (Settings › Slideshow).</summary>
    public AmbientOptions SlideshowMoves => new(_settings.SlideshowOffMoves, _settings.SlideshowSpecialGap, _settings.SlideshowFadeBetween);

    public bool SlideshowFadeBetween => _settings.SlideshowFadeBetween;

    // ---- Start from home (Lasse 2026-12-17) ----

    public bool SlideshowFromHome => _settings.SlideshowFromHome;

    /// <summary>The home typed in Settings (null = none: the one found from the photos is used).</summary>
    public SlidePlace? TypedHome => Departure.Home(_settings.HomeLatitude, _settings.HomeLongitude, _settings.HomeName, null);

    private (long Change, SlidePlace? Place)? _foundHome;

    /// <summary>Home as found from the photos (the area with photos in the most months, named after its town); worked out again when the library changes.</summary>
    public SlidePlace? FoundHome()
    {
        try
        {
            var change = _index.ChangeCount;
            if (_foundHome is { } cached && cached.Change == change)
                return cached.Place;
            var place = Highlights.FindHomePlace(_index.Search(new PhotoQuery()));
            _foundHome = (change, place);
            return place;
        }
        catch (Exception ex)
        {
            App.Trace($"slideshow home: {ex.Message}");
            return null;
        }
    }

    /// <summary>Where a trip show starts its flight, or null when the option is off (typed home first, else the found one).</summary>
    public SlidePlace? SlideshowHome() =>
        !_settings.SlideshowFromHome ? null : TypedHome ?? FoundHome();

    /// <summary>The place a typed name stands for (OpenStreetMap's Nominatim, like the place names), or null when not found or offline.</summary>
    public async Task<SlidePlace?> FindPlaceAsync(string name)
    {
        try
        {
            _geocoder ??= new PhotoGallery.Core.Geocoding.ReverseGeocoder(PlaceNameLanguageCode);
            return await _geocoder.SearchAsync(name) is { } hit ? new SlidePlace(hit.Position.Latitude, hit.Position.Longitude, hit.Name) : null;
        }
        catch (Exception ex)
        {
            App.Trace($"find place: {ex.Message}");
            return null;
        }
    }

    public void SaveSlideshowHome(bool fromHome, SlidePlace? typed)
    {
        _settings.SlideshowFromHome = fromHome;
        _settings.HomeLatitude = typed?.Latitude;
        _settings.HomeLongitude = typed?.Longitude;
        _settings.HomeName = typed?.Name;
        _settings.Save(SettingsPath);
    }

    public bool SlideshowNames => _settings.SlideshowNames;

    public bool SlideshowCaptions => _settings.SlideshowCaptions;

    /// <summary>The upright photo's width over height, if the index knows its size (for the names on faces).</summary>
    internal static double? AspectOf(IndexedPhoto photo)
    {
        if (photo.Width is not > 0 || photo.Height is not > 0)
            return null;
        var flipped = PhotoGallery.Core.Metadata.Orientation.Normalize(photo.Orientation) >= 5;
        return flipped ? (double)photo.Height.Value / photo.Width.Value : (double)photo.Width.Value / photo.Height.Value;
    }

    public void SaveSlideshow(int seconds, int minRating, bool lightTable, IReadOnlyCollection<string> offMoves, int gap, bool titleCard, bool fadeBetween, bool names = true, bool captions = true)
    {
        var off = AmbientOptions.All.Where(offMoves.Contains).ToList();
        if (seconds == _settings.SlideshowSeconds && minRating == _settings.SlideshowMinRating && lightTable == _settings.SlideshowLightTable &&
            off.SequenceEqual(_settings.SlideshowOffMoves) && gap == _settings.SlideshowSpecialGap && titleCard == _settings.SlideshowTitleCard && fadeBetween == _settings.SlideshowFadeBetween && names == _settings.SlideshowNames && captions == _settings.SlideshowCaptions)
            return;
        _settings.SlideshowOffMoves = off;
        _settings.SlideshowSpecialGap = gap;
        _settings.SlideshowTitleCard = titleCard;
        _settings.SlideshowFadeBetween = fadeBetween;
        _settings.SlideshowNames = names;
        _settings.SlideshowCaptions = captions;
        _settings.SlideshowLightTable = lightTable;
        _settings.SlideshowSeconds = seconds;
        _settings.SlideshowMinRating = minRating;
        _settings.Save(SettingsPath);
    }

    // ---- Music ----

    private static readonly Lazy<MusicCatalogue> s_music = new(() => MusicCatalogue.Load(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "music")));
    private string? _homeCountry;
    private bool _homeCountryKnown;

    /// <summary>The songs the slideshow can play (the built-in ones; the folder scan adds its own source later).</summary>
    public ISongSource MusicSource => s_music.Value;

    private static readonly Lazy<BeatCatalogue> s_beats = new(() => BeatCatalogue.Load(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "music")));
    private static readonly Lazy<LoudnessCatalogue> s_loudness = new(() => LoudnessCatalogue.Load(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "music")));

    /// <summary>How loud each song is, so all play at the same loudness (built-in songs and the user's own).</summary>
    public ILoudnessLookup MusicLoudness => new LoudnessLookups(s_loudness.Value, new FolderLoudness(MusicIndex));

    /// <summary>The beats of the songs (built-in ones ship with theirs, the user's own are found on this PC): photos change in their rhythm.</summary>
    public IBeatLookup MusicBeats => new BeatLookups(s_beats.Value, new FolderBeats(MusicIndex));

    public bool SlideshowMusic => _settings.SlideshowMusic;

    public bool SlideshowEndWithMusic => _settings.SlideshowEndWithMusic;

    public int SlideshowMusicVolume => Math.Clamp(_settings.SlideshowMusicVolume, 0, 100);

    public string? SlideshowMusicTrack => _settings.SlideshowMusicTrack;

    /// <summary>The songs that can be picked in Settings: delivered, with a confirmed licence.</summary>
    public IReadOnlyList<Song> PlayableSongs =>
        MusicSource.Tracks.Where(t => !t.Pending && MusicSource.PathOf(t) is not null).ToList();

    public bool SlideshowWhySong => _settings.SlideshowWhySong;

    public void SaveSlideshowMusic(bool on, int volume, string? trackId, bool endWithMusic, int ownMusic, bool whySong = false)
    {
        if (whySong != _settings.SlideshowWhySong)
        {
            _settings.SlideshowWhySong = whySong;
            _settings.Save(SettingsPath);
        }
        if (ownMusic == _settings.SlideshowOwnMusic && on == _settings.SlideshowMusic && volume == _settings.SlideshowMusicVolume && trackId == _settings.SlideshowMusicTrack &&
            endWithMusic == _settings.SlideshowEndWithMusic)
            return;
        _settings.SlideshowOwnMusic = Math.Clamp(ownMusic, 0, 2);
        _settings.SlideshowMusic = on;
        _settings.SlideshowEndWithMusic = endWithMusic;
        _settings.SlideshowMusicVolume = volume;
        _settings.SlideshowMusicTrack = trackId;
        _settings.Save(SettingsPath);
    }

    /// <summary>The country most photos in the library were taken in: trips there get no regional song.</summary>
    private string? HomeCountry()
    {
        if (!_homeCountryKnown)
        {
            try
            {
                _homeCountry = _index.GetPlaceCounts().Where(p => p.CountryCode is not null)
                    .GroupBy(p => p.CountryCode!).OrderByDescending(g => g.Sum(p => p.Count)).FirstOrDefault()?.Key;
                _homeCountryKnown = true;
            }
            catch (Exception ex)
            {
                App.Trace($"slideshow home country: {ex.Message}");
            }
        }
        return _homeCountry;
    }

    /// <summary>The name for the opening card of a show of what is listed: the album's or the folder's name, else null (the card then describes the photos).</summary>
    public string? CurrentShowName()
    {
        if (IsAlbumView || SelectedFolder is not { } folder)
            return null;
        var name = folder.IsAlbum ? AlbumName(folder.FullPath) : null;
        return string.IsNullOrWhiteSpace(name) ? Path.GetFileName(folder.FullPath.TrimEnd('\\', '/')) : name;
    }

    /// <summary>The music for a show of these slides: the song picked in Settings, else chosen from the photos' places and tags.</summary>
    public MusicPlan MusicFor(IReadOnlyList<Slide> slides)
    {
        _why = [];
        _whyShuffle = null;
        _nameMatches = new Dictionary<string, NameMatch>();
        if (!SlideshowMusic)
            return MusicPlan.None;
        bool Available(Song t) => MusicSource.PathOf(t) is not null;
        if (SlideshowMusicTrack is { } id && MusicSource.Tracks.FirstOrDefault(t => t.Id == id) is { } picked && Available(picked) && !picked.Pending)
            return MusicChooser.Picked(picked, MusicSource.Tracks, Available);
        var seed = Random.Shared.Next(); // a new pick among the matching songs for every show
        var mode = (OwnMusicMode)Math.Clamp(_settings.SlideshowOwnMusic, 0, 2);
        var builtIn = mode == OwnMusicMode.OwnOnly ? MusicPlan.None : MusicChooser.Choose(slides, MusicSource.Tracks, Available, HomeCountry(), seed, openers: _openers);
        if (mode == OwnMusicMode.BuiltInOnly)
            return builtIn;
        var names = NameMatches(slides);
        if (builtIn.Tracks.Count > 0 && OwnMusic.BuiltInFits(builtIn.Reason))
        {
            // Own songs named after the show's place or theme go ahead of the built-in regional songs; built-in
            // occasion songs only give way to a song named after the same occasion.
            var eligible = builtIn.Reason == MusicReason.Occasion
                ? names.Where(n => n.Value.IsOccasion(builtIn.Tracks[0].Role)).ToDictionary(n => n.Key, n => n.Value, StringComparer.OrdinalIgnoreCase)
                : names;
            return NamedFirstPlan(slides, seed, eligible, builtIn);
        }
        var own = OwnSongsPlan(seed, slides, mode == OwnMusicMode.Mixed, names);
        if (own.Tracks.Count > 0)
            return own;
        // No music folder or no songs found: the built-in songs play, whatever the setting says.
        return builtIn.Tracks.Count > 0 ? builtIn : MusicChooser.Choose(slides, MusicSource.Tracks, Available, HomeCountry(), seed, openers: _openers);
    }

    /// <summary>Remembers the song a show begins with, so that the next shows of this session open with other matching ones.</summary>
    public void RememberOpener(MusicPlan plan)
    {
        if (plan.First is not { } song || plan.Reason == MusicReason.Picked)
            return;
        _openers.Remove(song.Id);
        _openers.Add(song.Id);
        if (song.Source == MusicSources.Folder)
            _recentSongs.Add(song.Id["folder:".Length..]);
    }

    /// <summary>A shuffled plan from the user's own music folders (empty without folders or songs).</summary>
    private MusicPlan OwnSongsPlan(int seed, IReadOnlyList<Slide> slides, bool withBuiltIn, IReadOnlyDictionary<string, NameMatch> names)
    {
        try
        {
            if (_settings.MusicFolders.Count == 0 || !MusicIndexHasFiles())
                return MusicPlan.None;
            if (MoodPlan(slides, seed, withBuiltIn, names) is { Tracks.Count: > 0 } byMood)
                return byMood;
            var usable = MusicIndex.GetUsable();
            // Without moods, songs named after the show go to the front of the shuffle.
            return SongNames.AtFront(OwnMusic.Plan(usable, seed, File.Exists, _openers), NamedSongs(usable, names), new Random(seed), _openers);
        }
        catch (Exception ex)
        {
            App.Trace($"slideshow own music: {ex.Message}");
            return MusicPlan.None;
        }
    }

    public int SlideshowOwnMusic => Math.Clamp(_settings.SlideshowOwnMusic, 0, 2);

    /// <summary>
    /// The slides for photos as they are listed (the grid's order). Private photos never get this far outside
    /// private mode: the index leaves them out of every search.
    /// </summary>
    public IReadOnlyList<Slide> SlidesOf(IEnumerable<PhotoItemViewModel> items) =>
        SlidePlaylist.Build(items.Select(i => new SlideCandidate(i.Path, i.IsVideo, i.Rating, i.Photo.Rejected,
                                                                 Taken: i.Photo.DateTaken?.Local, Place: PlaceOf(i.Photo), Faces: FacesOf(i.Photo), Country: i.Photo.Place?.CountryCode, Tags: i.Photo.Tags, Aspect: AspectOf(i.Photo),
                                                                 StackKey: StackOf(i) is [var first, ..] ? first.Path : null,
                                                                 IsStackBest: i.IsBestShot)),
                            SlideshowMinRating, IsPrivateMode);

    /// <summary>
    /// The slides of an album, from its tile, without opening it: all its photos and videos in the order the album
    /// opens in, its similar shots stacked.
    /// </summary>
    public async Task<IReadOnlyList<Slide>> AlbumSlidesAsync(string folder)
    {
        var query = new PhotoQuery { Folder = folder, Sort = _settings.PhotoSort };
        var photos = await Task.Run(() => _index.Search(query));
        var items = photos.Select(NewPhotoItem).ToList();
        var stackOf = new Dictionary<PhotoItemViewModel, (string Key, bool Best)>();
        try
        {
            if (items.Count > 1)
            {
                foreach (var (list, best) in await SimilarShotGroupsAsync(items))
                {
                    for (var i = 0; i < list.Count; i++)
                        stackOf[list[i]] = (list[0].Path, i == best);
                }
            }
        }
        catch (Exception ex)
        {
            App.Trace($"slideshow stacks: {ex.Message}");
        }
        return SlidePlaylist.Build(items.Select(i => new SlideCandidate(i.Path, i.IsVideo, i.Rating, i.Photo.Rejected,
                                                                        Taken: i.Photo.DateTaken?.Local, Place: PlaceOf(i.Photo), Faces: FacesOf(i.Photo), Country: i.Photo.Place?.CountryCode, Tags: i.Photo.Tags, Aspect: AspectOf(i.Photo),
                                                                        StackKey: stackOf.TryGetValue(i, out var s) ? s.Key : null,
                                                                        IsStackBest: stackOf.TryGetValue(i, out var b) && b.Best)),
                                   SlideshowMinRating, IsPrivateMode);
    }

    /// <summary>What to say when a show has nothing to play.</summary>
    public string NoSlidesText => SlideshowMinRating > 0
        ? Tr("No photos with {0} stars or more to show. The minimum rating is set in Settings › {1}.", SlideshowMinRating, Tr(SettingsCatalog.PageNameOf(SettingId.PhotosShown)))
        : Tr("No photos to show: rejected photos are left out of slideshows.");
}
