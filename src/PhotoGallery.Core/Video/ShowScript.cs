using PhotoGallery.Core.Music;
using PhotoGallery.Core.Slideshow;

namespace PhotoGallery.Core.Video;

/// <summary>One slide of a show as it was played: the move that brought it in, and how long it stays.</summary>
/// <param name="Slide">The photo (or video).</param>
/// <param name="Transition">The move from the slide before (a fade or cut for the first slide).</param>
/// <param name="Hold">How long the slide stays on show, counted from the start of its move. Never shorter than the move.</param>
/// <param name="Names">The names shown on the slide's faces while it was played, or null (none). A video draws them with the same functions (<see cref="NameLabelLayout.At"/>).</param>
public sealed record ShowStep(Slide Slide, ISlideTransition Transition, TimeSpan Hold, StepNames? Names = null, StepCaption? Caption = null);

/// <summary>The caption shown on a step's photo: from <paramref name="RestAt"/> seconds into the step, for a photo that then stays <paramref name="HoldAtRest"/> (<see cref="CaptionTiming"/>).</summary>
public sealed record StepCaption(StoryCaption Text, double RestAt, double HoldAtRest);

/// <summary>
/// The rings and names the live show drew on one slide. A frame at <c>t</c> seconds from the slide's start draws
/// <c>NameLabelLayout.At(label, t - RestAt, HoldAtRest)</c> for each label (nothing before <see cref="RestAt"/>).
/// </summary>
/// <param name="Labels">Where each name goes and when it starts, counted from the photo being at rest.</param>
/// <param name="RestAt">Seconds from the start of the slide's move until the photo is at rest.</param>
/// <param name="HoldAtRest">How long the photo stays once it is at rest.</param>
/// <param name="PhotoAspect">The photo's width over height (the labels' positions are laid out for it and the screen at the time).</param>
/// <param name="Instead">The caption these names replaced, for a video saved without names.</param>
public sealed record StepNames(IReadOnlyList<NameLabel> Labels, double RestAt, double HoldAtRest, double PhotoAspect, StepCaption? Instead = null)
{
    /// <summary>The same names laid out for a screen of <paramref name="screenAspect"/> (null when none fits there).</summary>
    public StepNames? ForScreen(Slide slide, double screenAspect)
    {
        if (Labels.Count == 0)
            return null;
        var faces = new List<SlideFace>();
        foreach (var label in Labels.OrderBy(l => l.Start))
            if ((slide.Faces ?? []).FirstOrDefault(f => f.Name == label.Name) is { } face)
                faces.Add(face);
        var first = Labels.Min(l => l.Start);
        var ordered = Labels.Select(l => l.Start).Order().ToList();
        double? gap = ordered.Count > 1 ? ordered[1] - ordered[0] : null;
        var labels = NameLabelLayout.Layout(faces, PhotoAspect, screenAspect, HoldAtRest, gap, first, upright: screenAspect < 1);
        return labels.Count == 0 ? null : this with { Labels = labels };
    }
}

/// <summary>
/// The flight from home at the start of a trip show: the globe fades in over the first photo for <see cref="PhotoGallery.Core.Slideshow.Departure.FadeInSeconds"/>,
/// then the plane flies <paramref name="Move"/> and the photo grows out of its pin. <paramref name="Length"/> is both together.
/// </summary>
public sealed record ShowDeparture(TravelTransition Move, TimeSpan Length)
{
    /// <summary>Where a moment of the flight is: how far the globe has faded in (0 to 1) and how far the flight is (0 to 1, zero while fading in).</summary>
    public (double Fade, double T) At(TimeSpan since)
    {
        var fade = TimeSpan.FromSeconds(PhotoGallery.Core.Slideshow.Departure.FadeInSeconds);
        if (since < fade)
            return (Math.Clamp(since / fade, 0, 1), 0);
        var flight = Length - fade;
        return (1, flight <= TimeSpan.Zero ? 1 : Math.Clamp((since - fade) / flight, 0, 1));
    }
}

/// <summary>A song of a show: it plays from <paramref name="Start"/> (counted from the start of the video) for its whole length.</summary>
public sealed record ShowSong(Song Song, string Path, TimeSpan Start, TimeSpan Length);

/// <summary>
/// A show as it was played, written down so a video can be made from it later without playing it again. The live player
/// picks the moves at random, spreads the time over the music, decides with an async scene check: none of that can be
/// repeated, so the player records what it did (<see cref="ShowRecorder"/>) and the video follows this script exactly.
/// </summary>
/// <param name="Steps">The slides in order.</param>
/// <param name="Title">The opening title card, or null.</param>
/// <param name="TitleLength">How long the card holds the first slide (zero without a card).</param>
/// <param name="Songs">The songs, one after another from the start.</param>
/// <param name="Departure">The flight from home that opened the show (after the title card, before the first slide's time), or null.</param>
/// <param name="FaceNames">Whether the face to face moves draw the names the live show gave them (off with the "Show names" box).</param>
public sealed record ShowScript(IReadOnlyList<ShowStep> Steps, TitleCard? Title, TimeSpan TitleLength, IReadOnlyList<ShowSong> Songs, ShowDeparture? Departure = null, bool FaceNames = true)
{
    /// <summary>How long the whole show takes, title card, flight from home and last slide included.</summary>
    public TimeSpan Length => TitleLength + DepartureLength + Steps.Aggregate(TimeSpan.Zero, (sum, s) => sum + s.Hold);

    /// <summary>How long the flight from home takes (zero without one).</summary>
    public TimeSpan DepartureLength => Departure?.Length ?? TimeSpan.Zero;

    public bool HasMusic => Songs.Count > 0;

    /// <summary>The same show without the names on faces (the "Show names" check box of the save dialog off).</summary>
    /// <summary>
    /// The names laid out again for a video of another shape than the live screen (the upright mobile version): the same people
    /// at the same times, but placed for <paramref name="screenAspect"/> (width over height); upright, names go above and below the face.
    /// A person who finds no free place on the new screen is left out.
    /// </summary>
    public ShowScript NamesForScreen(double screenAspect) => this with { Steps = Steps.Select(s => s.Names is not { } n ? s
        : n.ForScreen(s.Slide, screenAspect) is { } names ? s with { Names = names } : s with { Names = null, Caption = n.Instead ?? s.Caption }).ToList() };

    public ShowScript WithoutNames() => this with { Steps = Steps.Select(s => s with { Names = null, Caption = s.Names?.Instead ?? s.Caption }).ToList(), FaceNames = false };
}

/// <summary>Writes down a show while the player runs it.</summary>
public sealed class ShowRecorder
{
    private readonly List<ShowStep> _steps = [];
    private readonly List<ShowSong> _songs = [];
    private TitleCard? _title;
    private TimeSpan _titleLength;
    private ShowDeparture? _departure;

    public int StepCount => _steps.Count;

    /// <summary>A slide is shown with a move; it stays <paramref name="hold"/> (the move's own time if that is longer).</summary>
    public void Step(Slide slide, ISlideTransition transition, TimeSpan hold)
        => _steps.Add(new ShowStep(slide, transition, hold < transition.Duration ? transition.Duration : hold));

    /// <summary>
    /// The slide recorded last has been left (or the show is over): it really stayed <paramref name="stay"/>. The live
    /// show changes photos on beats, so the planned time is not what happened; the video follows what happened.
    /// </summary>
    public void CloseStep(TimeSpan stay)
    {
        if (_steps.Count == 0)
            return;
        var last = _steps[^1];
        _steps[^1] = last with { Hold = stay < last.Transition.Duration ? last.Transition.Duration : stay };
    }

    /// <summary>The names shown on the slide recorded last.</summary>
    public void Names(StepNames names)
    {
        if (_steps.Count > 0)
            _steps[^1] = _steps[^1] with { Names = names };
    }

    /// <summary>The caption shown on the slide recorded last.</summary>
    public void Caption(StepCaption caption)
    {
        if (_steps.Count > 0)
            _steps[^1] = _steps[^1] with { Caption = caption };
    }

    /// <summary>The show opened with the flight from home (it ran, so the video shows all of it).</summary>
    public void Departure(TravelTransition move)
        => _departure = new ShowDeparture(move, TimeSpan.FromSeconds(PhotoGallery.Core.Slideshow.Departure.Seconds(move)));

    public void Title(TitleCard card, TimeSpan length)
    {
        _title = card;
        _titleLength = length;
    }

    /// <summary>
    /// The songs of a show laid one after another until they cover <paramref name="length"/>. A show that ends with its music
    /// (<paramref name="once"/>) plays them once. If the show turned out longer than they last (by more than
    /// <see cref="MusicFit.MinTail"/>), it goes on with the <paramref name="reserve"/> songs rather than fall silent.
    /// Otherwise the list starts again when it runs out.
    /// </summary>
    public static IReadOnlyList<ShowSong> LaySongs(IReadOnlyList<(Song Song, string Path)> songs, TimeSpan length, bool once, int maxSongs = 40,
                                                   IReadOnlyList<(Song Song, string Path)>? reserve = null)
    {
        var result = new List<ShowSong>();
        var total = TimeSpan.Zero;
        var all = songs.Concat(reserve ?? []).ToList();
        for (var i = 0; songs.Count > 0 && total < length && i < maxSongs; i++)
        {
            Song song;
            string path;
            if (!once || i < songs.Count)
                (song, path) = songs[i % songs.Count];
            else if ((length - total).TotalSeconds > MusicFit.MinTail
                     && MusicFit.NextSong(result.Select(r => r.Song).ToList(), all.Select(a => a.Song).ToList()) is { } next)
                (song, path) = all.First(a => a.Song == next);
            else
                break;
            var songLength = TimeSpan.FromSeconds(song.DurationSec);
            result.Add(new ShowSong(song, path, total, songLength));
            total += songLength;
        }
        return result;
    }

    /// <summary>A song follows the ones before it.</summary>
    public void Song(Song song, string path, TimeSpan length)
    {
        var start = _songs.Aggregate(TimeSpan.Zero, (sum, s) => sum + s.Length);
        _songs.Add(new ShowSong(song, path, start, length));
    }

    public ShowScript Finish() => new(_steps.ToList(), _title, _titleLength, _songs.ToList(), _departure);
}
