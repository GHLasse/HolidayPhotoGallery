namespace PhotoGallery.Core.Music;

/// <summary>Which songs slideshows play: only the built-in ones, built-in for special photos and the user's own otherwise, or only the user's own.</summary>
public enum OwnMusicMode
{
    BuiltInOnly = 0, Mixed = 1, OwnOnly = 2,
}

/// <summary>
/// The user's own songs (the music index) as slideshow music. Their mood isn't known yet (that comes with the mood
/// analysis), so they are not matched to the photos: a show gets a shuffled selection of them, the same for the same
/// seed. <see cref="OwnMusicMode.Mixed"/> leaves the occasions, parties and regions to the built-in songs, which are
/// made for them, and plays the user's own music for everything else.
/// </summary>
public static class OwnMusic
{
    /// <summary>How many songs a show's plan holds at most (the show takes as many as its length needs).</summary>
    public const int Candidates = 60;

    /// <summary>Reasons for which the built-in songs have something that really fits; the user's own music doesn't replace them in the mixed mode.</summary>
    public static bool BuiltInFits(MusicReason reason) =>
        reason is MusicReason.Occasion or MusicReason.RegionalParty or MusicReason.Party or MusicReason.Region or MusicReason.Picked;

    /// <summary>A song of the music index as a slideshow song: its file is its identity, it has no role, tags or countries.</summary>
    public static Song ToSong(MusicTrack track) =>
        new("folder:" + track.Path, MusicSources.Folder, track.Path, track.Genre, track.Title, track.Artist, "", track.Seconds,
            [], [], [], null);

    /// <summary>
    /// A shuffled plan from the usable songs: only files that are there (<paramref name="exists"/>, so an unplugged drive
    /// doesn't stall the show), at most <see cref="Candidates"/>. Empty without songs.
    /// </summary>
    public static MusicPlan Plan(IReadOnlyList<MusicTrack> usable, int seed, Func<string, bool> exists, IReadOnlyList<string>? openers = null)
    {
        if (usable.Count == 0)
            return MusicPlan.None;
        var order = usable.Select((t, i) => (t, i)).ToList();
        var random = new Random(seed);
        for (var i = order.Count - 1; i > 0; i--)
        {
            var j = random.Next(i + 1);
            (order[i], order[j]) = (order[j], order[i]);
        }
        var songs = new List<Song>();
        foreach (var (track, _) in order)
        {
            if (songs.Count >= Candidates)
                break;
            if (track.Seconds > 1 && exists(track.Path))
                songs.Add(ToSong(track));
        }
        return songs.Count == 0 ? MusicPlan.None : new MusicPlan([.. SongVariety.LeastHeardFirst(songs, openers ?? [])], MusicReason.OwnMusic);
    }
}
