namespace PhotoGallery.Core.Slideshow;

/// <summary>
/// The "light table" move between two photos (DS-2, ambient mode): the photo lifts into a white-bordered print tilted
/// on a warm table, the camera glides to the next print, which lifts and settles full screen. 2.0 s: lift 650 ms,
/// glide 600 ms, settle 750 ms. The app draws it in a web page (<c>Assets/ambient/ambient.html</c>); the frames
/// here are the plain version of the same move (the print shrinks, slides out, the next one slides in and grows back),
/// used where the page can't be shown and for a video made from a show later. Both end exactly full screen, at rest.
/// </summary>
public sealed class LightTableTransition : ISlideTransition
{
    public static readonly TimeSpan Time = TimeSpan.FromMilliseconds(2000);

    public const double PrintScale = 0.56;

    public string Key => "light-table";

    public TimeSpan Duration => Time;

    public TransitionFrame At(double t)
    {
        t = Math.Clamp(t, 0, 1);
        // Phases as fractions of the move: lift 0-.32, glide .32-.62, settle .62-1.
        var lift = Easing.SineInOut(t / 0.32);
        var glide = Easing.SineInOut((t - 0.32) / 0.30);
        var settle = Easing.CubicOut((t - 0.62) / 0.38);
        // The outgoing print shrinks, then slides off to the left, and is gone when the glide ends.
        var outScale = 1 + (PrintScale - 1) * lift;
        var outgoing = new LayerFrame(t < 0.62 ? 1 : 0, outScale, -1.18 * glide);
        // The incoming print waits to the right at print size, slides in, then grows to full screen.
        var inScale = PrintScale + (1 - PrintScale) * settle;
        var incoming = t < 0.32
            ? LayerFrame.Hidden
            : new LayerFrame(1, inScale, 1.18 * (1 - glide) * (1 - settle));
        return new TransitionFrame(outgoing, incoming);
    }
}

/// <summary>
/// The bolder story move (DS-2): a camera flight over an open album on the table, 4.8 s. It pulls up and banks, the
/// page turns while the camera hovers, then dives into the print on the new page until that print fills the screen.
/// Drawn by the same web page as the light table; the frames here are a plain dissolve for where it can't be shown.
/// </summary>
public sealed class PageTurnTransition : ISlideTransition
{
    public static readonly TimeSpan Time = TimeSpan.FromMilliseconds(4800);

    private static readonly FadeTransition s_plain = new(TimeSpan.FromMilliseconds(800));

    public string Key => "page-turn";

    public TimeSpan Duration => Time;

    public TransitionFrame At(double t) => s_plain.At(t);
}

/// <summary>
/// Chooses the move between two slides when a show uses the ambient style (DS-2): the calm light table by default, and
/// now and then a page-turn flight for a new day. A flight never comes twice in three moves, so it stays a surprise.
/// Videos and backward steps dissolve; with Windows' animation effects off every change is a 0.3 s dissolve.
/// </summary>
public sealed class AmbientPlanner
{
    /// <summary>Calm moves between two flights: at least this many.</summary>
    public const int CalmMovesBetweenStories = 2;

    /// <summary>The dissolve with animations off, and for moves the ambient style doesn't draw.</summary>
    public static readonly TimeSpan PlainFade = TimeSpan.FromMilliseconds(300);

    /// <summary>How long a photo should rest still, at least, after a long move has settled.</summary>
    public static readonly TimeSpan MinRest = TimeSpan.FromMilliseconds(2500);

    private int _calmMoves = CalmMovesBetweenStories;

    public ISlideTransition Choose(Slide from, Slide to, bool forward, bool animations)
    {
        if (!animations)
            return new FadeTransition(PlainFade);
        if (from.IsVideo || to.IsVideo || !forward)
            return new FadeTransition(SlideTransitions.FadeTime);
        if (_calmMoves >= CalmMovesBetweenStories && IsNewDay(from, to))
        {
            _calmMoves = 0;
            return new PageTurnTransition();
        }
        _calmMoves++;
        return new LightTableTransition();
    }

    /// <summary>Whether the photos were taken on different days (unknown dates never count as a new day).</summary>
    public static bool IsNewDay(Slide from, Slide to) =>
        from.Taken is { } a && to.Taken is { } b && a.Date != b.Date;

    /// <summary>
    /// How much longer a slide should stay so it still rests after the move: a 4.8 s flight would otherwise leave a
    /// 5-second photo almost no time to be looked at.
    /// </summary>
    public static TimeSpan ExtraHold(ISlideTransition transition, TimeSpan photoTime)
    {
        var rest = photoTime - transition.Duration;
        return rest >= MinRest || transition is not (LightTableTransition or PageTurnTransition) ? TimeSpan.Zero : MinRest - rest;
    }
}
