using PhotoGallery.Core.Slideshow;

namespace PhotoGallery.Core.Video;

/// <summary>What is on screen at one moment of a video made from a show.</summary>
/// <param name="Index">The slide on show (the one coming in during a move).</param>
/// <param name="Step">Its step.</param>
/// <param name="Previous">The step going out during a move, or null.</param>
/// <param name="MoveT">How far the move is, 0 to 1; 1 when the slide stands still. Pass it to <see cref="ISlideTransition.At"/>.</param>
/// <param name="Local">The time since the slide came in.</param>
/// <param name="TitleT">How far the opening title card is (0 to 1), or null when no card is on show.</param>
/// <param name="Flight">While the flight from home runs: how far the globe has faded in over the first photo and how far the flight is (both 0 to 1); else null.</param>
public sealed record ShowMoment(int Index, ShowStep Step, ShowStep? Previous, double MoveT, TimeSpan Local, double? TitleT, (double Fade, double T)? Flight = null)
{
    public bool InMove => MoveT < 1 && Previous is not null;
}

/// <summary>
/// Maps the time of a video to the show: which slide, which move and how far. Everything is a pure function of the time,
/// so frames can be made in any order (and a failed one made again). The title card holds the first slide, whose move
/// starts with the card; the other slides follow each other as recorded.
/// </summary>
public sealed class ShowTimeline
{
    private readonly ShowScript _script;
    private readonly TimeSpan[] _starts;

    public ShowTimeline(ShowScript script)
    {
        if (script.Steps.Count == 0)
            throw new ArgumentException("A show needs at least one slide.", nameof(script));
        _script = script;
        _starts = new TimeSpan[script.Steps.Count];
        var at = script.TitleLength + script.DepartureLength; // the card, then the flight from home, then the first slide's own time
        for (var i = 0; i < _starts.Length; i++)
        {
            _starts[i] = i == 0 ? TimeSpan.Zero : at;
            at += script.Steps[i].Hold;
        }
        Length = at;
    }

    public ShowScript Script => _script;

    /// <summary>The length of the video.</summary>
    public TimeSpan Length { get; }

    /// <summary>The time a slide comes in at (the first one with the card, at zero).</summary>
    public TimeSpan StartOf(int index) => _starts[index];

    public ShowMoment At(TimeSpan time)
    {
        time = time < TimeSpan.Zero ? TimeSpan.Zero : time > Length ? Length : time;
        var index = 0;
        for (var i = _starts.Length - 1; i >= 0; i--)
            if (time >= _starts[i])
            {
                index = i;
                break;
            }
        // The first slide's step covers the title card as well, so the card's time is part of its hold.
        var step = _script.Steps[index];
        var local = time - _starts[index];
        var previous = index > 0 ? _script.Steps[index - 1] : null;
        var duration = step.Transition.Duration;
        var moveT = duration <= TimeSpan.Zero ? 1 : Math.Clamp(local / duration, 0, 1);
        double? titleT = _script.Title is not null && _script.TitleLength > TimeSpan.Zero && time < _script.TitleLength
            ? Math.Clamp(time / _script.TitleLength, 0, 1)
            : null;
        (double Fade, double T)? flight = null;
        if (_script.Departure is { } departure && time >= _script.TitleLength && time < _script.TitleLength + departure.Length)
            flight = departure.At(time - _script.TitleLength);
        return new ShowMoment(index, step, previous, moveT, local, titleT, flight);
    }
}
