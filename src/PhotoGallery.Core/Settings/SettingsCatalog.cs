using static PhotoGallery.Core.Localization.Strings;

namespace PhotoGallery.Core.Settings;

/// <summary>The pages of the Settings dialog, in the order it lists them.</summary>
public enum SettingsPage
{
    General,
    Appearance,
    Tags,
    DatesAndPlaces,
    Editing,
    SlideshowAndDiscover,
    AiAndBackground,
    SharingAndPrivacy,
    AboutAndUpdates,
}

/// <summary>Every setting, by a name that stays when it moves to another page or is called something else.</summary>
public enum SettingId
{
    Language,
    StartPage,
    PhotoOrder,
    MoveNextAfterRating,
    Tips,
    ShowTipsAgain,
    ThemeMode,
    Colours,
    InfoDetails,
    ManageTags,
    AutoTagList,
    TagLanguage,
    TagCount,
    KeepDatesInSync,
    PlaceNameLanguage,
    GpsTracks,
    CameraTimeZone,
    CameraClockAhead,
    TrackGap,
    CropShape,
    BeautyLook,
    FavouriteApps,
    BackUpBeforeOpenWith,
    TimePerPhoto,
    PhotosShown,
    BetweenPhotos,
    SpecialAnimations,
    TitleCard,
    Captions,
    PeopleNames,
    StartFromHome,
    Music,
    WhichSongs,
    Song,
    EndWithSong,
    WhySong,
    MusicFolders,
    BeatAndMoodModels,
    HighlightStars,
    PhotosPerPlay,
    MeaningSearch,
    FindPeople,
    AutoTagging,
    FindDuplicates,
    CheckQuality,
    SyncAllDates,
    AddPlaceNames,
    FaceModel,
    ProcessorOnly,
    PrivateMode,
    LeaveOutGps,
    GooglePhotos,
    OneDrive,
    AutomaticUpdates,
    CheckForUpdates,
    UpdateChannel,
    About,
    KeyboardShortcuts,
}

/// <summary>A page of Settings: its English name (translated where it is shown) and its icon.</summary>
public sealed record SettingsPageInfo(SettingsPage Page, string Name, string Glyph);

/// <summary>A setting and the page it is on.</summary>
public sealed record SettingInfo(SettingId Id, SettingsPage Page);

/// <summary>
/// The one list of Settings pages and what is on them. The Settings dialog, the command box (Ctrl+K), links
/// inside the app and hints that name a page all read it, so a setting that moves is changed here only.
/// </summary>
public static class SettingsCatalog
{
    public static IReadOnlyList<SettingsPageInfo> Pages { get; } =
    [
        new(SettingsPage.General, TrLater("General"), "\uE713"),
        new(SettingsPage.Appearance, TrLater("Appearance"), "\uE790"),
        new(SettingsPage.Tags, TrLater("Tags"), "\uE8EC"),
        new(SettingsPage.DatesAndPlaces, TrLater("Dates and places"), "\uE787"),
        new(SettingsPage.Editing, TrLater("Editing"), "\uE7A8"),
        new(SettingsPage.SlideshowAndDiscover, TrLater("Slideshow and Discover"), "\uE714"),
        new(SettingsPage.AiAndBackground, TrLater("AI and background"), "\uE99A"),
        new(SettingsPage.SharingAndPrivacy, TrLater("Sharing and privacy"), "\uE72E"),
        new(SettingsPage.AboutAndUpdates, TrLater("About and updates"), "\uE946"),
    ];

    public static IReadOnlyList<SettingInfo> Settings { get; } =
    [
        new(SettingId.Language, SettingsPage.General),
        new(SettingId.StartPage, SettingsPage.General),
        new(SettingId.PhotoOrder, SettingsPage.General),
        new(SettingId.MoveNextAfterRating, SettingsPage.General),
        new(SettingId.Tips, SettingsPage.General),
        new(SettingId.ShowTipsAgain, SettingsPage.General),
        new(SettingId.ThemeMode, SettingsPage.Appearance),
        new(SettingId.Colours, SettingsPage.Appearance),
        new(SettingId.InfoDetails, SettingsPage.Appearance),
        new(SettingId.ManageTags, SettingsPage.Tags),
        new(SettingId.AutoTagList, SettingsPage.Tags),
        new(SettingId.TagLanguage, SettingsPage.Tags),
        new(SettingId.TagCount, SettingsPage.Tags),
        new(SettingId.KeepDatesInSync, SettingsPage.DatesAndPlaces),
        new(SettingId.PlaceNameLanguage, SettingsPage.DatesAndPlaces),
        new(SettingId.GpsTracks, SettingsPage.DatesAndPlaces),
        new(SettingId.CameraTimeZone, SettingsPage.DatesAndPlaces),
        new(SettingId.CameraClockAhead, SettingsPage.DatesAndPlaces),
        new(SettingId.TrackGap, SettingsPage.DatesAndPlaces),
        new(SettingId.CropShape, SettingsPage.Editing),
        new(SettingId.BeautyLook, SettingsPage.Editing),
        new(SettingId.FavouriteApps, SettingsPage.Editing),
        new(SettingId.BackUpBeforeOpenWith, SettingsPage.Editing),
        new(SettingId.TimePerPhoto, SettingsPage.SlideshowAndDiscover),
        new(SettingId.PhotosShown, SettingsPage.SlideshowAndDiscover),
        new(SettingId.BetweenPhotos, SettingsPage.SlideshowAndDiscover),
        new(SettingId.SpecialAnimations, SettingsPage.SlideshowAndDiscover),
        new(SettingId.TitleCard, SettingsPage.SlideshowAndDiscover),
        new(SettingId.Captions, SettingsPage.SlideshowAndDiscover),
        new(SettingId.PeopleNames, SettingsPage.SlideshowAndDiscover),
        new(SettingId.StartFromHome, SettingsPage.SlideshowAndDiscover),
        new(SettingId.Music, SettingsPage.SlideshowAndDiscover),
        new(SettingId.WhichSongs, SettingsPage.SlideshowAndDiscover),
        new(SettingId.Song, SettingsPage.SlideshowAndDiscover),
        new(SettingId.EndWithSong, SettingsPage.SlideshowAndDiscover),
        new(SettingId.WhySong, SettingsPage.SlideshowAndDiscover),
        new(SettingId.MusicFolders, SettingsPage.SlideshowAndDiscover),
        new(SettingId.BeatAndMoodModels, SettingsPage.SlideshowAndDiscover),
        new(SettingId.HighlightStars, SettingsPage.SlideshowAndDiscover),
        new(SettingId.PhotosPerPlay, SettingsPage.SlideshowAndDiscover),
        new(SettingId.MeaningSearch, SettingsPage.AiAndBackground),
        new(SettingId.FindPeople, SettingsPage.AiAndBackground),
        new(SettingId.AutoTagging, SettingsPage.AiAndBackground),
        new(SettingId.FindDuplicates, SettingsPage.AiAndBackground),
        new(SettingId.CheckQuality, SettingsPage.AiAndBackground),
        new(SettingId.SyncAllDates, SettingsPage.AiAndBackground),
        new(SettingId.AddPlaceNames, SettingsPage.AiAndBackground),
        new(SettingId.FaceModel, SettingsPage.AiAndBackground),
        new(SettingId.ProcessorOnly, SettingsPage.AiAndBackground),
        new(SettingId.PrivateMode, SettingsPage.SharingAndPrivacy),
        new(SettingId.LeaveOutGps, SettingsPage.SharingAndPrivacy),
        new(SettingId.GooglePhotos, SettingsPage.SharingAndPrivacy),
        new(SettingId.OneDrive, SettingsPage.SharingAndPrivacy),
        new(SettingId.AutomaticUpdates, SettingsPage.AboutAndUpdates),
        new(SettingId.CheckForUpdates, SettingsPage.AboutAndUpdates),
        new(SettingId.UpdateChannel, SettingsPage.AboutAndUpdates),
        new(SettingId.About, SettingsPage.AboutAndUpdates),
        new(SettingId.KeyboardShortcuts, SettingsPage.AboutAndUpdates),
    ];

    public static SettingsPageInfo Page(SettingsPage page) => Pages.First(p => p.Page == page);

    public static SettingsPage PageOf(SettingId setting) => Settings.First(s => s.Id == setting).Page;

    /// <summary>The English name of the page a setting is on, for hints such as "Settings › {0}".</summary>
    public static string PageNameOf(SettingId setting) => Page(PageOf(setting)).Name;
}
