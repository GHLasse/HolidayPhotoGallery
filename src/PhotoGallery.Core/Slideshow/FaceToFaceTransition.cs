using PhotoGallery.Core.Faces;

namespace PhotoGallery.Core.Slideshow;

/// <summary>Another person shown around the two faces: where their face is (a photo and the box on its upright pixels) and, in graph mode, their group.</summary>
public sealed record FacePerson(string Name, string Path, FaceBox Box, int Group = 0);

/// <summary>
/// The "face to face" move (DS-2, person change): the main person of one photo is followed by someone linked to them in
/// the next. A ring draws on the face, the photo around it is cut away so the face floats on the app's dark background,
/// other linked faces pop in around it, a line shoots from the face to the next person's face and that face opens up
/// into their photo. 4.2 s, 4.6 s in graph mode.
/// <para>
/// Everything is described in units of the screen's height (width = the screen's aspect) on the first photo as it rests
/// full screen, "the world". The app draws it natively: the first photo layer is clipped to a circle that shrinks to the
/// ring, the second layer sits where its face lands next to the first and is clipped to a circle that grows into the
/// whole photo, the camera (<see cref="Camera"/>) moves the world, and the rings, the line and the other faces are
/// drawn around them. It starts and ends exactly on the full-screen photo. Nodes: 0 is the first face, 1 the second,
/// 2 and up are <see cref="Others"/>.
/// </para>
/// </summary>
public sealed class FaceToFaceTransition : IStretchableMove
{
    public static readonly TimeSpan Time = TimeSpan.FromSeconds(4.2), GraphTime = TimeSpan.FromSeconds(4.6);

    /// <summary>How big the ring is on the screen's height while the faces float.</summary>
    public const double RingScreenHeight = 0.105;

    /// <summary>The ring is this much wider than the face.</summary>
    public const double RingOverFace = 1.45;

    private static readonly (double X, double Y)[] s_spots =
        [(-.12, -.31), (.1, -.34), (.02, .3), (-.2, .29), (.24, .27), (.36, -.22), (-.38, -.2), (.44, .12), (-.04, -.05)];

    private double _screenAspect = 16.0 / 9, _aspectA = 1.5, _aspectB = 1.5;
    private Geometry _g;

    public FaceToFaceTransition(Slide from, SlideFace faceA, Slide to, SlideFace faceB, IReadOnlyList<FacePerson> others,
                                IReadOnlyList<(int A, int B)> links, bool graphMode = false)
    {
        From = from;
        To = to;
        FaceA = faceA;
        FaceB = faceB;
        Others = others.Take(s_spots.Length).ToList();
        Links = links.Where(l => l.A != l.B && l.A >= 0 && l.B >= 0 && l.A < 2 + Others.Count && l.B < 2 + Others.Count).ToList();
        GraphMode = graphMode;
        _g = Compute();
    }

    public Slide From { get; }

    public Slide To { get; }

    public SlideFace FaceA { get; }

    public SlideFace FaceB { get; }

    public IReadOnlyList<FacePerson> Others { get; }

    /// <summary>
    /// The name shown under the first face's ring, or null (the person was named before in this show, or names are off). The
    /// show fills it in as the move starts (a person is named once per show); the video draws what the live show drew.
    /// </summary>
    public string? NameA { get; set; }

    /// <summary>The name shown under the second face's ring, or null.</summary>
    public string? NameB { get; set; }

    /// <summary>The name's text size in the move's world (screen heights): about 3 % of the screen once the camera has zoomed to the faces.</summary>
    public double NameFontSize => 0.03 / Math.Clamp(Camera(0.45).Zoom, 0.3, 4);

    /// <summary>Where a name's top edge middle lies in the world: just under the ring of the first / second face.</summary>
    public (double X, double Y) NameAnchor(bool second)
    {
        var p = second ? _g.FaceBPos : _g.FaceAPos;
        return (p.X, p.Y + _g.Ring + 0.012 / Math.Clamp(Camera(0.45).Zoom, 0.3, 4));
    }

    /// <summary>How visible the first face's name is: it comes in with the ring and goes with the first photo.</summary>
    public static double NameAAlpha(double t) => Out(Seg(t, 0.14, 0.26)) * PhotoAAlpha(t);

    /// <summary>How visible the second face's name is: it comes in as its ring lights up and goes as the photo opens.</summary>
    public static double NameBAlpha(double t) => Out(Seg(t, 0.5, 0.62)) * RingBAlpha(t);

    /// <summary>The thin links between nodes (0 = the first face, 1 = the second, 2 and up the others).</summary>
    public IReadOnlyList<(int A, int B)> Links { get; }

    /// <summary>Endless run: more faces, in their group's colours, curved links.</summary>
    public bool GraphMode { get; }

    public string Key => "face-to-face";

    public TimeSpan NaturalDuration => GraphMode ? GraphTime : Time;

    public double Stretch { get; set; } = 1;

    public (double Min, double Max) StretchRange => (0.8, 1.4);

    public TimeSpan Duration => NaturalDuration * Stretch;

    /// <summary>Tells the move the shapes of the two photos and of the screen (width over height).</summary>
    public void Fit(double aspectA, double aspectB, double screenAspect)
    {
        _aspectA = aspectA > 0.1 ? aspectA : 1.5;
        _aspectB = aspectB > 0.1 ? aspectB : 1.5;
        _screenAspect = screenAspect > 0.1 ? screenAspect : 16.0 / 9;
        _g = Compute();
    }

    private sealed record Geometry(
        double ScreenAspect, double Ring, double Zoom, (double X, double Y) FaceAPos, (double X, double Y) FaceBPos,
        (double X, double Y) Middle, double Side, double Corner, double CornerB, double ScaleB, (double X, double Y) LocalCentreB,
        (double X, double Y) CentreB, double ZoomEnd, double FaceRadius, double RestHeightA, double RestHeightB);

    private Geometry Compute()
    {
        var sa = _screenAspect;
        var hA = Math.Min(1, sa / _aspectA);
        var wA = hA * _aspectA;
        var xA = (sa - wA) / 2;
        var yA = (1 - hA) / 2;
        var fa = FaceA.Box;
        var faPos = (X: xA + fa.CenterX * wA, Y: yA + fa.CenterY * hA);
        var faceR = 0.5 * Math.Max(fa.Width * wA, fa.Height * hA);
        var ring = faceR * RingOverFace;
        // Small faces are zoomed in on, big ones (a portrait whose face fills the frame) zoomed out from, so the ring is always
        // about the same size on the screen; the photo is cropped to the ring's circle either way.
        var zF = Math.Clamp(RingScreenHeight / ring, 0.08, 3.4);
        var side = faPos.X < sa / 2 ? 1.0 : -1.0;
        var fbPos = (X: faPos.X + side * 0.56 * sa / zF, Y: faPos.Y + 0.04 / zF);
        var mid = ((faPos.X + fbPos.X) / 2, (faPos.Y + fbPos.Y) / 2);
        // The second photo is placed so its face lands on fbPos at the first face's size.
        var fb = FaceB.Box;
        var hB = Math.Min(1, sa / _aspectB);
        var wB = hB * _aspectB;
        var fbRadius = 0.5 * Math.Max(fb.Width * _aspectB, fb.Height); // in photo heights
        var hBw = faceR / Math.Max(fbRadius, 1e-6);
        var wBw = hBw * _aspectB;
        var bx = fbPos.X - fb.CenterX * wBw;
        var by = fbPos.Y - fb.CenterY * hBw;
        var centreB = (X: bx + wBw / 2, Y: by + hBw / 2);
        var scaleB = hBw / hB;
        // Where the middle of the second layer (the middle of the screen, as it rests) is in the world.
        var local = (X: bx + (sa / 2 - (sa - wB) / 2) * scaleB, Y: by + (0.5 - (1 - hB) / 2) * scaleB);
        double Far(double x0, double y0, double w, double h, (double X, double Y) p) =>
            new[] { (x0, y0), (x0 + w, y0), (x0, y0 + h), (x0 + w, y0 + h) }.Max(c => Math.Sqrt((c.Item1 - p.X) * (c.Item1 - p.X) + (c.Item2 - p.Y) * (c.Item2 - p.Y)));
        return new Geometry(sa, ring, zF, faPos, fbPos, mid, side, Far(xA, yA, wA, hA, faPos) * 1.01, Far(bx, by, wBw, hBw, fbPos) * 1.01,
                            scaleB, local, centreB, hB / hBw, faceR, hA, hB);
    }

    // ---- Timeline (all of t from 0 to 1) ----

    private static double Seg(double t, double a, double b) => Math.Clamp((t - a) / (b - a), 0, 1);

    private static double Sine(double x) => Easing.SineInOut(x);

    private static double InOut(double x) => x < 0.5 ? 4 * x * x * x : 1 - Math.Pow(-2 * x + 2, 3) / 2;

    private static double Out(double x) => Easing.CubicOut(x);

    private static double Lerp(double a, double b, double u) => a + (b - a) * u;

    private static double LerpLog(double a, double b, double u) => Math.Exp(Lerp(Math.Log(a), Math.Log(b), u));

    /// <summary>The first face's centre in the world, and the ring's radius.</summary>
    public (double X, double Y) FaceAPosition => _g.FaceAPos;

    public (double X, double Y) FaceBPosition => _g.FaceBPos;

    public double RingRadius => _g.Ring;

    /// <summary>The first photo's face radius (the radius of the second photo's face, too, once it is placed).</summary>
    public double FaceRadius => _g.FaceRadius;

    /// <summary>The camera: zoom (screen heights per world unit) and the world point at the middle of the screen.</summary>
    public (double Zoom, double X, double Y) Camera(double t)
    {
        t = Math.Clamp(t, 0, 1);
        var g = _g;
        var u1 = InOut(Seg(t, 0.08, 0.36));
        var u3 = InOut(Seg(t, 0.64, 1));
        if (t < 0.64)
        {
            var drift = InOut(Seg(t, 0.4, 0.64));
            var target = Lerp(g.Middle.X, Lerp(g.Middle.X, g.FaceBPos.X, 0.25), drift);
            return (LerpLog(1, g.Zoom, u1) * (1 + 0.05 * drift), Lerp(_screenAspect / 2, target, u1), Lerp(0.5, g.Middle.Y, u1));
        }
        var c0 = (X: Lerp(g.Middle.X, g.FaceBPos.X, 0.25), Y: g.Middle.Y);
        return (LerpLog(g.Zoom * 1.05, g.ZoomEnd, u3), Lerp(c0.X, g.CentreB.X, u3), Lerp(c0.Y, g.CentreB.Y, u3));
    }

    /// <summary>How much of the dark app background shows behind the floating faces (black at rest).</summary>
    public static double Background(double t) => Sine(Seg(t, 0.1, 0.3)) * (1 - Sine(Seg(t, 0.72, 1)));

    /// <summary>The first photo's opacity: whole until the faces have joined, gone as the second photo opens.</summary>
    public static double PhotoAAlpha(double t) => 1 - Sine(Seg(t, 0.66, 0.84));

    /// <summary>The radius (world units) of the circle the first photo is cut to: all of it, then just the ring.</summary>
    public double CutRadiusA(double t) => Lerp(_g.Corner, _g.Ring, InOut(Seg(t, 0.1, 0.3)));

    /// <summary>How far the first ring is drawn, 0 to 1.</summary>
    public static double RingA(double t) => Out(Seg(t, 0, 0.14));

    /// <summary>How visible the second photo is (it appears as a face among the others).</summary>
    public static double ShowB(double t) => Out(Seg(t, 0.3, 0.4));

    /// <summary>The radius (world units) of the circle the second photo is cut to: a face first, then the whole photo.</summary>
    public double CutRadiusB(double t)
    {
        var show = ShowB(t);
        var grow = InOut(Seg(t, 0.66, 0.98));
        return grow >= 1 ? _g.CornerB : Lerp(_g.Ring * (0.6 + 0.4 * show), _g.CornerB, grow);
    }

    /// <summary>How far the second ring is lit (drawn), and how visible it is.</summary>
    public static double RingBLit(double t) => Out(Seg(t, 0.56, 0.64));

    public static double RingBAlpha(double t) => 1 - Sine(Seg(t, 0.68, 0.84));

    /// <summary>How far the accent line has shot from the first face to the second, and how visible it is.</summary>
    public static double LineProgress(double t) => InOut(Seg(t, 0.44, 0.58));

    public static double LineAlpha(double t) => 1 - Sine(Seg(t, 0.66, 0.8));

    /// <summary>How present the other faces and links are once they have gone from the scene.</summary>
    public static double Gone(double t) => 1 - Sine(Seg(t, 0.62, 0.78));

    /// <summary>How far another face (0 = the first of <see cref="Others"/>) has popped in, 0 to 1.</summary>
    public static double Appear(int other, double t) => Out(Seg(t, 0.27 + other * 0.022, 0.37 + other * 0.022));

    /// <summary>Where another face floats (world units) and how big its disc is (radius).</summary>
    public (double X, double Y, double Radius) OtherPlace(int other)
    {
        var g = _g;
        var (sx, sy) = s_spots[other % s_spots.Length];
        var radius = GraphMode ? g.Ring * (0.62 + 0.12 * ((other * 7) % 3) / 2) : g.Ring * 0.78;
        return (g.Middle.X + g.Side * sx * _screenAspect / g.Zoom, g.Middle.Y + sy / g.Zoom, radius);
    }

    // ---- The two photo layers ----

    /// <summary>The second photo's layer as seen by the camera: its scale, and how it has to be moved from where it rests (see <see cref="At"/>).</summary>
    private LayerFrame FrameB(double t, (double Zoom, double X, double Y) c)
    {
        var g = _g;
        return new LayerFrame(ShowB(t), g.ScaleB * c.Zoom,
                              (g.LocalCentreB.X - c.X) * c.Zoom / _screenAspect, (g.LocalCentreB.Y - c.Y) * c.Zoom);
    }

    /// <summary>
    /// The two photo layers: the first stays where it rests in the world and the camera moves; the second lies in the world
    /// where its face meets the first (see <see cref="CutRadiusB"/> for how much of it shows). The ends are exact: the first
    /// photo full screen at the start, the second at the end.
    /// </summary>
    public TransitionFrame At(double t)
    {
        t = Math.Clamp(t, 0, 1);
        if (t <= 0)
            return new TransitionFrame(LayerFrame.Shown, LayerFrame.Hidden);
        if (t >= 1)
            return new TransitionFrame(LayerFrame.Hidden, LayerFrame.Shown);
        var c = Camera(t);
        var a = new LayerFrame(PhotoAAlpha(t), c.Zoom, (_screenAspect / 2 - c.X) * c.Zoom / _screenAspect, (0.5 - c.Y) * c.Zoom);
        return new TransitionFrame(a, FrameB(t, c));
    }

    /// <summary>The second photo's scale against the first (the second layer's radius is the world radius over this).</summary>
    public double ScaleB => _g.ScaleB;

    /// <summary>Where the second photo's face lies on its own layer (screen heights from the layer's top left), for cutting it to a circle.</summary>
    public (double X, double Y) FaceBOnLayer
    {
        get
        {
            var hB = _g.RestHeightB;
            var wB = hB * _aspectB;
            return ((_screenAspect - wB) / 2 + FaceB.Box.CenterX * wB, (1 - hB) / 2 + FaceB.Box.CenterY * hB);
        }
    }
}
