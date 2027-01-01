using PhotoGallery.Core.Albums;
using PhotoGallery.Core.Culling;
using PhotoGallery.Core.Discover;
using PhotoGallery.Core.Library;
using PhotoGallery.Core.Slideshow;

namespace PhotoGallery.App.ViewModels;

/// <summary>
/// The Discover page (DS-1): highlights worked out by Core's <see cref="Highlights"/> from the index, kept until the
/// index, private mode, the minimum stars or the date change. Read-only and local: nothing is written or sent.
/// </summary>
public sealed partial class MainViewModel
{
    private HighlightSet? _highlights;
    private (long Change, bool Private, int MinRating, DateTime Day) _highlightsKey;

    /// <summary>The choices for the fewest stars a highlight needs, as Settings lists them.</summary>
    public int DiscoverMinRating => Math.Clamp(_settings.DiscoverStars, Highlights.Automatic, 5);

    /// <summary>How many photos one play from Discover shows (a longer list is sampled at random).</summary>
    public int DiscoverPlayCount => SlideSampler.ClampCount(_settings.DiscoverPlayCount);

    public void SaveDiscoverPlayCount(int count)
    {
        count = SlideSampler.ClampCount(count);
        if (count == _settings.DiscoverPlayCount)
            return;
        _settings.DiscoverPlayCount = count;
        _settings.Save(SettingsPath);
    }

    public void SaveDiscoverMinRating(int stars)
    {
        stars = Math.Clamp(stars, Highlights.Automatic, 5);
        if (stars == _settings.DiscoverStars)
            return;
        _settings.DiscoverStars = stars;
        _settings.Save(SettingsPath);
        _highlights = null;
    }

    /// <summary>The highlights, from the cache when nothing changed since they were last worked out.</summary>
    public async Task<HighlightSet> HighlightsAsync()
    {
        var today = DateTime.Today;
        var key = (await Task.Run(() => _index.ChangeCount), IsPrivateMode, DiscoverMinRating, today);
        if (_highlights is { } cached && key == _highlightsKey)
            return cached;
        var minRating = DiscoverMinRating;
        var folders = _settings.Folders.ToList();
        var showPrivate = IsPrivateMode;
        var (photos, albums) = await Task.Run(() =>
        {
            var all = _index.Search(new PhotoQuery());
            var spans = Album.LoadAll(folders, _index)
                .Where(a => a.From is not null && a.To is not null && (showPrivate || !PrivateMarks.IsFolderPrivate(a.Folder)))
                .Select(a => new AlbumSpan(a.Folder, a.Name, a.From!.Value, a.To!.Value))
                .ToList();
            return (all, spans);
        });
        var stackOf = await HighlightStacksAsync(photos.Where(p => minRating == Highlights.Automatic
            ? !p.Rejected && p.DateTaken is not null // trips and years may widen to any of them
            : Highlights.IsHighlight(p, minRating)).ToList());
        var hidden = HiddenPeople;
        var set = await Task.Run(() => Highlights.Build(photos, today, minRating, p => stackOf.GetValueOrDefault(p.Path), albums,
                                                        hiddenPeople: hidden));
        (_highlights, _highlightsKey) = (set, key);
        return set;
    }

    /// <summary>
    /// Which stack of similar shots each highlight is in (by the path of the stack's first photo), so a stack counts
    /// once; the same picture vectors, fingerprints and stack marks as the grid's Stacks.
    /// </summary>
    private async Task<Dictionary<string, string>> HighlightStacksAsync(IReadOnlyList<IndexedPhoto> photos)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (photos.Count < 2)
            return result;
        try
        {
            var vectors = await VectorsAsync();
            var hashes = await Task.Run(_index.GetPictureHashes);
            var marks = _shotMarks ??= await Task.Run(_index.GetShotMarks);
            var groups = await Task.Run(() => SimilarShots.Find(photos, (a, b, apart) =>
                SimilarShots.Alike(vectors.Get(a.Path), vectors.Get(b.Path), hashes.GetValueOrDefault(a.Path), hashes.GetValueOrDefault(b.Path), apart), marks));
            foreach (var group in groups)
            {
                foreach (var photo in group.Photos)
                    result[photo.Path] = group.Photos[0].Path;
            }
        }
        catch (Exception ex)
        {
            App.Trace($"discover stacks: {ex.Message}");
        }
        return result;
    }

    /// <summary>The slides of a shelf, in the order shown; the highlights already follow the slideshow's rules.</summary>
    public IReadOnlyList<Slide> SlidesOf(IEnumerable<IndexedPhoto> photos) =>
        SlidePlaylist.Build(photos.Select(p => new SlideCandidate(p.Path, p.IsVideo, p.Rating, p.Rejected, Taken: p.DateTaken?.Local, Place: PlaceOf(p), Faces: FacesOf(p), Country: p.Place?.CountryCode, Tags: p.Tags, Aspect: AspectOf(p))));
}
