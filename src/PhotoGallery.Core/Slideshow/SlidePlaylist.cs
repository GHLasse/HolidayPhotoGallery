namespace PhotoGallery.Core.Slideshow;

/// <summary>A photo or video offered for a slideshow, in the order it would be shown.</summary>
/// <param name="StackKey">The similar-shot stack the photo is in (any key the caller likes), or null.</param>
/// <param name="IsStackBest">Whether it is its stack's cover (the sharpest or the one picked).</param>
public sealed record SlideCandidate(string Path, bool IsVideo, int Rating = 0, bool Rejected = false,
                                    bool IsPrivate = false, string? StackKey = null, bool IsStackBest = false,
                                    DateTime? Taken = null, SlidePlace? Place = null,
                                    IReadOnlyList<SlideFace>? Faces = null, string? Country = null,
                                    IReadOnlyList<string>? Tags = null, double? Aspect = null);

/// <summary>One slide of a slideshow: a photo shown for the time per photo, or a video played to its end.</summary>
/// <param name="Taken">When it was taken (local time), if known: the ambient transitions use it to tell a new day.</param>
/// <param name="Place">Where it was taken, if known: a long way between two slides can become a plane flight.</param>
/// <param name="Faces">The named faces on the photo (upright boxes, none hidden), for the face to face move.</param>
/// <param name="Country">The two-letter ISO code of the country it was taken in, if known (for the show's music).</param>
/// <param name="Tags">Its tags, auto tags included (for the show's music).</param>
/// <param name="Aspect">The upright photo's width over height, if known (for the names on faces).</param>
/// <param name="Story">The number of the story the slide belongs to in the endless show (<see cref="Discover.StoryShow"/>); 0 in every other show. Only a new story gets a special move.</param>
/// <param name="Opens">For the first slide of a story: the key of the special move that leads into it (<see cref="AmbientOptions"/>).</param>
/// <param name="About">For the first slide of a story: what the story is about, for its caption.</param>
/// <param name="Skipped">A few of the photos a sampled show (Discover) left out just before this slide, in order: the washing line move hangs them between the two photos.</param>
public sealed record Slide(string Path, bool IsVideo, DateTime? Taken = null, SlidePlace? Place = null, IReadOnlyList<Slide>? Skipped = null,
                         IReadOnlyList<SlideFace>? Faces = null, string? Country = null, IReadOnlyList<string>? Tags = null, double? Aspect = null,
                         int Story = 0, string? Opens = null, StoryAbout? About = null);

/// <summary>Where a slide was taken: the GPS position, a short name for it (the city, else the region or country) and the country's name.</summary>
public sealed record SlidePlace(double Latitude, double Longitude, string? Name = null, string? CountryName = null,
                                string? City = null, string? State = null)
{
    public Metadata.GeoPosition Position => new(Latitude, Longitude);
}

/// <summary>
/// Which photos a slideshow shows (AL-3), from an album, the current filter or the selection. The same rules hold
/// wherever a show starts, and later for the Discover page's ambient mode (DS-2) and a video made from a show:
/// <list type="bullet">
/// <item>rejected photos are never shown, whatever filter found them;</item>
/// <item>private photos (P-1) only in private mode;</item>
/// <item>similar shots count once: a stack shows its cover, or its first photo when the cover isn't among them;</item>
/// <item>with a minimum rating, only photos and videos with at least that many stars.</item>
/// </list>
/// The order is kept as it came, so a show runs like the grid it was started from.
/// </summary>
public static class SlidePlaylist
{
    public static IReadOnlyList<Slide> Build(IEnumerable<SlideCandidate> candidates, int minRating = 0, bool showPrivate = false)
    {
        var kept = candidates
            .Where(c => !c.Rejected && (showPrivate || !c.IsPrivate) && c.Rating >= Math.Clamp(minRating, 0, 5))
            .ToList();
        // A stack is shown by its cover; without the cover among the photos, by the first of the stack shown.
        var stackShownBy = new Dictionary<string, SlideCandidate>(StringComparer.Ordinal);
        foreach (var c in kept)
        {
            if (c.StackKey is not { } key)
                continue;
            if (!stackShownBy.TryGetValue(key, out var chosen) || (c.IsStackBest && !chosen.IsStackBest))
                stackShownBy[key] = c;
        }
        var slides = new List<Slide>(kept.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in kept)
        {
            if (c.StackKey is { } key && !ReferenceEquals(stackShownBy[key], c))
                continue;
            if (seen.Add(c.Path))
                slides.Add(new Slide(c.Path, c.IsVideo, c.Taken, c.Place, Faces: c.Faces, Country: c.Country, Tags: c.Tags, Aspect: c.Aspect));
        }
        return slides;
    }
}
