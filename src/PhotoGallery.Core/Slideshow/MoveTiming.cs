using PhotoGallery.Core.Music;

namespace PhotoGallery.Core.Slideshow;

/// <summary>
/// Makes a move start and end on beats (Lasse 2026-12-16: a move is like a photo display: it may be longer or shorter,
/// starts on a beat and ends on a beat). The move starts when the photo changes, which is already on a beat; here its
/// length is chosen so it ends on the best beat within its own limits (<see cref="IStretchableMove.StretchRange"/>:
/// slow enough to stay natural, fast enough not to look rushed), preferably on a bar start.
/// </summary>
public static class MoveTiming
{
    /// <summary>A move ends on a bar start unless that would make it much slower or faster than designed.</summary>
    public const double WeakBeatCost = 3;

    /// <summary>
    /// Sets <see cref="IStretchableMove.Stretch"/> so the move that starts at <paramref name="start"/> (seconds into the
    /// song) ends on a beat. Without a usable grid it stays as designed. Returns the length it got.
    /// </summary>
    public static TimeSpan Fit(IStretchableMove move, BeatGrid? grid, double start)
    {
        move.Stretch = 1;
        if (grid is not { IsUsable: true })
            return move.Duration;
        var natural = move.NaturalDuration.TotalSeconds;
        if (natural <= 0)
            return move.Duration;
        var (min, max) = move.StretchRange;
        var end = grid.SnapEnd(start, natural, min * natural, max * natural, WeakBeatCost);
        move.Stretch = Math.Clamp((end - start) / natural, min, max);
        return move.Duration;
    }
}
