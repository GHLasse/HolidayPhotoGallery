using PhotoGallery.Core.Slideshow;

namespace PhotoGallery.Core.Music;

/// <summary>The songs a show plays so that it ends with the music, and how long they run together.</summary>
/// <param name="Songs">The songs in playing order (a prefix of the chosen order, the last one picked for its length).</param>
/// <param name="SongSeconds">How long they play in all.</param>
/// <param name="TargetSeconds">How long the show would take at the aimed time per photo.</param>
public sealed record FitPlan(IReadOnlyList<Song> Songs, double SongSeconds, double TargetSeconds)
{
    /// <summary>Whether there is music to fit to.</summary>
    public bool HasMusic => Songs.Count > 0 && SongSeconds > 0;
}

/// <summary>
/// Makes a slideshow end with its music (agreed with Lasse 2026-12-15). The show's length follows the songs, not the other
/// way round: <see cref="Fit"/> picks as many songs as the photos need (the last one for its length), and the
/// <see cref="SlideshowSession"/> then spreads the time left over the photos still to come, each between
/// <see cref="MinPhoto"/> and <see cref="MaxPhoto"/> seconds when the numbers allow it. With too few photos for the
/// shortest song a photo may stay up to <see cref="StretchPhoto"/> seconds; after that the show simply ends and the
/// song fades out early. Videos in a show are cut to <see cref="MaxVideo"/> seconds.
/// </summary>
public static class MusicFit
{
    public const double MinPhoto = 2, AimPhoto = 3.5, MaxPhoto = 5, StretchPhoto = 8, MaxVideo = 30;

    /// <summary>How long the opening title card holds the show (its music is already playing).</summary>
    public const double TitleSeconds = 5;

    /// <summary>What a video is counted at while the show is planned (its real length is not known then).</summary>
    public const double VideoGuess = 10;

    /// <summary>How many songs one show may use at most (a show of many thousand photos still ends somewhere).</summary>
    public const int MaxSongs = 40;

    /// <summary>A closing song may be this much longer than the shortest one that would do.</summary>
    public const double Leeway = 60;

    /// <summary>A show that runs on past its last song by more than this gets another one; less is left to fade out in silence.</summary>
    public const double MinTail = 5;

    /// <summary>
    /// The song to follow <paramref name="played"/> when a show fitted to them runs longer than planned (videos, special
    /// moves, skipping back): one of <paramref name="all"/> not heard yet, else they start over with another than the last.
    /// </summary>
    public static Song? NextSong(IReadOnlyList<Song> played, IReadOnlyList<Song> all)
    {
        var songs = all.Where(s => s.DurationSec > 1).ToList();
        return songs.FirstOrDefault(s => !played.Contains(s))
            ?? songs.FirstOrDefault(s => played.Count == 0 || s != played[^1])
            ?? songs.FirstOrDefault();
    }

    /// <summary>How long the show takes at the aimed time per photo: the title card, the photos, a guess for each video.</summary>
    public static double TargetSeconds(IReadOnlyList<Slide> slides, bool titleCard, double extraSeconds = 0)
    {
        var videos = slides.Count(s => s.IsVideo);
        return extraSeconds + (titleCard ? TitleSeconds : 0) + (slides.Count - videos) * AimPhoto + videos * Math.Min(VideoGuess, MaxVideo);
    }

    /// <summary>
    /// Takes songs from the plan until they last as long as the show wants: the song the user picked (<paramref name="firstFixed"/>)
    /// first, then the plan's order. For the last song, the first of the same kind (role) that covers the
    /// aimed time without a long tail is taken. (Songs are added in the plan's order while they are not enough.) When the songs run out the plan starts over rather than leave the show silent.
    /// </summary>
    public static FitPlan Fit(IReadOnlyList<Slide> slides, MusicPlan plan, bool firstFixed, bool titleCard, double extraSeconds = 0)
    {
        var target = TargetSeconds(slides, titleCard, extraSeconds);
        var songs = plan.Tracks.Where(t => t.DurationSec > 1).ToList();
        if (songs.Count == 0 || slides.Count == 0)
            return new FitPlan([], 0, target);
        var chosen = new List<Song>();
        var total = 0.0;
        if (firstFixed)
        {
            chosen.Add(songs[0]);
            total = songs[0].DurationSec;
        }
        while (total < target && chosen.Count < MaxSongs)
        {
            var remaining = songs.Where(s => !chosen.Contains(s)).ToList();
            if (remaining.Count == 0)
                remaining = songs; // all used: start over
            var kind = remaining[0].Role;
            var pick = remaining[0];
            if (total + pick.DurationSec >= target)
            {
                // The closing song: the first in the plan's order (which is by chance among the matching ones) that leaves
                // no long tail, so not always the same shortest one.
                var enough = remaining.Where(s => s.Role == kind && total + s.DurationSec >= target).ToList();
                var longest = total + enough.Min(s => s.DurationSec) + Leeway;
                if (chosen.Count == 0) // a single song: the photos can stretch to fill it
                    longest = Math.Max(longest, target * StretchPhoto / AimPhoto);
                pick = enough.First(s => total + s.DurationSec <= longest);
            }
            chosen.Add(pick);
            total += pick.DurationSec;
        }
        return new FitPlan(chosen, total, target);
    }

    /// <summary>
    /// The time for the next photo: what is left of the show's time shared by the photos still to come (videos still to come
    /// count <see cref="VideoGuess"/> each), kept between <see cref="MinPhoto"/> and <see cref="StretchPhoto"/>.
    /// </summary>
    public static double PhotoSeconds(double leftSeconds, int photosLeft, int videosLeft)
    {
        if (photosLeft <= 0)
            return StretchPhoto;
        var each = (leftSeconds - videosLeft * VideoGuess) / photosLeft;
        return Math.Clamp(each, MinPhoto, StretchPhoto);
    }
}
