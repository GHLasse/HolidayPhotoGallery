using PhotoGallery.Core.Library;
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
            ? new SlidePlace(g.Latitude, g.Longitude, photo.Place?.City ?? photo.Place?.State ?? photo.Place?.Country)
            : null;

    /// <summary>The named faces of a photo for the face to face move: upright, the people hidden in Discover left out.</summary>
    internal IReadOnlyList<SlideFace> FacesOf(IndexedPhoto photo) => SlideFaces.Of(photo.People, photo.Orientation, HiddenPeople);

    public bool SlideshowLightTable => _settings.SlideshowLightTable;

    public void SaveSlideshow(int seconds, int minRating, bool lightTable)
    {
        if (seconds == _settings.SlideshowSeconds && minRating == _settings.SlideshowMinRating && lightTable == _settings.SlideshowLightTable)
            return;
        _settings.SlideshowLightTable = lightTable;
        _settings.SlideshowSeconds = seconds;
        _settings.SlideshowMinRating = minRating;
        _settings.Save(SettingsPath);
    }

    /// <summary>
    /// The slides for photos as they are listed (the grid's order). Private photos never get this far outside
    /// private mode: the index leaves them out of every search.
    /// </summary>
    public IReadOnlyList<Slide> SlidesOf(IEnumerable<PhotoItemViewModel> items) =>
        SlidePlaylist.Build(items.Select(i => new SlideCandidate(i.Path, i.IsVideo, i.Rating, i.Photo.Rejected,
                                                                 Taken: i.Photo.DateTaken?.Local, Place: PlaceOf(i.Photo), Faces: FacesOf(i.Photo),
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
                                                                        Taken: i.Photo.DateTaken?.Local, Place: PlaceOf(i.Photo), Faces: FacesOf(i.Photo),
                                                                        StackKey: stackOf.TryGetValue(i, out var s) ? s.Key : null,
                                                                        IsStackBest: stackOf.TryGetValue(i, out var b) && b.Best)),
                                   SlideshowMinRating, IsPrivateMode);
    }

    /// <summary>What to say when a show has nothing to play.</summary>
    public string NoSlidesText => SlideshowMinRating > 0
        ? Tr("No photos with {0} stars or more to show. The minimum rating is set in Settings › App.", SlideshowMinRating)
        : Tr("No photos to show: rejected photos are left out of slideshows.");
}
