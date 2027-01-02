using PhotoGallery.Core.Slideshow;

namespace PhotoGallery.Core.Music;

/// <summary>Why a song was chosen, for a tooltip and for tests.</summary>
public enum MusicReason
{
    Occasion, RegionalParty, Party, Region, Scenery, OldPhotos, Fallback, Picked, OwnMusic,
}

/// <summary>The facts about a show's photos behind the choice of a song (<see cref="MusicChooser.Facts"/>).</summary>
public sealed record ChoiceFacts(int Photos, IReadOnlyList<(string Tag, float Share)> TopTags,
    IReadOnlyList<(string Tag, float Share)> MatchingTags, float MatchingShare, string? MainCountry, string? RegionCountry, int? Year);

/// <summary>The songs for a show in playing order, and why the first one was chosen.</summary>
public sealed record MusicPlan(IReadOnlyList<Song> Tracks, MusicReason Reason, bool OpensByName = false)
{
    public static MusicPlan None { get; } = new([], MusicReason.Fallback);

    public Song? First => Tracks.Count > 0 ? Tracks[0] : null;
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
    /// <summary>
    /// What these slides hold that speaks for (or against) a song, for the "why this song" note: the most used tags,
    /// the tags that match the song's and on how many photos, the country most photos are from and the middle year.
    /// </summary>
    public static ChoiceFacts Facts(IReadOnlyList<Slide> slides, Song? song, string? homeCountry)
    {
        static string Leaf(string tag) => tag.Split('/', '|')[^1].Trim();
        List<(string Tag, float Share)> Top(Func<string, bool> wanted) => slides
            .SelectMany(s => (s.Tags ?? []).Select(Leaf).Where(t => t.Length > 0 && wanted(t)).Distinct(StringComparer.OrdinalIgnoreCase))
            .GroupBy(t => t, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Take(3).Select(g => (g.Key, (float)g.Count() / slides.Count)).ToList();
        var matching = song is null || song.Tags.Count == 0 ? [] : Top(t => Matches(t, song.Tags));
        var share = song is null || song.Tags.Count == 0 || slides.Count == 0 ? 0 : (float)Share(slides, song);
        var country = slides.Where(s => !string.IsNullOrEmpty(s.Country)).GroupBy(s => s.Country!.ToUpperInvariant())
            .OrderByDescending(g => g.Count()).FirstOrDefault()?.Key;
        var years = slides.Select(s => s.Taken?.Year).OfType<int>().Order().ToList();
        return new ChoiceFacts(slides.Count, Top(_ => true), matching, share, country,
            DominantCountry(slides, homeCountry), years.Count > 0 ? years[years.Count / 2] : null);
    }

    public const double OccasionShare = 0.25, RegionShare = 0.40, SceneryShare = 0.20, OldPhotoYears = 20;

    /// <summary>A show spanning more than this many days is a long trip: a few photos of an occasion don't make its character.</summary>
    public const int LongShowDays = 21;

    /// <summary>What share of a long show an occasion needs (it has to be most of what the trip is about).</summary>
    public const double LongOccasionShare = 0.50;

    public static MusicPlan Choose(IReadOnlyList<Slide> slides, IEnumerable<Song> tracks, Func<Song, bool> available,
                                   string? homeCountry = null, int seed = 0, DateTime? today = null,
                                   IReadOnlyList<string>? openers = null)
    {
        var pool = tracks.Where(t => !t.Pending && available(t)).ToList();
        if (slides.Count == 0 || pool.Count == 0)
            return MusicPlan.None;
        var shares = pool.ToDictionary(t => t, t => Share(slides, t));
        var needed = RequiredOccasionShare(slides);

        // 1. An occasion.
        var occasion = pool.Where(t => t.Role is { } r && MusicRoles.Occasions.Contains(r) && shares[t] >= needed)
                           .OrderByDescending(t => shares[t]).ThenBy(t => pool.IndexOf(t)).ToList();
        if (occasion.Count > 0)
            return Plan(occasion, pool, MusicReason.Occasion, seed, shares, openers);

        var country = DominantCountry(slides, homeCountry);

        // 2. A party, in the region's style when there is a song for it.
        var party = pool.Where(t => t.Role == MusicRoles.Party && shares[t] >= needed)
                        .OrderByDescending(t => shares[t]).ThenBy(t => pool.IndexOf(t)).ToList();
        if (party.Count > 0)
        {
            var regional = country is null ? [] : party.Where(t => t.Countries.Contains(country, StringComparer.OrdinalIgnoreCase)).ToList();
            return regional.Count > 0 ? Plan(regional, pool, MusicReason.RegionalParty, seed, shares, openers)
                                      : Plan(party, pool, MusicReason.Party, seed, shares, openers);
        }

        // 3. The region.
        if (country is not null)
        {
            var region = pool.Where(t => t.Role is null or MusicRoles.City && t.Countries.Contains(country, StringComparer.OrdinalIgnoreCase))
                             .OrderByDescending(t => shares[t]).ThenBy(t => pool.IndexOf(t)).ToList();
            if (region.Count > 0)
                return Plan(region, pool, MusicReason.Region, seed, shares, openers);
        }

        // 4. Scenery.
        var scenery = pool.Where(t => t.Role is null or MusicRoles.City && shares[t] >= SceneryShare)
                          .OrderByDescending(t => shares[t]).ThenBy(t => pool.IndexOf(t)).ToList();
        if (scenery.Count > 0)
            return Plan(scenery, pool, MusicReason.Scenery, seed, shares, openers);

        // 5. Old photos.
        if (IsOld(slides, today ?? DateTime.Today))
        {
            var old = pool.Where(t => t.Role == MusicRoles.OldPhotos).ToList();
            if (old.Count > 0)
                return Plan(old, pool, MusicReason.OldPhotos, seed, shares, openers);
        }

        // 6. Anything general.
        var fallback = pool.Where(t => t.Role == MusicRoles.Fallback).ToList();
        if (fallback.Count == 0)
            fallback = pool.Where(t => t.Role is null).ToList();
        return fallback.Count == 0 ? MusicPlan.None : Plan(fallback, pool, MusicReason.Fallback, seed, shares, openers);
    }

    /// <summary>A show with one song the user picked: it plays first, the others follow like for an automatic show.</summary>
    public static MusicPlan Picked(Song track, IEnumerable<Song> others, Func<Song, bool> available) =>
        new([track, .. others.Where(t => t != track && !t.Pending && available(t) && t.Role is null or MusicRoles.Fallback)], MusicReason.Picked);

    /// <summary>
    /// How much of the show an occasion (wedding, party, birthday...) must cover to decide the music: a quarter,
    /// or half for a long show (more than <see cref="LongShowDays"/> days between its first and last photo), where
    /// a birthday party on one afternoon says little about the whole trip.
    /// </summary>
    public static double RequiredOccasionShare(IReadOnlyList<Slide> slides)
    {
        var days = slides.Where(s => s.Taken is not null).Select(s => s.Taken!.Value).ToList();
        return days.Count > 1 && (days.Max() - days.Min()).TotalDays > LongShowDays ? LongOccasionShare : OccasionShare;
    }

    /// <summary>The share of the slides (0 to 1) that carry any of a song's tags.</summary>
    public static double Share(IReadOnlyList<Slide> slides, Song track)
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

    /// <summary>Songs of one kind whose share of the photos is this close to the best one's match about as well.</summary>
    public const double ShareTolerance = 0.15;

    // The chosen group rotated by the seed, then the songs of a general kind to follow (so a long show goes on).
    private static MusicPlan Plan(List<Song> chosen, List<Song> pool, MusicReason reason, int seed,
                                  Dictionary<Song, double> shares, IReadOnlyList<string>? openers)
    {
        var top = shares[chosen[0]];
        // Songs about as good as the best rotate; weaker ones keep their place behind them.
        // A region's or scenery's songs (with or without "city") are one kind; other roles only match their own.
        var kind = Kind(chosen[0]);
        var equal = chosen.Where(t => Kind(t) == kind && shares[t] >= top - ShareTolerance - 1e-9).ToList();
        var rest = chosen.Except(equal).ToList();
        var shift = equal.Count > 1 ? Math.Abs(seed) % equal.Count : 0;
        var ordered = SongVariety.LeastHeardFirst(equal.Skip(shift).Concat(equal.Take(shift)), openers ?? []).Concat(rest).ToList();
        foreach (var t in pool.Where(t => t.Role == MusicRoles.Fallback && !ordered.Contains(t)))
            ordered.Add(t);
        return new MusicPlan(ordered, reason);
    }

    private static string Kind(Song song) => song.Role is null or MusicRoles.City ? "" : song.Role;
}
