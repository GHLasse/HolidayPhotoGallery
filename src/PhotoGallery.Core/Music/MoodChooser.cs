namespace PhotoGallery.Core.Music;

/// <summary>Picks the own songs that suit the mood of a show's photos.</summary>
public static class MoodChooser
{
    /// <summary>Songs with at least this overlap count as "fitting" (they may stand in for the built-in songs in the mixed mode).</summary>
    public const float GoodFit = 0.5f;

    /// <summary>A song is sad when this much of its mood is sad; it plays only for photos that are sad or nostalgic themselves.</summary>
    public const float SadShare = 0.35f;

    /// <summary>
    /// Own songs ranked by how well they suit the photos: 55 % mood overlap, 15 % rating, 10 % year near the trip's,
    /// 10 % not played in an earlier show lately (<paramref name="lately"/>), 10 % length for the show. Songs without a
    /// mood are left out. The first <paramref name="count"/> are returned with their mood fit.
    /// </summary>
    public static IReadOnlyList<(MusicTrack Track, float Fit)> Rank(MoodProfile photos, IEnumerable<(MusicTrack Track, MoodProfile Mood)> songs,
        IReadOnlyList<string> moodIds, int? tripYear, double showSeconds, ISet<string>? lately, int seed, int count)
    {
        var sad = moodIds.ToList().IndexOf("sad");
        var nostalgic = moodIds.ToList().IndexOf("nostalgic");
        var photosSad = (sad >= 0 && sad < photos.Shares.Count ? photos.Shares[sad] : 0) +
                        (nostalgic >= 0 && nostalgic < photos.Shares.Count ? photos.Shares[nostalgic] : 0);
        var random = new Random(seed);
        var ranked = new List<(MusicTrack Track, float Fit, double Score)>();
        foreach (var (track, mood) in songs)
        {
            if (mood.Shares.Count == 0)
                continue;
            if (sad >= 0 && sad < mood.Shares.Count && mood.Shares[sad] >= SadShare && photosSad < 0.2)
                continue;
            var fit = MoodProfile.Fit(photos, mood);
            var rating = track.Rating / 5.0; // 0 when unrated
            var year = tripYear is { } y && track.Year is { } sy ? Math.Max(0, 1 - Math.Abs(y - sy) / 10.0) : 0.5;
            var fresh = lately is not null && lately.Contains(track.Path) ? 0 : 1;
            var length = showSeconds > 0 && track.Seconds > 0 ? Math.Max(0, 1 - Math.Abs(track.Seconds - showSeconds) / Math.Max(showSeconds, track.Seconds)) : 0.5;
            var score = 0.55 * fit + 0.15 * rating + 0.10 * year + 0.10 * fresh + 0.10 * length + random.NextDouble() * 0.02; // a little chance among equals
            ranked.Add((track, fit, score));
        }
        return ranked.OrderByDescending(r => r.Score).Take(count).Select(r => (r.Track, r.Fit)).ToList();
    }
}
