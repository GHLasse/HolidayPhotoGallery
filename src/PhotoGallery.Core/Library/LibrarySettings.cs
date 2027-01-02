using System.Text.Json;

namespace PhotoGallery.Core.Library;

/// <summary>The folders that make up the library, saved as JSON in the user's app data folder.</summary>
public sealed class LibrarySettings
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public List<string> Folders { get; set; } = [];

    public AutoTagSettings AutoTagging { get; set; } = new();

    /// <summary>The crop shape the crop tool starts with (a <see cref="Editing.CropRatios"/> key).</summary>
    public string CropRatio { get; set; } = Editing.CropRatios.Original;

    /// <summary>"system" (follow Windows), "light" or "dark".</summary>
    public string Theme { get; set; } = "system";

    /// <summary>The colour palette (an <see cref="Appearance.ColorPalette"/> key).</summary>
    public string Palette { get; set; } = Appearance.ColorPalette.WindowsKey;

    /// <summary>Up to two apps that get their own "Edit in …" button, e.g. Affinity Photo or GIMP.</summary>
    public List<FavouriteApp> FavouriteApps { get; set; } = [];

    /// <summary>Whether a photo is copied to the hidden .originals folder before it is opened in another app.</summary>
    public bool BackUpBeforeOpenWith { get; set; } = true;

    /// <summary>AI upscaling runs on the processor even when a graphics card could do it (see Editing.Upscaler).</summary>
    public bool UpscaleOnProcessorOnly { get; set; }

    /// <summary>The model Scale up draws faces again with (see Editing.FaceRestoreModel).</summary>
    public Editing.FaceRestoreKind FaceRestoreModel { get; set; }

    /// <summary>The looks pinned to the top of the Edit pane, in the order they were pinned (Look keys).</summary>
    public List<string> PinnedLooks { get; set; } = [];

    /// <summary>The Edit pane's sections folded away (false) or opened (true) by hand, by their key; the others keep their default.</summary>
    public Dictionary<string, bool> EditSectionsOpen { get; set; } = [];

    /// <summary>What the Beauty look does (E-10): smooth skin, brighten eyes, whiten teeth, soften shadows under the eyes.</summary>
    public Editing.BeautyParts BeautyParts { get; set; } = Editing.BeautyParts.All;

    /// <summary>The order the photo grid starts in for every folder (a <see cref="PhotoSort"/> key).</summary>
    public string PhotoSort { get; set; } = Library.PhotoSort.Oldest;

    /// <summary>Editing or shifting the date taken also sets the file's other dates (see MetadataChanges.SyncOtherDates).</summary>
    public bool KeepDatesInSync { get; set; } = true;

    /// <summary>
    /// Every photo in the library has its dates brought in line with its date taken in the background
    /// (Metadata.DateSync). Off until the user turns it on: it rewrites the details of many files at once, which
    /// cloud folders such as OneDrive then upload again.
    /// </summary>
    public bool SyncDatesInBackground { get; set; }

    /// <summary>New photos are looked at for faces in the background, once the face models are downloaded.</summary>
    public bool FindPeopleAutomatically { get; set; } = true;

    /// <summary>Photos get their picture fingerprints in the background, so duplicates are ready to go through.</summary>
    public bool FindDuplicatesAutomatically { get; set; } = true;

    /// <summary>Photos are measured in the background for hints that they may be blurry, too dark or too bright (C-4).</summary>
    public bool CheckQualityAutomatically { get; set; } = true;

    /// <summary>
    /// Photos with a GPS position and no place names get them in the background (country, region, city,
    /// district), looked up at OpenStreetMap Nominatim. Off until the user turns it on: positions leave the PC.
    /// </summary>
    public bool AddPlaceNamesAutomatically { get; set; }

    /// <summary>Similar shots fold into their sharpest one in the grid, like a stack of prints (C-4, filter bar switch).</summary>
    public bool StackSimilarShots { get; set; } = true;

    /// <summary>
    /// The Windows time zone the camera's clock was set to, for matching photos without a saved UTC offset to GPS
    /// tracks (G-4); null means this PC's own time zone.
    /// </summary>
    public string? TrackTimeZone { get; set; }

    /// <summary>How many minutes the camera's clock was ahead (negative: behind) of the track's clock.</summary>
    public int TrackClockErrorMinutes { get; set; }

    /// <summary>A photo between two track points further apart than this many minutes gets no position from the track.</summary>
    public int TrackMaxGapMinutes { get; set; } = 30;

    /// <summary>After a rating, flag or reject in the viewer, move on to the next photo.</summary>
    public bool AutoAdvance { get; set; }

    /// <summary>How many seconds each photo is shown in a slideshow (AL-3); videos play to their end.</summary>
    public int SlideshowSeconds { get; set; } = Slideshow.SlideshowSession.DefaultSeconds;

    /// <summary>Slideshows move from photo to photo on a light table, with an occasional page-turn flight (DS-2), instead of fading.</summary>
    public bool SlideshowLightTable { get; set; } = true;

    /// <summary>The slideshow moves switched off in Settings (keys of <c>AmbientOptions</c>, e.g. "washing-line"); all are on by default.</summary>
    public List<string> SlideshowOffMoves { get; set; } = [];

    /// <summary>How often a special move breaks a run of dissolves: 0 rarely (5-8 photos), 1 sometimes (3-5, the default), 2 often (2-3).</summary>
    public int SlideshowSpecialGap { get; set; } = 1;

    /// <summary>A slideshow of an album or a folder opens with a title card.</summary>
    public bool SlideshowTitleCard { get; set; } = true;

    /// <summary>Between photos without a special move: false = the next photo replaces the one before at once (default), true = a fade.</summary>
    public bool SlideshowFadeBetween { get; set; }

    /// <summary>Slideshows (and videos made from them) draw a ring round a person's face and their name beside it, once per person.</summary>
    public bool SlideshowNames { get; set; } = true;

    /// <summary>Slideshows (and videos made from them) show a caption where a new place or story starts.</summary>
    public bool SlideshowCaptions { get; set; } = true;

    /// <summary>A trip show starts with the globe and a flight from home to the first photo's place (Settings › Slideshow).</summary>
    public bool SlideshowFromHome { get; set; }

    /// <summary>Home as typed in Settings; empty uses the place found from the photos (the area with photos in most months).</summary>
    public double? HomeLatitude { get; set; }

    public double? HomeLongitude { get; set; }

    public string? HomeName { get; set; }

    /// <summary>A slideshow shows why its song was chosen (mood shares, score parts, next best songs). Off by default (Settings › Slideshow).</summary>
    public bool SlideshowWhySong { get; set; }

    /// <summary>Slideshows play music (built-in songs chosen from the photos' places and tags).</summary>
    public bool SlideshowMusic { get; set; } = true;

    /// <summary>A slideshow with music ends with the music: each photo gets 2-5 seconds, whatever the "time per photo" says. Off: the same time for every photo.</summary>
    public bool SlideshowEndWithMusic { get; set; } = true;

    /// <summary>The music's volume, 0 to 100.</summary>
    public int SlideshowMusicVolume { get; set; } = 50;

    /// <summary>Which songs slideshows play: 0 only the built-in ones, 1 built-in for occasions, parties and regions and the user's own music otherwise, 2 only the user's own.</summary>
    public int SlideshowOwnMusic { get; set; } = 1;

    /// <summary>The id of the one song to play, or null to choose from the photos.</summary>
    public string? SlideshowMusicTrack { get; set; }

    /// <summary>A slideshow shows only photos with at least this many stars (0: all).</summary>
    public int SlideshowMinRating { get; set; }

    /// <summary>The folders with the user's own music for slideshows. Scanned into the music index; the files are only read.</summary>
    public List<string> MusicFolders { get; set; } = [];

    /// <summary>The Discover page (DS-1) shows only photos with at least this many stars as highlights (1-5).</summary>
    public int DiscoverStars { get; set; } = Discover.Highlights.Automatic;

    /// <summary>How many photos one play from the Discover page shows; longer lists are sampled at random (DS-1).</summary>
    public int DiscoverPlayCount { get; set; } = Slideshow.SlideSampler.DefaultCount;

    /// <summary>Short tips the first time a view opens, and a key hint after a command was clicked three times.</summary>
    public bool ShowTips { get; set; } = true;

    /// <summary>The tips already shown (each only once), by id such as "viewer" or "key:Ctrl+D".</summary>
    public List<string> SeenTips { get; set; } = [];

    /// <summary>The language of place names: "de", "en", "local" (as written there), or null for the app's language.</summary>
    public string? PlaceLanguage { get; set; }

    /// <summary>The language the app is shown in (e.g. "de"); null for Windows' language when the app has it.</summary>
    public string? UiLanguage { get; set; }

    /// <summary>The size of the photo tiles in the grid, in pixels (the zoom slider in the status bar).</summary>
    public int ThumbnailSize { get; set; } = 180;

    /// <summary>Widths of the folder pane and the info pane, as last dragged.</summary>
    public double NavPaneWidth { get; set; } = 260;

    public double InfoPaneWidth { get; set; } = 320;

    /// <summary>Width of the map beside the grid (the Map button in the Library), as last dragged.</summary>
    public double MapPaneWidth { get; set; } = 520;

    /// <summary>The main window's size, position and maximized state as it closed; null until it first closes.</summary>
    public Appearance.WindowPlacement? Window { get; set; }

    /// <summary>True when the folder pane was folded into its strip of icons.</summary>
    public bool NavPaneFolded { get; set; }

    /// <summary>What the app opens on: "albums", "folders" (all photos, with the folder tree open) or "last".</summary>
    public string StartPage { get; set; } = "albums";

    /// <summary>
    /// Where the app was when it closed, for <see cref="StartPage"/> "last": "albums", "all", "map", "people"
    /// or "folder:" and the folder's path.
    /// </summary>
    public string? LastPlace { get; set; }

    /// <summary>Where imported photos go (F-1); null: the first library folder.</summary>
    public string? ImportFolder { get; set; }

    /// <summary>How fast the website import reads a site (F-8): 0 normal, 1 slow, 2 very slow.</summary>
    public int WebImportPace { get; set; }

    /// <summary>The dated folders imported photos go into, e.g. "{year}/{date} {event}".</summary>
    public string ImportPattern { get; set; } = Import.ImportPlanner.DefaultPattern;

    /// <summary>The note that private photos are only hidden in this app was shown (P-1).</summary>
    public bool PrivateNoteShown { get; set; }

    /// <summary>The pattern used last to rename photos (F-2).</summary>
    public string RenamePattern { get; set; } = Library.RenamePattern.Default;

    /// <summary>The parts ticked last time details were pasted (M-4).</summary>
    public Metadata.MetadataParts PasteParts { get; set; } = Metadata.MetadataParts.All;

    /// <summary>Pasting a date keeps the time between the photos (moves them together) instead of giving all the same date.</summary>
    public bool PasteKeepsGaps { get; set; } = true;

    /// <summary>How the People view is shown: "count" (most photos first), "name" (A–Z) or "graph" (who appears together, DS-3).</summary>
    public string PeopleSort { get; set; } = "count";

    /// <summary>The people graph (DS-3) draws only ties of at least this many shared photos (1: all).</summary>
    public int PeopleGraphMinShared { get; set; } = 1;

    /// <summary>The people graph draws everyone, not only the people on the most photos.</summary>
    public bool PeopleGraphEveryone { get; set; }

    /// <summary>The people graph draws only each person's strongest links (default), not every link.</summary>
    public bool PeopleGraphStrongest { get; set; } = true;

    /// <summary>People hidden from Discover and the people graph (e.g. an ex-partner); their photos are not changed.</summary>
    public List<string> DiscoverHiddenPeople { get; set; } = [];

    /// <summary>How the album view is sorted (an <see cref="Albums.Album"/> Sort… key).</summary>
    public string AlbumSort { get; set; } = Albums.Album.SortNewest;

    /// <summary>The details "More details" in the info pane shows (<see cref="Metadata.PhotoDetails"/> keys); null for the defaults.</summary>
    public List<string>? DetailKeys { get; set; }

    /// <summary>Whether "More details" in the info pane was left open.</summary>
    public bool MoreDetailsOpen { get; set; }

    /// <summary>The user's own Google Cloud client, when they use one instead of the app's built-in one.</summary>
    public string? GoogleClientId { get; set; }

    public string? GoogleClientSecret { get; set; }

    /// <summary>The Google account signed in, for display; the sign-in itself is kept in Windows' credential store.</summary>
    public string? GoogleAccount { get; set; }

    /// <summary>The user's own Microsoft app registration, when they use one instead of the app's built-in one.</summary>
    public string? OneDriveClientId { get; set; }

    /// <summary>Uploaded and shared photos leave without their GPS position (a copy is sent; the photo keeps it).</summary>
    public bool SendWithoutGps { get; set; }

    /// <summary>The Microsoft account signed in, for display.</summary>
    public string? OneDriveAccount { get; set; }

    /// <summary>Which versions the app offers to update to (an <see cref="Updates.AppUpdates"/> channel).</summary>
    public string UpdateChannel { get; set; } = Updates.AppUpdates.Stable;

    /// <summary>Whether the app looks for a new version by itself, at most once a day.</summary>
    public bool CheckForUpdates { get; set; } = true;

    /// <summary>When the app last asked GitHub for a new version.</summary>
    public DateTimeOffset? LastUpdateCheck { get; set; }

    /// <summary>How much AI runs on this PC; null until chosen (everything). See <see cref="Setup.AiRules"/>.</summary>
    [System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<Setup.AiLevel>))]
    public Setup.AiLevel? AiLevel { get; set; }

    /// <summary>The online services in use (keys of <see cref="Setup.OnlineServices"/>); null until asked (all).</summary>
    public List<string>? Services { get; set; }

    /// <summary>The user agreed to download all models in the background and it has not finished; see <see cref="Setup.ModelDownloadQueue"/>.</summary>
    public bool ModelDownloadsPending { get; set; }

    public static string DefaultDataFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HolidayPhotoGallery");

    public static LibrarySettings Load(string path)
    {
        try
        {
            if (File.Exists(path))
                return JsonSerializer.Deserialize<LibrarySettings>(File.ReadAllText(path), JsonOptions) ?? new();
        }
        catch (JsonException)
        {
            // A damaged settings file should not stop the app from starting.
        }
        return new();
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, JsonOptions));
        File.Move(temp, path, overwrite: true);
    }
}

/// <summary>An app photos can be sent to with one click: its .exe and the name shown on its button.</summary>
public sealed record FavouriteApp(string Path, string Name);

/// <summary>What auto-tagging may use (see <see cref="Tagging.AutoTags"/>).</summary>
public sealed class AutoTagSettings
{
    /// <summary>The user's tag list; null until they change it, which means the starter list in their language.</summary>
    public List<string>? Tags { get; set; }

    /// <summary>"de" or "en": the language the tags are written in; null until the user picks one.</summary>
    public string? Language { get; set; }

    /// <summary>
    /// How clearly a tag has to stand out from the rest of the list, from 0 to 1, before it is written
    /// (see <see cref="Tagging.ImageTagger.Scores"/>). Higher means fewer, surer tags.
    /// </summary>
    public double Threshold { get; set; } = DefaultThreshold;

    public const double DefaultThreshold = 0.15;

    /// <summary>
    /// The Settings slider runs from 0 to 100 with the standard threshold in the middle (Lasse, 2026-12-01: tweak
    /// up or down from a sensible default without minding the maths). The scale is curved: each quarter of the
    /// slider doubles or halves the threshold, from about 4 % to 60 %, so small thresholds aren't squeezed into a
    /// sliver at one end.
    /// </summary>
    public static double ThresholdFromSlider(double position) =>
        DefaultThreshold * Math.Pow(2, (Math.Clamp(position, 0, 100) - SliderMiddle) / SliderStepsPerDoubling);

    /// <inheritdoc cref="ThresholdFromSlider"/>
    public static double SliderFromThreshold(double threshold) =>
        threshold <= 0 ? 0 : Math.Clamp(SliderMiddle + SliderStepsPerDoubling * Math.Log2(threshold / DefaultThreshold), 0, 100);

    public const double SliderMiddle = 50;
    private const double SliderStepsPerDoubling = 25;

    /// <summary>
    /// Which photos are tagged in the background, without being asked (Lasse, 2026-10-31): "new" (photos that
    /// arrive in a folder the library already knew, e.g. an import), "all" (existing photos without auto tags
    /// too) or "off".
    /// </summary>
    public string Automatic { get; set; } = AutomaticNew;

    public const string AutomaticNew = "new";
    public const string AutomaticAll = "all";
    public const string AutomaticOff = "off";

    /// <summary>
    /// The search box also finds photos by what they show, in your own words (L-7), and the photos are got
    /// ready for that in the background, once the tagging model is downloaded.
    /// </summary>
    public bool SearchByMeaning { get; set; } = true;

    /// <summary>
    /// The tag lists used with "Auto-tag with other tags…" (Lasse, 2026-11-30), newest first, so a list
    /// like "indoors, outdoors" can be picked again for the next trip.
    /// </summary>
    public List<List<string>> OtherLists { get; set; } = [];

    /// <summary>"Auto-tag with other tags…" gives each photo only the one tag that fits best (sorting into groups).</summary>
    public bool OtherListBestOnly { get; set; }

    /// <summary>How many lists <see cref="OtherLists"/> keeps.</summary>
    public const int OtherListsKept = 8;

    /// <summary>Puts <paramref name="list"/> first in <see cref="OtherLists"/>, dropping an earlier copy and the oldest beyond the limit.</summary>
    public void RememberOtherList(IReadOnlyList<string> list)
    {
        if (list.Count == 0)
            return;
        OtherLists.RemoveAll(l => l.Count == list.Count && l.Zip(list).All(p => string.Equals(p.First, p.Second, StringComparison.OrdinalIgnoreCase)));
        OtherLists.Insert(0, list.ToList());
        if (OtherLists.Count > OtherListsKept)
            OtherLists.RemoveRange(OtherListsKept, OtherLists.Count - OtherListsKept);
    }
}
