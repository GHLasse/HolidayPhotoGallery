using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace PhotoGallery.Core.Editing;

/// <summary>
/// Draws the faces of a scaled-up photo again with GFPGAN (see <see cref="FaceRestoreModel"/>), the last step of
/// "Scale up" (Lasse, 2026-12-01): each face is lined up by its eyes, nose and mouth on the 512 × 512 square the model
/// was trained on, restored, and blended back with soft edges. <paramref name="strength"/> in <see cref="Apply"/> says
/// how much of the restored face is used, so faces don't look airbrushed.
/// </summary>
public static class FaceRestore
{
    /// <summary>The square the model works on.</summary>
    public const int Size = 512;

    /// <summary>Runs the model on one lined-up face: RGB planes from −1 to 1, 512 × 512, in and out.</summary>
    public delegate float[] RestoreFace(float[] face);

    // Where the eyes, the nose and the mouth corners sit in the model's square (FFHQ, as GFPGAN was trained),
    // left to right as seen, the same order as the face detector gives them.
    private static readonly (double X, double Y)[] Template =
    [
        (192.98138, 239.94708), (318.90277, 240.19360), (256.63416, 314.01935), (201.26117, 371.41043), (313.08905, 371.15118),
    ];

    // Faces whose eyes are closer than this (in the scaled-up photo) are too small to show anything the model could
    // draw well, and faces more than this much larger than the square would come back softer than they are.
    private const double MinEyeDistance = 16;
    private const double MaxShrink = 0.6; // square pixels per photo pixel

    /// <summary>
    /// A similarity transform (turn, scale, shift) taking the photo's points onto the template:
    /// u = A·x − B·y + Tx, v = B·x + A·y + Ty.
    /// </summary>
    public readonly record struct Alignment(double A, double B, double Tx, double Ty)
    {
        /// <summary>Square pixels per photo pixel.</summary>
        public double Scale => Math.Sqrt(A * A + B * B);

        public (double U, double V) ToSquare(double x, double y) => (A * x - B * y + Tx, B * x + A * y + Ty);

        public (double X, double Y) ToPhoto(double u, double v)
        {
            var k = A * A + B * B;
            var (du, dv) = (u - Tx, v - Ty);
            return ((A * du + B * dv) / k, (-B * du + A * dv) / k);
        }
    }

    /// <summary>The best turn, scale and shift (least squares) that lays the five points on the template.</summary>
    public static Alignment Align(IReadOnlyList<(double X, double Y)> points)
    {
        if (points.Count != Template.Length)
            throw new ArgumentException("A face needs its five points.", nameof(points));
        double mx = 0, my = 0, mu = 0, mv = 0;
        for (var i = 0; i < points.Count; i++)
        {
            mx += points[i].X;
            my += points[i].Y;
            mu += Template[i].X;
            mv += Template[i].Y;
        }
        (mx, my, mu, mv) = (mx / 5, my / 5, mu / 5, mv / 5);
        double a = 0, b = 0, norm = 0;
        for (var i = 0; i < points.Count; i++)
        {
            var (x, y) = (points[i].X - mx, points[i].Y - my);
            var (u, v) = (Template[i].X - mu, Template[i].Y - mv);
            a += x * u + y * v;
            b += x * v - y * u;
            norm += x * x + y * y;
        }
        if (norm < 1e-9)
            throw new ArgumentException("The face's points all lie on one spot.", nameof(points));
        var (ca, cb) = (a / norm, b / norm);
        return new Alignment(ca, cb, mu - (ca * mx - cb * my), mv - (cb * mx + ca * my));
    }

    /// <summary>Whether a face (its five points in the photo's pixels) is worth restoring.</summary>
    public static bool IsWorthRestoring(IReadOnlyList<(double X, double Y)> points)
    {
        if (points.Count != Template.Length)
            return false;
        var eyes = Math.Sqrt(Math.Pow(points[1].X - points[0].X, 2) + Math.Pow(points[1].Y - points[0].Y, 2));
        return eyes >= MinEyeDistance && Align(points).Scale >= MaxShrink;
    }

    /// <summary>
    /// How much of a restored face to use (0 to 1). <paramref name="preview"/> gives the part of the photo around the
    /// face with the restored face blended in at a given amount, and the face's points in that part, so the choice can
    /// look at the result (see <see cref="IdentityCheck"/>).
    /// </summary>
    public delegate float ChooseMix(IReadOnlyList<(double X, double Y)> points, Func<float, FacePatch> preview);

    /// <summary>A part of the photo (8-bit BGRA) around a face, and the face's five points in it.</summary>
    public sealed record FacePatch(byte[] Pixels, int Width, int Height, IReadOnlyList<(double X, double Y)> Points);

    /// <summary>
    /// Restores the faces (each its five points in pixels) in the photo (8-bit BGRA), in place.
    /// <paramref name="strength"/> 0 to 100 is how much of the restored faces is used. Returns how many were restored.
    /// </summary>
    public static int Apply(byte[] bgra, int width, int height, IEnumerable<IReadOnlyList<(double X, double Y)>> faces,
                            int strength, RestoreFace restore, IProgress<double>? progress = null,
                            CancellationToken cancellationToken = default)
    {
        if (strength <= 0)
            return 0;
        var mix = Math.Clamp(strength, 0, 100) / 100f;
        return Apply(bgra, width, height, faces, (_, _) => mix, restore, progress, cancellationToken);
    }

    /// <summary>
    /// Restores the faces (each its five points in pixels) in the photo (8-bit BGRA), in place, each by the amount
    /// <paramref name="choose"/> picks for it. Returns how many were restored (an amount of 0 counts as not restored).
    /// </summary>
    public static int Apply(byte[] bgra, int width, int height, IEnumerable<IReadOnlyList<(double X, double Y)>> faces,
                            ChooseMix choose, RestoreFace restore, IProgress<double>? progress = null,
                            CancellationToken cancellationToken = default)
    {
        var worth = faces.Where(IsWorthRestoring).ToList();
        var count = 0;
        for (var n = 0; n < worth.Count; n++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var points = worth[n];
            var align = Align(points);
            var restored = restore(Cut(bgra, width, height, align));
            var mix = Math.Clamp(choose(points, amount => Patch(bgra, width, height, points, align, restored, amount)), 0f, 1f)
                      * TurnAllowance(points);
            if (mix > 0)
            {
                Paste(bgra, width, height, align, restored, mix);
                count++;
            }
            progress?.Report((n + 1.0) / worth.Count);
        }
        return count;
    }

    // The part of the photo the face's square covers, with the restored face blended in by `mix`.
    private static FacePatch Patch(byte[] bgra, int width, int height, IReadOnlyList<(double X, double Y)> points,
                                   Alignment align, float[] restored, float mix)
    {
        var (left, top, right, bottom) = Footprint(align, width, height);
        var (w, h) = (right - left + 1, bottom - top + 1);
        var patch = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
            Buffer.BlockCopy(bgra, ((top + y) * width + left) * 4, patch, y * w * 4, w * 4);
        PasteInto(patch, w, h, left, top, align, restored, mix);
        return new FacePatch(patch, w, h, points.Select(p => (p.X - left, p.Y - top)).ToList());
    }

    // The photo's pixels the square covers (inclusive).
    private static (int Left, int Top, int Right, int Bottom) Footprint(Alignment align, int width, int height)
    {
        var corners = new[] { align.ToPhoto(0, 0), align.ToPhoto(Size, 0), align.ToPhoto(0, Size), align.ToPhoto(Size, Size) };
        return (Math.Clamp((int)Math.Floor(corners.Min(c => c.X)), 0, width - 1),
                Math.Clamp((int)Math.Floor(corners.Min(c => c.Y)), 0, height - 1),
                Math.Clamp((int)Math.Ceiling(corners.Max(c => c.X)), 0, width - 1),
                Math.Clamp((int)Math.Ceiling(corners.Max(c => c.Y)), 0, height - 1));
    }

    /// <summary>The face lined up on the square: RGB planes from −1 to 1.</summary>
    public static float[] Cut(byte[] bgra, int width, int height, Alignment align)
    {
        const int plane = Size * Size;
        var face = new float[3 * plane];
        Parallel.For(0, Size, v =>
        {
            for (var u = 0; u < Size; u++)
            {
                var (x, y) = align.ToPhoto(u, v);
                var (b, g, r) = Sample(bgra, width, height, x, y);
                var o = v * Size + u;
                face[o] = r / 127.5f - 1;
                face[plane + o] = g / 127.5f - 1;
                face[2 * plane + o] = b / 127.5f - 1;
            }
        });
        return face;
    }

    /// <summary>Blends the restored square back into the photo, fading out towards the square's edges.</summary>
    public static void Paste(byte[] bgra, int width, int height, Alignment align, float[] restored, float mix) =>
        PasteInto(bgra, width, height, 0, 0, align, restored, mix);

    // The same into a part of the photo whose top left pixel is the photo's (offsetX, offsetY).
    private static void PasteInto(byte[] bgra, int width, int height, int offsetX, int offsetY, Alignment align, float[] restored, float mix)
    {
        const int plane = Size * Size;
        var (left, top, right, bottom) = Footprint(align, offsetX + width, offsetY + height);
        (left, top) = (Math.Max(left, offsetX), Math.Max(top, offsetY));
        if (right < left || bottom < top)
            return;
        var grain = Grain(bgra, width, left - offsetX, top - offsetY, right - left + 1, bottom - top + 1, align.Scale);
        var grainWidth = right - left + 1;
        Parallel.For(top, bottom + 1, y =>
        {
            for (var x = left; x <= right; x++)
            {
                var (u, v) = align.ToSquare(x, y);
                var weight = Fade(u, v) * mix;
                if (weight <= 0)
                    continue;
                var i = ((y - offsetY) * width + (x - offsetX)) * 4;
                var k = ((y - top) * grainWidth + (x - left)) * 3;
                bgra[i] = Blend(bgra[i], SamplePlane(restored, 2 * plane, u, v) + grain[k], weight);
                bgra[i + 1] = Blend(bgra[i + 1], SamplePlane(restored, plane, u, v) + grain[k + 1], weight);
                bgra[i + 2] = Blend(bgra[i + 2], SamplePlane(restored, 0, u, v) + grain[k + 2], weight);
            }
        });
    }

    // The models paint skin smooth, without its pores, fine lines and freckles (Lasse, 2026-12-03). The finest detail
    // of the upscaled photo, finer than the model draws at this face's size, goes back onto the restored face.
    // Per pixel of the part (BGR), on the model's −1 to 1 scale.
    private static float[] Grain(byte[] bgra, int width, int left, int top, int partWidth, int partHeight, double scale)
    {
        var part = new byte[partWidth * partHeight * 4];
        for (var y = 0; y < partHeight; y++)
            Buffer.BlockCopy(bgra, ((top + y) * width + left) * 4, part, y * partWidth * 4, partWidth * 4);
        // A square pixel covers 1/scale photo pixels; the model's finest detail is about two of them.
        var sigma = (float)Math.Clamp(GrainSize / scale, 1.0, 6.0);
        var smooth = ImageMath.GaussianBlur(part, partWidth, partHeight, sigma);
        var grain = new float[partWidth * partHeight * 3];
        for (int p = 0, q = 0; p < part.Length; p += 4, q += 3)
            for (var c = 0; c < 3; c++)
                grain[q + c] = (part[p + c] - smooth[p + c]) / 127.5f;
        return grain;
    }

    private const double GrainSize = 2;

    // Only the face itself is taken from the model: an oval from the forehead to the chin, easing out towards its edge.
    // Outside it (hair, ears, background) the model draws poorly, smudging hair strands and making blotches, so the
    // upscaled photo stays (Lasse's example, 2026-12-02).
    private const double OvalX = 256, OvalY = 292, OvalWidth = 170, OvalHeight = 200, OvalFeather = 0.3;

    private static float Fade(double u, double v)
    {
        var (dx, dy) = ((u - OvalX) / OvalWidth, (v - OvalY) / OvalHeight);
        var d = Math.Sqrt(dx * dx + dy * dy);
        var t = Math.Clamp((1 - d) / OvalFeather, 0, 1);
        // The eyes stay mostly as upscaled: the models draw them glassy, with hard rims and made-up reflections, which
        // looks spooky even on faces looking straight at the camera (Lasse, 2026-12-02).
        var eyes = Math.Max(EyeSpot(u, v, Template[0]), EyeSpot(u, v, Template[1]));
        return (float)(t * t * (3 - 2 * t) * (1 - EyeKeep * eyes));
    }

    private const double EyeKeep = 0.75, EyeRadiusX = 34, EyeRadiusY = 22;

    // 1 on the eye, easing to 0 around it.
    private static double EyeSpot(double u, double v, (double X, double Y) eye)
    {
        var (dx, dy) = ((u - eye.X) / EyeRadiusX, (v - eye.Y) / EyeRadiusY);
        return Math.Exp(-(dx * dx + dy * dy));
    }

    /// <summary>
    /// How far the face is turned to the side: the nose's offset from between the eyes, along the line through the
    /// eyes, in eye distances (about 0 facing the camera, 0.3 and more for a face turned so that one eye hides).
    /// </summary>
    public static double Turn(IReadOnlyList<(double X, double Y)> points)
    {
        var (ex, ey) = (points[1].X - points[0].X, points[1].Y - points[0].Y);
        var length2 = ex * ex + ey * ey;
        if (length2 < 1e-9)
            return 1;
        var (mx, my) = ((points[0].X + points[1].X) / 2, (points[0].Y + points[1].Y) / 2);
        return Math.Abs(((points[2].X - mx) * ex + (points[2].Y - my) * ey) / length2);
    }

    /// <summary>
    /// How much of the restored face a face turned this far can take (0 to 1): the models were trained on faces looking
    /// at the camera and draw a turned face's far eye as if it faced the camera, which looks damaged.
    /// </summary>
    public static float TurnAllowance(IReadOnlyList<(double X, double Y)> points) =>
        (float)Math.Clamp(1 - (Turn(points) - TurnStart) / (TurnEnd - TurnStart), 0, 1);

    private const double TurnStart = 0.12, TurnEnd = 0.3;

    private static byte Blend(byte photo, float face, float weight)
    {
        var value = (face + 1) * 127.5f;
        return (byte)Math.Clamp(MathF.Round(photo + (value - photo) * weight), 0, 255);
    }

    private static (float B, float G, float R) Sample(byte[] bgra, int width, int height, double x, double y)
    {
        x = Math.Clamp(x, 0, width - 1);
        y = Math.Clamp(y, 0, height - 1);
        var (x0, y0) = ((int)x, (int)y);
        var (x1, y1) = (Math.Min(x0 + 1, width - 1), Math.Min(y0 + 1, height - 1));
        var (fx, fy) = ((float)(x - x0), (float)(y - y0));
        float At(int c) =>
            (bgra[(y0 * width + x0) * 4 + c] * (1 - fx) + bgra[(y0 * width + x1) * 4 + c] * fx) * (1 - fy)
            + (bgra[(y1 * width + x0) * 4 + c] * (1 - fx) + bgra[(y1 * width + x1) * 4 + c] * fx) * fy;
        return (At(0), At(1), At(2));
    }

    private static float SamplePlane(float[] planes, int offset, double u, double v)
    {
        u = Math.Clamp(u, 0, Size - 1);
        v = Math.Clamp(v, 0, Size - 1);
        var (u0, v0) = ((int)u, (int)v);
        var (u1, v1) = (Math.Min(u0 + 1, Size - 1), Math.Min(v0 + 1, Size - 1));
        var (fu, fv) = ((float)(u - u0), (float)(v - v0));
        return (planes[offset + v0 * Size + u0] * (1 - fu) + planes[offset + v0 * Size + u1] * fu) * (1 - fv)
               + (planes[offset + v1 * Size + u0] * (1 - fu) + planes[offset + v1 * Size + u1] * fu) * fv;
    }
}

/// <summary>
/// A face restoration model, loaded (see <see cref="FaceRestoreModel"/>). Like the upscaler it runs on the graphics card
/// through DirectML, and on the processor when there is no such card, it fails, or the user asked for that.
/// </summary>
public sealed class FaceRestorer : IDisposable
{
    private readonly string _modelPath;
    private InferenceSession _session;
    private readonly string _input;
    private readonly string _output;

    private FaceRestorer(string modelPath, InferenceSession session, bool onGraphicsCard)
    {
        _modelPath = modelPath;
        _session = session;
        _input = session.InputMetadata.Keys.First();
        // RestoreFormer++ also gives out its inner layers; only the face (the first output) is needed.
        _output = session.OutputMetadata.Keys.First();
        OnGraphicsCard = onGraphicsCard;
    }

    /// <summary>True while it runs on the graphics card, false on the processor.</summary>
    public bool OnGraphicsCard { get; private set; }

    /// <summary>Loads the model; on the graphics card unless <paramref name="processorOnly"/> or that fails.</summary>
    public static FaceRestorer Load(string modelPath, bool processorOnly = false)
    {
        if (!processorOnly)
        {
            try
            {
                return new FaceRestorer(modelPath, NewSession(modelPath, onGraphicsCard: true), true);
            }
            catch (Exception ex) when (ex is OnnxRuntimeException or EntryPointNotFoundException or DllNotFoundException)
            {
                // No DirectML here (or no card that can run it): the processor does the work.
            }
        }
        return new FaceRestorer(modelPath, NewSession(modelPath, onGraphicsCard: false), false);
    }

    private static InferenceSession NewSession(string modelPath, bool onGraphicsCard)
    {
        using var options = new SessionOptions { LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR };
        if (onGraphicsCard)
        {
            options.EnableMemoryPattern = false;
            options.ExecutionMode = ExecutionMode.ORT_SEQUENTIAL;
            options.AppendExecutionProvider_DML(0);
        }
        else
        {
            ModelThreads.Apply(options, ModelThreads.ForUser);
        }
        return new InferenceSession(modelPath, options);
    }

    /// <summary>One lined-up face restored (see <see cref="FaceRestore.RestoreFace"/>).</summary>
    public float[] Restore(float[] face)
    {
        var input = new DenseTensor<float>(face, [1, 3, FaceRestore.Size, FaceRestore.Size]);
        float[] output;
        try
        {
            output = Run(input);
        }
        catch (OnnxRuntimeException) when (OnGraphicsCard)
        {
            // A graphics card can fail mid-way (an old driver, out of memory); the processor then takes over.
            var old = _session;
            _session = NewSession(_modelPath, onGraphicsCard: false);
            OnGraphicsCard = false;
            old.Dispose();
            output = Run(input);
        }
        for (var i = 0; i < output.Length; i++)
            output[i] = float.IsFinite(output[i]) ? Math.Clamp(output[i], -1f, 1f) : 0f;
        return output;
    }

    private float[] Run(DenseTensor<float> input)
    {
        using var results = _session.Run([NamedOnnxValue.CreateFromTensor(_input, input)], [_output]);
        return results[0].AsTensor<float>().ToArray();
    }

    public void Dispose() => _session.Dispose();
}
