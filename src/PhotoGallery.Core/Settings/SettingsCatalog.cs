using static PhotoGallery.Core.Localization.Strings;

namespace PhotoGallery.Core.Settings;

/// <summary>The pages of the Settings dialog, in the order it lists them.</summary>
public enum SettingsPage
{
    App,
    Slideshow,
    Appearance,
    Tags,
    DatesAndPlaces,
    GpsTracks,
    Editing,
    LinkedApps,
    Keyboard,
    Info,
}

/// <summary>Every setting, by a name that stays when it moves to another page or is called something else.</summary>
public enum SettingId
{
    Language,
    StartPage,
    PhotoOrder,
    MoveNextAfterRating,
    FindPeople,
    FindDuplicates,
    CheckQuality,
    Tips,
    ShowTipsAgain,
    InfoDetails,
    PrivateMode,
    AutomaticUpdates,
    CheckForUpdates,
    UpdateChannel,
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
    ThemeMode,
    Colours,
    ManageTags,
    AutoTagList,
    TagLanguage,
    TagCount,
    MeaningSearch,
    AutoTagging,
    KeepDatesInSync,
    PlaceNameLanguage,
    SyncAllDates,
    AddPlaceNames,
    GpsTracks,
    CameraTimeZone,
    CameraClockAhead,
    TrackGap,
    CropShape,
    BeautyLook,
    FavouriteApps,
    BackUpBeforeOpenWith,
    ProcessorOnly,
    FaceModel,
    LeaveOutGps,
    GooglePhotos,
    OneDrive,
    KeyboardShortcuts,
    About,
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
        new(SettingsPage.App, TrLater("App"), "\uECAA"),
        new(SettingsPage.Slideshow, TrLater("Slideshow"), "\uE714"),
        new(SettingsPage.Appearance, TrLater("Appearance"), "\uE790"),
        new(SettingsPage.Tags, TrLater("Tags"), "\uE8EC"),
        new(SettingsPage.DatesAndPlaces, TrLater("Dates and places"), "\uE787"),
        new(SettingsPage.GpsTracks, TrLater("GPS tracks"), "\uE81D"),
        new(SettingsPage.Editing, TrLater("Editing"), "\uE7A8"),
        new(SettingsPage.LinkedApps, TrLater("Linked apps"), "\uE71B"),
        new(SettingsPage.Keyboard, TrLater("Keyboard"), "\uE765"),
        new(SettingsPage.Info, TrLater("Info"), "\uE946"),
    ];

    public static IReadOnlyList<SettingInfo> Settings { get; } =
    [
        new(SettingId.Language, SettingsPage.App),
        new(SettingId.StartPage, SettingsPage.App),
        new(SettingId.PhotoOrder, SettingsPage.App),
        new(SettingId.MoveNextAfterRating, SettingsPage.App),
        new(SettingId.FindPeople, SettingsPage.App),
        new(SettingId.FindDuplicates, SettingsPage.App),
        new(SettingId.CheckQuality, SettingsPage.App),
        new(SettingId.Tips, SettingsPage.App),
        new(SettingId.ShowTipsAgain, SettingsPage.App),
        new(SettingId.InfoDetails, SettingsPage.App),
        new(SettingId.PrivateMode, SettingsPage.App),
        new(SettingId.AutomaticUpdates, SettingsPage.App),
        new(SettingId.CheckForUpdates, SettingsPage.App),
        new(SettingId.UpdateChannel, SettingsPage.App),
        new(SettingId.TimePerPhoto, SettingsPage.Slideshow),
        new(SettingId.PhotosShown, SettingsPage.Slideshow),
        new(SettingId.BetweenPhotos, SettingsPage.Slideshow),
        new(SettingId.SpecialAnimations, SettingsPage.Slideshow),
        new(SettingId.TitleCard, SettingsPage.Slideshow),
        new(SettingId.Captions, SettingsPage.Slideshow),
        new(SettingId.PeopleNames, SettingsPage.Slideshow),
        new(SettingId.StartFromHome, SettingsPage.Slideshow),
        new(SettingId.Music, SettingsPage.Slideshow),
        new(SettingId.WhichSongs, SettingsPage.Slideshow),
        new(SettingId.Song, SettingsPage.Slideshow),
        new(SettingId.EndWithSong, SettingsPage.Slideshow),
        new(SettingId.WhySong, SettingsPage.Slideshow),
        new(SettingId.MusicFolders, SettingsPage.Slideshow),
        new(SettingId.BeatAndMoodModels, SettingsPage.Slideshow),
        new(SettingId.HighlightStars, SettingsPage.Slideshow),
        new(SettingId.PhotosPerPlay, SettingsPage.Slideshow),
        new(SettingId.ThemeMode, SettingsPage.Appearance),
        new(SettingId.Colours, SettingsPage.Appearance),
        new(SettingId.ManageTags, SettingsPage.Tags),
        new(SettingId.AutoTagList, SettingsPage.Tags),
        new(SettingId.TagLanguage, SettingsPage.Tags),
        new(SettingId.TagCount, SettingsPage.Tags),
        new(SettingId.MeaningSearch, SettingsPage.Tags),
        new(SettingId.AutoTagging, SettingsPage.Tags),
        new(SettingId.KeepDatesInSync, SettingsPage.DatesAndPlaces),
        new(SettingId.PlaceNameLanguage, SettingsPage.DatesAndPlaces),
        new(SettingId.SyncAllDates, SettingsPage.DatesAndPlaces),
        new(SettingId.AddPlaceNames, SettingsPage.DatesAndPlaces),
        new(SettingId.GpsTracks, SettingsPage.GpsTracks),
        new(SettingId.CameraTimeZone, SettingsPage.GpsTracks),
        new(SettingId.CameraClockAhead, SettingsPage.GpsTracks),
        new(SettingId.TrackGap, SettingsPage.GpsTracks),
        new(SettingId.CropShape, SettingsPage.Editing),
        new(SettingId.BeautyLook, SettingsPage.Editing),
        new(SettingId.FavouriteApps, SettingsPage.Editing),
        new(SettingId.BackUpBeforeOpenWith, SettingsPage.Editing),
        new(SettingId.ProcessorOnly, SettingsPage.Editing),
        new(SettingId.FaceModel, SettingsPage.Editing),
        new(SettingId.LeaveOutGps, SettingsPage.LinkedApps),
        new(SettingId.GooglePhotos, SettingsPage.LinkedApps),
        new(SettingId.OneDrive, SettingsPage.LinkedApps),
        new(SettingId.KeyboardShortcuts, SettingsPage.Keyboard),
        new(SettingId.About, SettingsPage.Info),
    ];

    public static SettingsPageInfo Page(SettingsPage page) => Pages.First(p => p.Page == page);

    public static SettingsPage PageOf(SettingId setting) => Settings.First(s => s.Id == setting).Page;

    /// <summary>The English name of the page a setting is on, for hints such as "Settings › {0}".</summary>
    public static string PageNameOf(SettingId setting) => Page(PageOf(setting)).Name;
}
