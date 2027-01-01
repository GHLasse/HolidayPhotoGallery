namespace PhotoGallery.Core.Music;

/// <summary>
/// Which of several matching songs opens a show: one of them by chance, and the ones that opened a show before wait
/// until the others had their turn.
/// </summary>
public static class SongVariety
{
    /// <summary>Songs this close to the best mood fit all count as matching.</summary>
    public const float Close = 0.1f;

    /// <summary>When fewer than <see cref="Several"/> songs are that close, songs down to this distance join them.</summary>
    public const float StillClose = 0.2f;

    public const int Several = 5;

    /// <summary>
    /// Songs ranked best fit first, with the matching ones at the front in a random order (those not in
    /// <paramref name="openers"/> first, then the longest unheard); the others keep their places behind them.
    /// </summary>
    public static IReadOnlyList<Song> Order(IReadOnlyList<(Song Song, float Fit)> ranked, Random random, IReadOnlyList<string> openers)
    {
        if (ranked.Count == 0)
            return [];
        var best = ranked[0].Fit;
        var count = ranked.TakeWhile(s => s.Fit >= best - Close).Count();
        while (count < Several && count < ranked.Count && ranked[count].Fit >= best - StillClose)
            count++;
        var front = ranked.Take(count).Select(s => s.Song).ToArray();
        random.Shuffle(front);
        return [.. LeastHeardFirst(front, openers), .. ranked.Skip(count).Select(s => s.Song)];
    }

    /// <summary>Songs that never opened a show first (in the given order), then by how long ago they did.</summary>
    public static IEnumerable<Song> LeastHeardFirst(IEnumerable<Song> songs, IReadOnlyList<string> openers)
    {
        var last = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < openers.Count; i++)
            last[openers[i]] = i;
        return songs.OrderBy(s => last.GetValueOrDefault(s.Id, -1));
    }
}
