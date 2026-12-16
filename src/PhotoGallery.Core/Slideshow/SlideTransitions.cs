namespace PhotoGallery.Core.Slideshow;

/// <summary>
/// How one picture layer looks at a moment of a transition: its opacity, its size (1 = fitted to the screen) and
/// how far it is moved, in parts of the screen's width and height (0.5 = half the screen to the right or down).
/// </summary>
public readonly record struct LayerFrame(double Opacity, double Scale = 1, double OffsetX = 0, double OffsetY = 0)
{
    public static LayerFrame Shown => new(1);

    public static LayerFrame Hidden => new(0);

    public static LayerFrame Lerp(LayerFrame a, LayerFrame b, double t) => new(
        a.Opacity + (b.Opacity - a.Opacity) * t, a.Scale + (b.Scale - a.Scale) * t,
        a.OffsetX + (b.OffsetX - a.OffsetX) * t, a.OffsetY + (b.OffsetY - a.OffsetY) * t);
}

/// <summary>Both layers at one moment: the slide going out, and the slide coming in (drawn on top).</summary>
public readonly record struct TransitionFrame(LayerFrame Outgoing, LayerFrame Incoming);

/// <summary>
/// A change from one slide to the next, described as frames over time rather than as screen animations. The app
/// turns the frames into GPU animations; a video made from a slideshow later draws the same frames one by one.
/// New transitions for the Discover page's story moments (DS-2: page turn, time skip, globe spin) are added here as
/// further implementations, so the player and the export don't change.
/// </summary>
public interface ISlideTransition
{
    /// <summary>A short, stable name, e.g. for the settings or the log.</summary>
    string Key { get; }

    /// <summary>How long it lasts; zero for a cut.</summary>
    TimeSpan Duration { get; }

    /// <summary>The layers at <paramref name="t"/>, from 0 (start) to 1 (end).</summary>
    TransitionFrame At(double t);
}

/// <summary>
/// A move that may run faster or slower than designed, so that it can start and end on beats of the music (Lasse
/// 2026-12-16: a move is like a photo display, it may be longer or shorter, but starts and ends on a beat). All its
/// frames are a function of <c>t</c> from 0 to 1, so stretching only changes how long it takes.
/// </summary>
public interface IStretchableMove : ISlideTransition
{
    /// <summary>How long it takes as designed.</summary>
    TimeSpan NaturalDuration { get; }

    /// <summary>The factor on <see cref="NaturalDuration"/> (1 as designed): <see cref="ISlideTransition.Duration"/> is the product.</summary>
    double Stretch { get; set; }

    /// <summary>The slowest and fastest it may run while still looking natural, as factors on <see cref="NaturalDuration"/>.</summary>
    (double Min, double Max) StretchRange { get; }
}

/// <summary>Easing curves for transitions, all from 0 at t = 0 to 1 at t = 1.</summary>
public static class Easing
{
    public static double Linear(double t) => Math.Clamp(t, 0, 1);

    /// <summary>Slow at both ends: for a dissolve, which should neither jump in nor stop short.</summary>
    public static double SineInOut(double t) => (1 - Math.Cos(Math.PI * Math.Clamp(t, 0, 1))) / 2;

    /// <summary>Fast start, gentle end: things coming in.</summary>
    public static double CubicOut(double t) => 1 - Math.Pow(1 - Math.Clamp(t, 0, 1), 3);

    /// <summary>Gentle start, fast end: things going out.</summary>
    public static double CubicIn(double t) => Math.Pow(Math.Clamp(t, 0, 1), 3);
}

/// <summary>No transition: the next slide replaces the one before at once (Windows' animation effects off).</summary>
public sealed class CutTransition : ISlideTransition
{
    public string Key => "cut";

    public TimeSpan Duration => TimeSpan.Zero;

    public TransitionFrame At(double t) => new(LayerFrame.Hidden, LayerFrame.Shown);
}

/// <summary>
/// A dissolve: the next slide fades in over the one before while that one fades out, both smoothly to the end.
/// The one going out fades a little behind the one coming in (1 - e², e = the incoming opacity), so where both
/// photos overlap the picture hardly dims half-way. It must fade all the way, not just vanish at the end: a portrait
/// after a landscape leaves the landscape's sides uncovered, and those would disappear at once (Lasse 2026-12-12).
/// </summary>
public sealed class FadeTransition(TimeSpan duration) : ISlideTransition
{
    public string Key => "fade";

    public TimeSpan Duration => duration;

    public TransitionFrame At(double t)
    {
        var e = Easing.SineInOut(t);
        return new(new LayerFrame(1 - e * e), new LayerFrame(e));
    }
}

/// <summary>The first slide fading in from black at the start of a show.</summary>
public sealed class FadeInTransition(TimeSpan duration) : ISlideTransition
{
    public string Key => "fade-in";

    public TimeSpan Duration => duration;

    public TransitionFrame At(double t) => new(LayerFrame.Hidden, new LayerFrame(Easing.CubicOut(t)));
}

/// <summary>The last slide fading out to black at the end of a show.</summary>
public sealed class FadeOutTransition(TimeSpan duration) : ISlideTransition
{
    public string Key => "fade-out";

    public TimeSpan Duration => duration;

    public TransitionFrame At(double t) => new(new LayerFrame(1 - Easing.SineInOut(t)), LayerFrame.Hidden);
}

/// <summary>The transitions a slideshow uses, and how they are cut into keyframes.</summary>
public static class SlideTransitions
{
    /// <summary>The dissolve between slides; long enough to read as calm, short enough not to blur two photos.</summary>
    public static readonly TimeSpan FadeTime = TimeSpan.FromMilliseconds(800);

    /// <summary>Fading in at the start and out at the end of a show (Fluent's slow "enter"/"exit" times).</summary>
    public static readonly TimeSpan OpenTime = TimeSpan.FromMilliseconds(400), CloseTime = TimeSpan.FromMilliseconds(300);

    public static readonly ISlideTransition Cut = new CutTransition();

    /// <summary>Between two slides: a fade, or a cut with Windows' animation effects off.</summary>
    public static ISlideTransition Between(bool animations) => animations ? new FadeTransition(FadeTime) : Cut;

    public static ISlideTransition Opening(bool animations) => animations ? new FadeInTransition(OpenTime) : Cut;

    public static ISlideTransition Closing(bool animations) => animations ? new FadeOutTransition(CloseTime) : Cut;

    /// <summary>
    /// The transition's frames at <paramref name="count"/> evenly spaced moments from start to end (both included),
    /// e.g. as keyframes for a GPU animation, whose straight lines between them then follow the curve closely.
    /// A cut gives its end frame only.
    /// </summary>
    public static IReadOnlyList<(double T, TransitionFrame Frame)> Sample(ISlideTransition transition, int count = 16)
    {
        if (transition.Duration <= TimeSpan.Zero)
            return [(1, transition.At(1))];
        count = Math.Max(2, count);
        var frames = new List<(double, TransitionFrame)>(count);
        for (var i = 0; i < count; i++)
        {
            var t = (double)i / (count - 1);
            frames.Add((t, transition.At(t)));
        }
        return frames;
    }
}
