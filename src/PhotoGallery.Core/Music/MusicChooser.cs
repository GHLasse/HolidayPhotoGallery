using PhotoGallery.Core.Slideshow;

namespace PhotoGallery.Core.Music;

/// <summary>Why a song was chosen, for a tooltip and for tests.</summary>
public enum MusicReason
{
    Occasion, RegionalParty, Party, Region, Scenery, OldPhotos, Fallback, Picked,
}

/// <summary>The songs for a show in playing order, and why the first one was chosen.</summary>
public sealed record MusicPlan(IReadOnlyList<MusicTrack> Tracks, MusicReason Reason)
{
    public static MusicPlan None { get; } = new([], MusicReason.Fallback);

    public MusicTrack? First => Tracks.Count > 0 ? Tracks[0] : null;
}

/// <summary>
/// Picks the music for a slideshow from where and what its photos show (no sound analysis). Rules, in order:
/// <list type="number">
/// <item>an occasion in the tags (wedding, kids, winter, action, remembering) on at least a quarter of the photos;</item>
/// <item>a party (party, festival, concert, parade tags on a quarter), with a song of the region when there is one;</item>
/// <item>the region: the country of at least 40 % of the photos that have a place, unless it is the home country;</item>
/// <item>scenery: the song whose tags the most photos carry (at least a fifth);</item>
/// <item>a show of old photos (median year 20 or more years back) gets the "old photos" song;</item>
/// <item>otherwise a general song.</item>
/// </list>
/// Several songs fit the same rule: the best first, then the others. They are rotated by <c>seed</c> (so the same
/// show doesn't always start with the same song, but a given seed always gives the same order).
/// </summary>
public static class MusicChooser
{
    public const double OccasionShare = 0.25, RegionShare = 0.40, SceneryShare = 0.20, OldPhotoYears = 20;

    public static MusicPlan Choose(IReadOnlyList<Slide> slides, IEnumerable<MusicTrack> tracks, Func<MusicTrack, bool> available,
                                   string? homeCountry = null, int seed = 0, DateTime? today = null)
    {
        var pool = tracks.Where(t => !t.Pending && available(t)).ToList();
        if (slides.Count == 0 || pool.Count == 0)
            return MusicPlan.None;
        var shares = pool.ToDictionary(t => t, t => Share(slides, t));

        // 1. An occasion.
        var occasion = pool.Where(t => t.Role is { } r && MusicRoles.Occasions.Contains(r) && shares[t] >= OccasionShare)
                           .OrderByDescending(t => shares[t]).ThenBy(t => pool.IndexOf(t)).ToList();
        if (occasion.Count > 0)
            return Plan(occasion, pool, MusicReason.Occasion, seed, shares);

        var country = DominantCountry(slides, homeCountry);

        // 2. A party, in the region's style when there is a song for it.
        var party = pool.Where(t => t.Role == MusicRoles.Party && shares[t] >= OccasionShare)
                        .OrderByDescending(t => shares[t]).ThenBy(t => pool.IndexOf(t)).ToList();
        if (party.Count > 0)
        {
            var regional = country is null ? [] : party.Where(t => t.Countries.Contains(country, StringComparer.OrdinalIgnoreCase)).ToList();
            return regional.Count > 0 ? Plan(regional, pool, MusicReason.RegionalParty, seed, shares)
                                      : Plan(party, pool, MusicReason.Party, seed, shares);
        }

        // 3. The region.
        if (country is not null)
        {
            var region = pool.Where(t => t.Role is null or MusicRoles.City && t.Countries.Contains(country, StringComparer.OrdinalIgnoreCase))
                             .OrderByDescending(t => shares[t]).ThenBy(t => pool.IndexOf(t)).ToList();
            if (region.Count > 0)
                return Plan(region, pool, MusicReason.Region, seed, shares);
        }

        // 4. Scenery.
        var scenery = pool.Where(t => t.Role is null or MusicRoles.City && shares[t] >= SceneryShare)
                          .OrderByDescending(t => shares[t]).ThenBy(t => pool.IndexOf(t)).ToList();
        if (scenery.Count > 0)
            return Plan(scenery, pool, MusicReason.Scenery, seed, shares);

        // 5. Old photos.
        if (IsOld(slides, today ?? DateTime.Today))
        {
            var old = pool.Where(t => t.Role == MusicRoles.OldPhotos).ToList();
            if (old.Count > 0)
                return Plan(old, pool, MusicReason.OldPhotos, seed, shares);
        }

        // 6. Anything general.
        var fallback = pool.Where(t => t.Role == MusicRoles.Fallback).ToList();
        if (fallback.Count == 0)
            fallback = pool.Where(t => t.Role is null).ToList();
        return fallback.Count == 0 ? MusicPlan.None : Plan(fallback, pool, MusicReason.Fallback, seed, shares);
    }

    /// <summary>A show with one song the user picked: it plays first, the others follow like for an automatic show.</summary>
    public static MusicPlan Picked(MusicTrack track, IEnumerable<MusicTrack> others, Func<MusicTrack, bool> available) =>
        new([track, .. others.Where(t => t != track && !t.Pending && available(t) && t.Role is null or MusicRoles.Fallback)], MusicReason.Picked);

    /// <summary>The share of the slides (0 to 1) that carry any of a song's tags.</summary>
    public static double Share(IReadOnlyList<Slide> slides, MusicTrack track)
    {
        if (slides.Count == 0 || track.Tags.Count == 0)
            return 0;
        var hits = slides.Count(s => s.Tags is { Count: > 0 } tags && tags.Any(tag => Matches(tag, track.Tags)));
        return (double)hits / slides.Count;
    }

    /// <summary>
    /// Whether a photo tag is one of the wanted words: any part of a tag path ("Places/Beach") equals a word, or
    /// (for words of five letters or more) contains it ("Beach holiday").
    /// </summary>
    public static bool Matches(string tag, IReadOnlyList<string> words)
    {
        foreach (var part in tag.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            foreach (var word in words)
            {
                if (part.Equals(word, StringComparison.OrdinalIgnoreCase) ||
                    (word.Length >= 5 && part.Contains(word, StringComparison.OrdinalIgnoreCase)))
                    return true;
            }
        }
        return false;
    }

    /// <summary>The country most photos with a place were taken in, when it holds at least 40 % of them and isn't home.</summary>
    public static string? DominantCountry(IReadOnlyList<Slide> slides, string? homeCountry)
    {
        var placed = slides.Where(s => !string.IsNullOrEmpty(s.Country)).ToList();
        if (placed.Count == 0)
            return null;
        var top = placed.GroupBy(s => s.Country!, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).First();
        if ((double)top.Count() / placed.Count < RegionShare)
            return null;
        return string.Equals(top.Key, homeCountry, StringComparison.OrdinalIgnoreCase) ? null : top.Key.ToUpperInvariant();
    }

    private static bool IsOld(IReadOnlyList<Slide> slides, DateTime today)
    {
        var years = slides.Where(s => s.Taken is not null).Select(s => s.Taken!.Value.Year).Order().ToList();
        return years.Count > 0 && today.Year - years[years.Count / 2] >= OldPhotoYears;
    }

    // The chosen group rotated by the seed, then the songs of a general kind to follow (so a long show goes on).
    private static MusicPlan Plan(List<MusicTrack> chosen, List<MusicTrack> pool, MusicReason reason, int seed,
                                  Dictionary<MusicTrack, double> shares)
    {
        var top = shares[chosen[0]];
        // Songs about as good as the best rotate; weaker ones keep their place behind them.
        var equal = chosen.TakeWhile(t => Math.Abs(shares[t] - top) < 1e-9).ToList();
        var rest = chosen.Skip(equal.Count).ToList();
        var shift = equal.Count > 1 ? Math.Abs(seed) % equal.Count : 0;
        var ordered = equal.Skip(shift).Concat(equal.Take(shift)).Concat(rest).ToList();
        foreach (var t in pool.Where(t => t.Role == MusicRoles.Fallback && !ordered.Contains(t)))
            ordered.Add(t);
        return new MusicPlan(ordered, reason);
    }
}
