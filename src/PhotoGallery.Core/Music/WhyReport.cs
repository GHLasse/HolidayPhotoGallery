namespace PhotoGallery.Core.Music;

/// <summary>A song as the "why this song" check lists it: own songs carry the parts of their score, built-in songs only the fit.</summary>
public sealed record WhyEntry(string Title, bool Own, float Fit, ScoreParts? Parts, MoodProfile Mood, string? Id = null);

/// <summary>A mood with its share (0 to 1) in the photos or in a song.</summary>
public sealed record MoodShare(string Mood, float Share);

/// <summary>
/// What the "why this song" check shows for a show: the photos' mood shares, the chosen song with its mood shares and
/// score parts, and the next best songs (Settings › Slideshow).
/// </summary>
public sealed record WhyReport(IReadOnlyList<MoodShare> Photos, WhyEntry Chosen, IReadOnlyList<MoodShare> ChosenMoods, IReadOnlyList<WhyEntry> Next)
{
    /// <summary>How many moods are listed for the photos and for a song.</summary>
    public const int TopMoods = 4;

    /// <summary>The report for songs already in playing order (best first); null when there are none.</summary>
    public static WhyReport? Build(MoodProfile photos, IReadOnlyList<string> moodIds, IReadOnlyList<WhyEntry> ordered, int next = 3)
    {
        if (ordered.Count == 0)
            return null;
        return new WhyReport(Top(photos, moodIds), ordered[0], Top(ordered[0].Mood, moodIds), ordered.Skip(1).Take(next).ToList());
    }

    /// <summary>The biggest mood shares, largest first; shares under 5 % are left out.</summary>
    public static IReadOnlyList<MoodShare> Top(MoodProfile profile, IReadOnlyList<string> moodIds, int count = TopMoods)
        => profile.Shares.Select((share, i) => new MoodShare(i < moodIds.Count ? moodIds[i] : "?", share))
            .Where(m => m.Share >= 0.05f).OrderByDescending(m => m.Share).Take(count).ToList();
}
