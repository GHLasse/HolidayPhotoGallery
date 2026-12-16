using PhotoGallery.Core.Music;
using PhotoGallery.Core.Slideshow;

namespace PhotoGallery.Core.Video;

/// <summary>One slide of a show as it was played: the move that brought it in, and how long it stays.</summary>
/// <param name="Slide">The photo (or video).</param>
/// <param name="Transition">The move from the slide before (a fade or cut for the first slide).</param>
/// <param name="Hold">How long the slide stays on show, counted from the start of its move. Never shorter than the move.</param>
public sealed record ShowStep(Slide Slide, ISlideTransition Transition, TimeSpan Hold);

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
public sealed record ShowScript(IReadOnlyList<ShowStep> Steps, TitleCard? Title, TimeSpan TitleLength, IReadOnlyList<ShowSong> Songs)
{
    /// <summary>How long the whole show takes, title card and last slide included.</summary>
    public TimeSpan Length => TitleLength + Steps.Aggregate(TimeSpan.Zero, (sum, s) => sum + s.Hold);

    public bool HasMusic => Songs.Count > 0;
}

/// <summary>Writes down a show while the player runs it.</summary>
public sealed class ShowRecorder
{
    private readonly List<ShowStep> _steps = [];
    private readonly List<ShowSong> _songs = [];
    private TitleCard? _title;
    private TimeSpan _titleLength;

    public int StepCount => _steps.Count;

    /// <summary>A slide is shown with a move; it stays <paramref name="hold"/> (the move's own time if that is longer).</summary>
    public void Step(Slide slide, ISlideTransition transition, TimeSpan hold)
        => _steps.Add(new ShowStep(slide, transition, hold < transition.Duration ? transition.Duration : hold));

    public void Title(TitleCard card, TimeSpan length)
    {
        _title = card;
        _titleLength = length;
    }

    /// <summary>A song follows the ones before it.</summary>
    public void Song(Song song, string path, TimeSpan length)
    {
        var start = _songs.Aggregate(TimeSpan.Zero, (sum, s) => sum + s.Length);
        _songs.Add(new ShowSong(song, path, start, length));
    }

    public ShowScript Finish() => new(_steps.ToList(), _title, _titleLength, _songs.ToList());
}
