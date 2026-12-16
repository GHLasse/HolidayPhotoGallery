using System.Numerics;

namespace PhotoGallery.Core.Slideshow;

/// <summary>
/// The "photo pile" move (DS-2, a time change): the photo is laid down on top of a loose pile of white-bordered prints
/// and stays there, the camera tilts from straight above to a three-quarter view and sinks along the pile, and a print
/// from deeper down (the next photo) slides out sideways, rises and turns to face the camera until it fills the screen.
/// 3.6 s. Prints lower in the pile are a little darker; the pile and the table fade in after the start and out before
/// the end, so the move starts and ends exactly on the full-screen photo.
/// The app draws it natively in perspective: every print is a flat element whose 4×4 matrix (<see cref="PrintToScreen"/>)
/// maps it onto the screen. The two photo layers are the top print (the photo moved from, index 0) and the picked print
/// (the next photo, index <see cref="Picked"/>); until <see cref="SwapTime"/> a copy of the next photo lies in its place
/// in the pile, under the prints above it, and the photo layer takes over once it has slid out.
/// World units: a print's photo is 1 high, the table is the plane z = 0 and the pile stands on it (z up).
/// Before <see cref="Fit"/> is called every photo is taken as 3:2 on a 16:9 screen.
/// </summary>
public sealed class PhotoPileTransition : IStretchableMove
{
    public static readonly TimeSpan Time = TimeSpan.FromSeconds(3.6);

    /// <summary>How deep the next photo lies in the pile: usually, and when the photos are a year or more apart.</summary>
    public const int Depth = 9, DeepDepth = 16;

    /// <summary>Prints in the pile below the picked one.</summary>
    public const int Below = 5;

    /// <summary>The print border: this share of the photo's shorter side (the same as the light table's).</summary>
    public const double PrintBorder = 0.055;

    /// <summary>When the next photo's layer takes over from its copy in the pile (it has slid out from under the prints above by then).</summary>
    public const double SwapTime = 0.68;

    /// <summary>The camera's vertical field of view in radians.</summary>
    public const double FieldOfView = 0.7;

    /// <summary>How thick one layer of the (loose, "exploded") pile is.</summary>
    public const double Layer = 0.06;

    /// <summary>How much darker each print is per layer down.</summary>
    public const double ShadePerLayer = 0.022;

    /// <summary>The soft shadow under the pile: its centre and size on the table.</summary>
    public const double ShadowX = 0.05, ShadowY = -0.05, ShadowWidth = 2.6, ShadowHeight = 2.1;

    private const double Drop = 0.7;
    private readonly IReadOnlyList<Slide?> _prints;
    private double[] _aspects;
    private double _screenAspect = 16.0 / 9;
    private readonly int _seed;

    /// <param name="from">The photo on screen, laid on top of the pile.</param>
    /// <param name="to">The next photo, pulled out of the pile.</param>
    /// <param name="fillers">Other photos for the rest of the pile (used in turn, again if there are few); none gives plain prints.</param>
    /// <param name="depth">How many prints lie above the next photo, the top one included.</param>
    /// <param name="seed">Where the prints lie and how they are turned (the same seed gives the same pile).</param>
    public PhotoPileTransition(Slide from, Slide to, IReadOnlyList<Slide> fillers, int depth = Depth, int seed = 0)
    {
        if (depth < 1)
            throw new ArgumentOutOfRangeException(nameof(depth));
        Picked = depth;
        _seed = Math.Abs(seed % 10007);
        var prints = new Slide?[depth + 1 + Below];
        prints[0] = from;
        prints[depth] = to;
        var next = 0;
        for (var m = 1; m < prints.Length; m++)
        {
            if (m == depth)
                continue;
            prints[m] = fillers.Count > 0 ? fillers[next++ % fillers.Count] : null;
        }
        _prints = prints;
        _aspects = prints.Select(_ => 1.5).ToArray();
    }

    public string Key => "photo-pile";

    public TimeSpan NaturalDuration => Time;

    public double Stretch { get; set; } = 1;

    public (double Min, double Max) StretchRange => (0.8, 1.4);

    public TimeSpan Duration => NaturalDuration * Stretch;

    /// <summary>The prints from the top (0, the photo moved from) down; <c>null</c> is a print without a photo.</summary>
    public IReadOnlyList<Slide?> Prints => _prints;

    /// <summary>The index of the next photo in <see cref="Prints"/>.</summary>
    public int Picked { get; }

    public int Count => _prints.Count;

    /// <summary>
    /// Tells the move the real shapes: <paramref name="aspects"/> are the prints' photos' width over height (as many as
    /// <see cref="Prints"/>), <paramref name="screenAspect"/> the screen's width over height.
    /// </summary>
    public void Fit(IReadOnlyList<double> aspects, double screenAspect)
    {
        if (aspects.Count != _prints.Count)
            throw new ArgumentException("One aspect ratio for every print is needed.", nameof(aspects));
        _screenAspect = screenAspect > 0.1 ? screenAspect : 16.0 / 9;
        _aspects = aspects.Select(a => Math.Clamp(a > 0 ? a : 1.5, 0.2, 5)).ToArray();
    }

    /// <summary>The photo's width over height of a print.</summary>
    public double Aspect(int m) => _aspects[m];

    /// <summary>The white border of a print, on every side.</summary>
    public double Border(int m) => PrintBorder * Math.Min(1, _aspects[m]);

    /// <summary>How visible the props are (the pile, its shadow, the borders, the table): in after the start, out before the end.</summary>
    public static double Props(double t) =>
        Easing.SineInOut(Seg(t, 0, 0.16)) * (1 - Easing.SineInOut(Seg(t, 0.84, 1)));

    /// <summary>How visible a print's photo is (its border goes with <see cref="Props"/>). For the picked print this is its copy in the pile, until <see cref="SwapTime"/>.</summary>
    public double PhotoOpacity(int m, double t)
    {
        t = Math.Clamp(t, 0, 1);
        if (m == 0)
            return t < 0.5 ? 1 : Props(t);
        if (m == Picked)
            return t < SwapTime ? Props(t) : 0;
        return Props(t);
    }

    /// <summary>How bright a print is (1 = as it is): lower prints are darker; the picked one lightens as it slides out.</summary>
    public double Shade(int m, double t)
    {
        var shade = 1 - ShadePerLayer * m;
        return m == Picked ? Lerp(shade, 1, Easing.SineInOut(Seg(t, 0.5, SwapTime))) : shade;
    }

    /// <summary>How much of the screen's height a print's photo fills at rest.</summary>
    public double FitHeight(int m) => Math.Min(1, _screenAspect / _aspects[m]);

    /// <summary>How far the camera is from a print's photo when that photo fills the screen as it does at rest.</summary>
    private double RestDistance(int m) => 0.5 / Math.Tan(FieldOfView / 2) / FitHeight(m);

    private double Rnd(int m)
    {
        var x = Math.Sin((_seed * 31 + m) * 12.9898) * 43758.5453;
        return x - Math.Floor(x);
    }

    private double TopZ => _prints.Count * Layer;

    /// <summary>Where a print lies in the pile (its centre) and how it is turned about the vertical, in radians.</summary>
    public (Vector3d Centre, double Turn) Rest(int m)
    {
        if (m == 0)
            return (new Vector3d(0, 0, TopZ), -0.1);
        return (new Vector3d((Rnd(m) - 0.5) * 0.22, (Rnd(m + 50) - 0.5) * 0.16, (_prints.Count - m) * Layer), (Rnd(m + 90) - 0.5) * 0.3);
    }

    /// <summary>The camera at <paramref name="t"/>: its eye, the spot it looks at and its up direction.</summary>
    public (Vector3d Eye, Vector3d Target, Vector3d Up) Camera(double t)
    {
        t = Math.Clamp(t, 0, 1);
        var top = Rest(0).Centre;
        var k0 = (Eye: top + new Vector3d(0, 0, Drop + RestDistance(0)), Target: top + new Vector3d(0, 0, Drop), Up: new Vector3d(0, 1, 0));
        var k1 = Key1();
        var k2 = Key2();
        var a1 = CubicInOut(Seg(t, 0.06, 0.4));
        var a2 = CubicInOut(Seg(t, 0.36, 0.62));
        var first = Between(k0, k1, a1);
        return a2 > 0 ? Between(first, k2, a2) : first;
    }

    // Between two camera keys: the spot looked at moves straight, the eye swings around it (its distance changes
    // evenly), so it never cuts in close to what it looks at on the way.
    private static (Vector3d Eye, Vector3d Target, Vector3d Up) Between(
        (Vector3d Eye, Vector3d Target, Vector3d Up) a, (Vector3d Eye, Vector3d Target, Vector3d Up) b, double u)
    {
        if (u <= 0)
            return a;
        if (u >= 1)
            return b;
        var target = Vector3d.Lerp(a.Target, b.Target, u);
        var from = a.Eye - a.Target;
        var to = b.Eye - b.Target;
        var direction = Vector3d.Lerp(from.Normalized(), to.Normalized(), u).Normalized();
        var eye = target + direction * Lerp(from.Length, to.Length, u);
        return (eye, target, Vector3d.Lerp(a.Up, b.Up, u).Normalized());
    }

    // The three-quarter view over the pile.
    private (Vector3d Eye, Vector3d Target, Vector3d Up) Key1()
    {
        const double distance = 3.4, tilt = 0.95;
        var midZ = TopZ * 0.55;
        return (new Vector3d(0.5, -distance * Math.Sin(tilt), midZ + distance * Math.Cos(tilt)), new Vector3d(0.2, 0, midZ), new Vector3d(0, 0, 1));
    }

    // Lower, at the picked print's height, looking at where it slides out to.
    private (Vector3d Eye, Vector3d Target, Vector3d Up) Key2()
    {
        // Far enough back that the print only ever comes closer on its way to filling the screen (a wide one rests further off).
        const double tilt = 1.15;
        var distance = Math.Max(2.5, RestDistance(Picked) + 0.8);
        var target = Rest(Picked).Centre + new Vector3d(0.6 * SlideDistance(), 0, 0.1);
        return (target + new Vector3d(0.35, -distance * Math.Sin(tilt), distance * Math.Cos(tilt)), target, new Vector3d(0, 0, 1));
    }

    private static (Vector3d Forward, Vector3d Right, Vector3d Up) Basis(Vector3d eye, Vector3d target, Vector3d up)
    {
        var f = (target - eye).Normalized();
        var s = Vector3d.Cross(f, up).Normalized();
        return (f, s, Vector3d.Cross(s, f));
    }

    /// <summary>
    /// Where a print is at <paramref name="t"/>: its centre and its photo's right and up directions. The top print is laid
    /// down from the air above the pile, where it fills the screen; the picked print slides out, rises and turns to
    /// face the camera; the others lie still.
    /// </summary>
    public (Vector3d Centre, Vector3d Right, Vector3d Up) Pose(int m, double t)
    {
        t = Math.Clamp(t, 0, 1);
        var (centre, turn) = Rest(m);
        var right = new Vector3d(Math.Cos(turn), Math.Sin(turn), 0);
        var up = new Vector3d(-Math.Sin(turn), Math.Cos(turn), 0);
        if (m == 0)
        {
            var u = CubicInOut(Seg(t, 0.04, 0.38));
            var r = Lerp(0, turn, u);
            return (centre + new Vector3d(0, 0, Drop * (1 - u)), new Vector3d(Math.Cos(r), Math.Sin(r), 0), new Vector3d(-Math.Sin(r), Math.Cos(r), 0));
        }
        if (m != Picked)
            return (centre, right, up);

        var slide = CubicInOut(Seg(t, 0.5, 0.68));
        var slid = centre + right * (slide * SlideDistance());
        var rise = CubicInOut(Seg(t, 0.62, 1));
        if (rise <= 0)
            return (slid, right, up);
        var k2 = Key2();
        var (f2, r2, u2) = Basis(k2.Eye, k2.Target, k2.Up);
        var final = k2.Eye + f2 * RestDistance(m);
        if (rise >= 1)
            return (final, r2, u2);
        var lift = Math.Sin(Math.PI * rise) * 0.25;
        var at = Vector3d.Lerp(slid, final, rise) + new Vector3d(0, 0, lift * (1 - rise));
        // It has turned to face the camera a moment before it arrives, so a tilted edge never reaches past the screen.
        var turned = CubicInOut(Seg(t, 0.62, 0.94));
        if (turned >= 1)
            return (at, r2, u2);
        var q = Quat.Slerp(Quat.FromBasis(right, up), Quat.FromBasis(r2, u2), turned);
        return (at, q.Rotate(new Vector3d(1, 0, 0)), q.Rotate(new Vector3d(0, 1, 0)));
    }

    /// <summary>How far the picked print slides out: clear of the widest print above it, with a little room.</summary>
    public double SlideDistance()
    {
        var widest = Enumerable.Range(0, Picked).Max(m => Math.Min(_aspects[m], 3));
        return _aspects[Picked] / 2 + widest / 2 + 0.3;
    }

    /// <summary>
    /// The matrix (row vectors, as System.Numerics and the compositor use them) that puts a print on the screen at
    /// <paramref name="t"/>: from the print's photo coordinates (origin at the photo's centre, x right, y down, the
    /// photo 1 high) to screen coordinates in screen heights (origin top left), with the perspective in the w column.
    /// At rest (the top print at t = 0, the picked one at t = 1) it is the plain 2D fit of the photo on the screen.
    /// </summary>
    public Matrix4x4 PrintToScreen(int m, double t)
    {
        var (centre, right, up) = Pose(m, t);
        return PlaneToScreen(centre, right, up, t);
    }

    /// <summary>The same for the soft shadow under the pile: from shadow coordinates (origin at its centre, 1 = one world unit, y down).</summary>
    public Matrix4x4 ShadowToScreen(double t) =>
        PlaneToScreen(new Vector3d(ShadowX, ShadowY, 0.001), new Vector3d(1, 0, 0), new Vector3d(0, 1, 0), t);

    private Matrix4x4 PlaneToScreen(Vector3d centre, Vector3d right, Vector3d up, double t)
    {
        var (eye, target, camUp) = Camera(t);
        var (f, s, u) = Basis(eye, target, camUp);
        var k = 0.5 / Math.Tan(FieldOfView / 2);
        var aspect = _screenAspect;
        // A direction (or the offset from the eye) in camera terms, then where it goes: x' = w·aspect/2 + k·x, y' = w/2 − k·y, w = depth.
        Vector4 Row(Vector3d v)
        {
            double x = Vector3d.Dot(v, s), y = Vector3d.Dot(v, u), w = Vector3d.Dot(v, f);
            return new Vector4((float)(aspect / 2 * w + k * x), (float)(0.5 * w - k * y), 0, (float)w);
        }
        var r1 = Row(right);
        var r2 = Row(-up); // the photo's y runs down
        var r4 = Row(centre - eye);
        // Scaled so w is 1 at the print's centre: the same picture, and exact at rest.
        var scale = 1 / r4.W;
        return new Matrix4x4(
            r1.X * scale, r1.Y * scale, 0, r1.W * scale,
            r2.X * scale, r2.Y * scale, 0, r2.W * scale,
            0, 0, 1, 0,
            r4.X * scale, r4.Y * scale, 0, 1);
    }

    /// <summary>Where a point of a print (photo coordinates) lands on the screen, in screen heights.</summary>
    public static (double X, double Y) Apply(Matrix4x4 matrix, double x, double y)
    {
        var v = Vector4.Transform(new Vector4((float)x, (float)y, 0, 1), matrix);
        return (v.X / v.W, v.Y / v.W);
    }

    /// <summary>
    /// The two photo layers as plain 2D frames (for a player that can't draw perspective): the photos' centres and
    /// heights as the camera sees them. The next photo shows from <see cref="SwapTime"/>.
    /// </summary>
    public TransitionFrame At(double t)
    {
        t = Math.Clamp(t, 0, 1);
        if (t <= 0)
            return new TransitionFrame(LayerFrame.Shown, LayerFrame.Hidden);
        if (t >= 1)
            return new TransitionFrame(LayerFrame.Hidden, LayerFrame.Shown);
        return new TransitionFrame(Flat(0, t, PhotoOpacity(0, t)), Flat(Picked, t, t < SwapTime ? 0 : 1));
    }

    private LayerFrame Flat(int m, double t, double opacity)
    {
        var matrix = PrintToScreen(m, t);
        var (cx, cy) = Apply(matrix, 0, 0);
        var (_, top) = Apply(matrix, 0, -0.5);
        var (_, bottom) = Apply(matrix, 0, 0.5);
        var scale = Math.Abs(bottom - top) / FitHeight(m);
        return new LayerFrame(opacity, scale, (cx - _screenAspect / 2) / _screenAspect, cy - 0.5);
    }

    private static double Seg(double t, double a, double b) => Math.Clamp((t - a) / (b - a), 0, 1);

    private static double Lerp(double a, double b, double u) => a + (b - a) * u;

    private static double CubicInOut(double x) => x < 0.5 ? 4 * x * x * x : 1 - Math.Pow(-2 * x + 2, 3) / 2;

    /// <summary>A unit quaternion in doubles, for the picked print's turn.</summary>
    private readonly record struct Quat(double W, double X, double Y, double Z)
    {
        public static Quat FromBasis(Vector3d x, Vector3d y)
        {
            var z = Vector3d.Cross(x, y);
            double m00 = x.X, m01 = y.X, m02 = z.X, m10 = x.Y, m11 = y.Y, m12 = z.Y, m20 = x.Z, m21 = y.Z, m22 = z.Z;
            var trace = m00 + m11 + m22;
            if (trace > 0)
            {
                var s = 0.5 / Math.Sqrt(trace + 1);
                return new Quat(0.25 / s, (m21 - m12) * s, (m02 - m20) * s, (m10 - m01) * s);
            }
            if (m00 > m11 && m00 > m22)
            {
                var s = 2 * Math.Sqrt(1 + m00 - m11 - m22);
                return new Quat((m21 - m12) / s, 0.25 * s, (m01 + m10) / s, (m02 + m20) / s);
            }
            if (m11 > m22)
            {
                var s = 2 * Math.Sqrt(1 + m11 - m00 - m22);
                return new Quat((m02 - m20) / s, (m01 + m10) / s, 0.25 * s, (m12 + m21) / s);
            }
            var s2 = 2 * Math.Sqrt(1 + m22 - m00 - m11);
            return new Quat((m10 - m01) / s2, (m02 + m20) / s2, (m12 + m21) / s2, 0.25 * s2);
        }

        public static Quat Slerp(Quat a, Quat b, double u)
        {
            var d = a.W * b.W + a.X * b.X + a.Y * b.Y + a.Z * b.Z;
            if (d < 0)
            {
                b = new Quat(-b.W, -b.X, -b.Y, -b.Z);
                d = -d;
            }
            double wa, wb;
            if (d > 0.9995)
            {
                wa = 1 - u;
                wb = u;
            }
            else
            {
                var theta = Math.Acos(d);
                var sin = Math.Sin(theta);
                wa = Math.Sin((1 - u) * theta) / sin;
                wb = Math.Sin(u * theta) / sin;
            }
            var q = new Quat(wa * a.W + wb * b.W, wa * a.X + wb * b.X, wa * a.Y + wb * b.Y, wa * a.Z + wb * b.Z);
            var length = Math.Sqrt(q.W * q.W + q.X * q.X + q.Y * q.Y + q.Z * q.Z);
            return new Quat(q.W / length, q.X / length, q.Y / length, q.Z / length);
        }

        public Vector3d Rotate(Vector3d v)
        {
            // v + 2w(q×v) + 2 q×(q×v)
            var q = new Vector3d(X, Y, Z);
            var c = Vector3d.Cross(q, v);
            return v + c * (2 * W) + Vector3d.Cross(q, c) * 2;
        }
    }
}

/// <summary>A point or direction in doubles (System.Numerics only has floats, which are not exact enough for the rest frames).</summary>
public readonly record struct Vector3d(double X, double Y, double Z)
{
    public static Vector3d operator +(Vector3d a, Vector3d b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);

    public static Vector3d operator -(Vector3d a, Vector3d b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

    public static Vector3d operator -(Vector3d a) => new(-a.X, -a.Y, -a.Z);

    public static Vector3d operator *(Vector3d a, double k) => new(a.X * k, a.Y * k, a.Z * k);

    public double Length => Math.Sqrt(X * X + Y * Y + Z * Z);

    public Vector3d Normalized() => this * (1 / Length);

    public static double Dot(Vector3d a, Vector3d b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

    public static Vector3d Cross(Vector3d a, Vector3d b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

    public static Vector3d Lerp(Vector3d a, Vector3d b, double u) => a + (b - a) * u;
}
