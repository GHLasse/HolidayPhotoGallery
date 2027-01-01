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
        => RankScored(photos, songs, moodIds, tripYear, showSeconds, lately, seed, count).Select(r => (r.Track, r.Fit)).ToList();

    /// <summary>The same ranking as <see cref="Rank"/>, with each song's mood profile and the parts of its score (for "why this song").</summary>
    public static IReadOnlyList<ScoredSong> RankScored(MoodProfile photos, IEnumerable<(MusicTrack Track, MoodProfile Mood)> songs,
        IReadOnlyList<string> moodIds, int? tripYear, double showSeconds, ISet<string>? lately, int seed, int count)
    {
        var sad = moodIds.ToList().IndexOf("sad");
        var nostalgic = moodIds.ToList().IndexOf("nostalgic");
        var photosSad = (sad >= 0 && sad < photos.Shares.Count ? photos.Shares[sad] : 0) +
                        (nostalgic >= 0 && nostalgic < photos.Shares.Count ? photos.Shares[nostalgic] : 0);
        var random = new Random(seed);
        var ranked = new List<(ScoredSong Song, double Score)>();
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
            ranked.Add((new ScoredSong(track, fit, new ScoreParts(fit, rating, year, fresh, length), mood), score));
        }
        return ranked.OrderByDescending(r => r.Score).Take(count).Select(r => r.Song).ToList();
    }

    /// <summary>
    /// Built-in songs ranked by mood overlap alone (they have no rating, year or play history here), with a little chance
    /// among equals. Sad songs only for sad or nostalgic photos, as for own songs. Songs of the list without a mood
    /// profile are left out.
    /// </summary>
    public static IReadOnlyList<(Song Song, float Fit)> RankBuiltIn(MoodProfile photos, IEnumerable<(Song Song, MoodProfile Mood)> songs,
        IReadOnlyList<string> moodIds, int seed, int count)
    {
        var sad = moodIds.ToList().IndexOf("sad");
        var nostalgic = moodIds.ToList().IndexOf("nostalgic");
        var photosSad = (sad >= 0 && sad < photos.Shares.Count ? photos.Shares[sad] : 0) +
                        (nostalgic >= 0 && nostalgic < photos.Shares.Count ? photos.Shares[nostalgic] : 0);
        var random = new Random(seed);
        return songs
            .Where(s => s.Mood.Shares.Count > 0 && !(sad >= 0 && sad < s.Mood.Shares.Count && s.Mood.Shares[sad] >= SadShare && photosSad < 0.2))
            .Select(s => (s.Song, Fit: MoodProfile.Fit(photos, s.Mood)))
            .OrderByDescending(s => s.Fit + random.NextDouble() * 0.01)
            .Take(count)
            .ToList();
    }

    /// <summary>
    /// Built-in and own songs in one list, best mood fit first (own songs first among equals, because they are the user's choice).
    /// Within each list the order is kept for songs of the same fit.
    /// </summary>
    public static IReadOnlyList<Song> Merge(IReadOnlyList<(Song Song, float Fit)> own, IReadOnlyList<(Song Song, float Fit)> builtIn, int count)
        => MergeRanked(own, builtIn, count).Select(s => s.Song).ToList();

    /// <summary><see cref="Merge"/> with each song's mood fit.</summary>
    public static IReadOnlyList<(Song Song, float Fit)> MergeRanked(IReadOnlyList<(Song Song, float Fit)> own, IReadOnlyList<(Song Song, float Fit)> builtIn, int count)
        => own.Concat(builtIn).OrderByDescending(s => s.Fit).Take(count).ToList();
}

/// <summary>The five parts of an own song's score, each 0 to 1 (weights 55 / 15 / 10 / 10 / 10 %).</summary>
public sealed record ScoreParts(double Mood, double Rating, double Year, double Fresh, double Length);

/// <summary>An own song with its mood fit, score parts and mood profile.</summary>
public sealed record ScoredSong(MusicTrack Track, float Fit, ScoreParts Parts, MoodProfile Mood);
