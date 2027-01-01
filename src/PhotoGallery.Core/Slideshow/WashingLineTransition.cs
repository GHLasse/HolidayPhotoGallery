namespace PhotoGallery.Core.Slideshow;

/// <summary>One print on the washing line, in world units where a print's photo is 1 high and the line is at y = 0.</summary>
/// <param name="X">Where the print hangs (the centre of its top edge) along the line.</param>
/// <param name="Aspect">The photo's width over its height (the photo is that wide).</param>
/// <param name="Border">The white border around the photo, on every side.</param>
public readonly record struct WashingPrint(double X, double Aspect, double Border)
{
    /// <summary>Half the print's width with its border: where the pegs and the edges are measured from.</summary>
    public double HalfWidth => Aspect / 2 + Border;

    /// <summary>Where the photo's centre lies below the line.</summary>
    public double CentreY => Border + 0.5;

    /// <summary>The print's full height, border included.</summary>
    public double Height => 1 + 2 * Border;
}

/// <summary>Where the camera looks at a moment of the move: its zoom (screen heights per print height) and centre.</summary>
public readonly record struct WashingCamera(double Zoom, double X, double Y);

/// <summary>
/// The "washing line" move (DS-2, a time change): the photo pulls back into a white-bordered print hanging from a line
/// with two pegs, the camera glides along the line to the next print and moves into it until it fills the screen. The
/// photos between the two (left out of a sampled show, Discover) hang on the line as well, and a few more prints beyond
/// both ends. The prints sway a little. 3.0 s, or 3.8 s when photos are skipped.
/// The app draws it natively: the two photo layers are the main prints (<see cref="At"/> gives their frames, the sway
/// as <see cref="Angle"/>), the other prints, the line, the pegs and the dates are drawn around them from
/// <see cref="Layout"/>, <see cref="Camera"/> and <see cref="Props"/>. It starts and ends exactly on the full-screen photo.
/// Before <see cref="Fit"/> is called every photo is taken as 3:2 on a 16:9 screen.
/// </summary>
public sealed class WashingLineTransition : IStretchableMove
{
    public static readonly TimeSpan Time = TimeSpan.FromSeconds(3), SkipTime = TimeSpan.FromSeconds(3.8);

    /// <summary>The space between two prints, in print heights.</summary>
    public const double Gap = 0.26;

    /// <summary>The print border: this share of the photo's shorter side (the same as the light table's).</summary>
    public const double PrintBorder = 0.055;

    /// <summary>Prints shown beyond each end of the move.</summary>
    public const int Beyond = 3;

    /// <summary>How big the print is at the overview, as a share of the screen's height: smaller when many hang between.</summary>
    public const double OverviewZoom = 0.58, SkipOverviewZoom = 0.4;

    private WashingPrint[] _layout;
    private double _screenAspect = 16.0 / 9;

    /// <param name="prints">The prints on the line, in order: some before the first photo, the photo the move starts from, the skipped photos, the one it ends on, some after.</param>
    /// <param name="from">The index in <paramref name="prints"/> of the photo the move starts from.</param>
    /// <param name="to">The index of the photo it ends on (after <paramref name="from"/>).</param>
    public WashingLineTransition(IReadOnlyList<Slide> prints, int from, int to)
    {
        if (from < 0 || to <= from || to >= prints.Count)
            throw new ArgumentOutOfRangeException(nameof(to));
        Prints = prints;
        From = from;
        To = to;
        _layout = LayOut(prints.Select(_ => 1.5).ToList());
    }

    public IReadOnlyList<Slide> Prints { get; }

    /// <summary>Whether the prints are labelled with the local time (14:35) instead of the date: a move within one day, not a date switch.</summary>
    public bool ShowTimes { get; init; }

    /// <summary>The label under a print: the local time of day for <see cref="ShowTimes"/>, else the date.</summary>
    public string LabelOf(DateTime taken, System.Globalization.CultureInfo culture) =>
        ShowTimes ? taken.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture) : taken.ToString("ddd d MMM", culture);

    /// <summary>Whether the prints also carry their place, on a line of its own under the date: only when the move goes to another place.</summary>
    public bool ShowPlaces => Prints[To].Place is { Name.Length: > 0 } to && Prints[From].Place is { } from && CaptionPlanner.IsNewPlace(from, to);

    /// <summary>The place written under a print, or null.</summary>
    public string? PlaceOf(int print) => ShowPlaces ? Prints[print].Place?.Name : null;

    public int From { get; }

    public int To { get; }

    /// <summary>Whether photos hang between the two (the move is longer and zooms out further then).</summary>
    public bool SkipsAhead => To - From > 1;

    public string Key => "washing-line";

    public TimeSpan NaturalDuration => SkipsAhead ? SkipTime : Time;

    public double Stretch { get; set; } = 1;

    public (double Min, double Max) StretchRange => (0.8, 1.4);

    public TimeSpan Duration => NaturalDuration * Stretch;

    /// <summary>The prints' places on the line.</summary>
    public IReadOnlyList<WashingPrint> Layout => _layout;

    /// <summary>
    /// Tells the move the real shapes: <paramref name="aspects"/> are the prints' photos' width over height (as many as
    /// <see cref="Prints"/>), <paramref name="screenAspect"/> the screen's width over height.
    /// </summary>
    public void Fit(IReadOnlyList<double> aspects, double screenAspect)
    {
        if (aspects.Count != Prints.Count)
            throw new ArgumentException("One aspect ratio for every print is needed.", nameof(aspects));
        _screenAspect = screenAspect > 0.1 ? screenAspect : 16.0 / 9;
        _layout = LayOut(aspects);
    }

    private static WashingPrint[] LayOut(IReadOnlyList<double> aspects)
    {
        var prints = new WashingPrint[aspects.Count];
        for (var i = 0; i < prints.Length; i++)
        {
            var a = Math.Clamp(aspects[i] > 0 ? aspects[i] : 1.5, 0.2, 5);
            prints[i] = new WashingPrint(0, a, PrintBorder * Math.Min(1, a));
        }
        // Each print is placed next to the one before it (the first one lies at 0), a gap between the borders.
        for (var i = 1; i < prints.Length; i++)
        {
            var before = prints[i - 1];
            var x = before.X + before.HalfWidth + Gap + prints[i].HalfWidth;
            prints[i] = prints[i] with { X = x };
        }
        return prints;
    }

    private double FitHeight(int index) => Math.Min(1, _screenAspect / _layout[index].Aspect);

    /// <summary>The camera at <paramref name="t"/>: pulled back to the overview, gliding along the line, then moving in.</summary>
    public WashingCamera Camera(double t)
    {
        t = Math.Clamp(t, 0, 1);
        var a = _layout[From];
        var b = _layout[To];
        var z0 = FitHeight(From);
        var zE = FitHeight(To);
        var zO = SkipsAhead ? SkipOverviewZoom : OverviewZoom;
        var pull = Easing.SineInOut(Seg(t, 0, 0.32));
        var move = Easing.SineInOut(Seg(t, 0.7, 1));
        var zoom = t < 0.5 ? LerpLog(z0, zO, pull) : LerpLog(zO, zE, move);
        var u = CubicInOut(Seg(t, 0.17, 0.8));
        var lift = pull * (1 - move);
        // The camera dips with the line's sag while it glides, and looks at the line's overview height while pulled back.
        var sag = 0.1 * Math.Sin(Math.PI * u) * lift;
        var y = Lerp(Lerp(a.CentreY, b.CentreY, u), 0.42, lift) + sag;
        return new WashingCamera(zoom, Lerp(a.X, b.X, u), y);
    }

    /// <summary>How visible the props are (the other prints, the line, the pegs, the dates, the table): in at the start, out at the end.</summary>
    public static double Props(double t) =>
        Easing.SineInOut(Seg(t, 0, 0.2)) * (1 - Easing.SineInOut(Seg(t, 0.82, 1)));

    /// <summary>
    /// The sway of a print (index in <see cref="Prints"/>) in radians, clockwise positive, about its top centre. It is
    /// about ±2°; the print the move starts from still hangs still at the start and the one it ends on at the end.
    /// </summary>
    public double Angle(int index, double t)
    {
        t = Math.Clamp(t, 0, 1);
        var seconds = t * Duration.TotalSeconds;
        var angle = 0.028 * Math.Sin(seconds * 2.1 + index * 1.7) + 0.012 * Math.Sin(seconds * 3.3 + index * 0.9);
        var calm = 1.0;
        if (index == From)
            calm = Easing.SineInOut(Seg(t, 0, 0.35));
        if (index == To)
            calm *= 1 - Easing.SineInOut(Seg(t, 0.6, 1));
        return angle * calm;
    }

    /// <summary>
    /// The two photo layers as main prints: the one going out and the one coming in, scaled and moved by the camera (the
    /// offsets are parts of the screen's width and height, from where the photo rests) and swung about the top centre of
    /// its print (the sway itself is <see cref="Angle"/>; the movement its swing causes is included here, because the
    /// layer turns about its own centre). Both end exactly at rest: the outgoing one gone, the incoming one full screen.
    /// </summary>
    public TransitionFrame At(double t)
    {
        t = Math.Clamp(t, 0, 1);
        if (t <= 0)
            return new TransitionFrame(LayerFrame.Shown, LayerFrame.Hidden);
        if (t >= 1)
            return new TransitionFrame(LayerFrame.Hidden, LayerFrame.Shown);
        var camera = Camera(t);
        var outgoing = Main(From, t, camera);
        var incoming = Main(To, t, camera);
        // The outgoing photo stays until the camera has all but arrived (its print can reach into a portrait's side margins),
        // the incoming one appears with the props.
        var fadeOut = 1 - Easing.SineInOut(Seg(t, 0.82, 1));
        var fadeIn = Easing.SineInOut(Seg(t, 0, 0.2));
        return new TransitionFrame(outgoing with { Opacity = fadeOut }, incoming with { Opacity = fadeIn });
    }

    private LayerFrame Main(int index, double t, WashingCamera camera)
    {
        var print = _layout[index];
        var scale = camera.Zoom / FitHeight(index);
        // Where the photo's centre is from the camera's, then moved by the swing about the print's top centre.
        var angle = Angle(index, t);
        var dy = print.CentreY;
        var x = print.X - camera.X - Math.Sin(angle) * dy;
        var y = print.CentreY - camera.Y + (Math.Cos(angle) - 1) * dy;
        return new LayerFrame(1, scale, x * camera.Zoom / _screenAspect, y * camera.Zoom);
    }

    /// <summary>
    /// The line through the prints' pegs, as the points the app draws: a first point at the left end, then for each print
    /// its two peg positions (the line runs straight across a print), and a last point at the right end. Between two
    /// prints the line sags (<see cref="Sag"/> deep in the middle).
    /// </summary>
    public IReadOnlyList<(double X, double Y)> LinePoints()
    {
        var points = new List<(double, double)> { (_layout[0].X - _layout[0].HalfWidth - Gap, -0.03) };
        foreach (var print in _layout)
        {
            points.Add((print.X - print.HalfWidth * PegPosition, 0));
            points.Add((print.X + print.HalfWidth * PegPosition, 0));
        }
        var last = _layout[^1];
        points.Add((last.X + last.HalfWidth + Gap, -0.03));
        return points;
    }

    /// <summary>Where the pegs sit on a print, as a share of its half width from the centre.</summary>
    public const double PegPosition = 0.62;

    /// <summary>How far the line hangs down in the middle between two prints, in print heights.</summary>
    public const double Sag = 0.045;

    /// <summary>How far through the span from <paramref name="a"/> to <paramref name="b"/> the move is at <paramref name="t"/>, from 0 to 1.</summary>
    public static double Seg(double t, double a, double b) => Math.Clamp((t - a) / (b - a), 0, 1);

    private static double Lerp(double a, double b, double u) => a + (b - a) * u;

    private static double LerpLog(double a, double b, double u) => Math.Exp(Lerp(Math.Log(a), Math.Log(b), u));

    private static double CubicInOut(double x) => x < 0.5 ? 4 * x * x * x : 1 - Math.Pow(-2 * x + 2, 3) / 2;
}
