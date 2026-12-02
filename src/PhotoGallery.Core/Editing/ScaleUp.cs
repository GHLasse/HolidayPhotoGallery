namespace PhotoGallery.Core.Editing;

/// <summary>The sizes "Scale up" in the Edit pane offers, by the photo's long edge.</summary>
public enum ScaleUpTarget
{
    None = 0,
    Hd = 1920,
    FourK = 3840,
    EightK = 7680,
}

/// <summary>
/// Scales a photo up to HD, 4K or 8K (by its long edge) with a 4× AI upscaler (Real-ESRGAN, see
/// <see cref="Upscaler"/>), then resamples the 4× result to the exact size. The photo is done in bands of rows,
/// and each band of the 4× picture is resampled straight into the result row by row, so memory stays small even
/// for 8K: a 4000 px photo would be 16000 px wide at 4×, which is never held whole.
/// </summary>
public static class ScaleUp
{
    /// <summary>Scales a band of a picture (8-bit BGRA) up exactly 4×, e.g. with <see cref="Upscaler.Upscale"/>.</summary>
    public delegate byte[] Upscale4x(byte[] bgra, int width, int height, IProgress<double>? progress, CancellationToken cancellationToken);

    private const int Factor = 4;
    private const int Margin = 16;                     // source rows above and below each band, so bands join without seams
    private const long MaxBandPixels = 40_000_000;   // pixels of the 4× band held at once (160 MB)

    /// <summary>The long edge of the target size, in pixels.</summary>
    public static int LongEdge(ScaleUpTarget target) => (int)target;

    /// <summary>The size the photo gets, its shape kept; null when it is already at least that large.</summary>
    public static (int Width, int Height)? TargetSize(int width, int height, ScaleUpTarget target)
    {
        var edge = LongEdge(target);
        if (edge <= 0 || width <= 0 || height <= 0 || Math.Max(width, height) >= edge)
            return null;
        var factor = (double)edge / Math.Max(width, height);
        return width >= height
            ? (edge, Math.Max(1, (int)Math.Round(height * factor)))
            : (Math.Max(1, (int)Math.Round(width * factor)), edge);
    }

    /// <summary>Source rows done per band, so the 4× band stays under <see cref="MaxBandPixels"/>.</summary>
    public static int BandRows(int width) =>
        (int)Math.Clamp(MaxBandPixels / ((long)Factor * Factor * width) - 2 * Margin, 32, 1024);

    /// <summary>The bands (first source row, row count, with their margins) a photo of this size is done in.</summary>
    public static IReadOnlyList<(int Start, int Rows)> Bands(int width, int height, int? bandRows = null)
    {
        var rows = bandRows ?? BandRows(width);
        var bands = new List<(int, int)>();
        for (var start = 0; start < height; start += rows)
        {
            var from = Math.Max(0, start - Margin);
            var to = Math.Min(height, start + rows + Margin);
            bands.Add((from, to - from));
        }
        return bands;
    }

    /// <summary>
    /// The photo (8-bit BGRA) at <paramref name="targetWidth"/> × <paramref name="targetHeight"/>, drawn by the
    /// upscaler. Progress goes from 0 to 1 over all bands.
    /// </summary>
    public static byte[] Apply(byte[] bgra, int width, int height, int targetWidth, int targetHeight, Upscale4x upscale,
                               IProgress<double>? progress = null, CancellationToken cancellationToken = default,
                               int? bandRows = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(targetWidth, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(targetHeight, 1);
        var result = new byte[(long)targetWidth * targetHeight * 4 > int.MaxValue
            ? throw new ArgumentOutOfRangeException(nameof(targetWidth), "The picture is too large.")
            : targetWidth * targetHeight * 4];

        var bigWidth = width * Factor;
        // Across, every band is resampled the same way: from the 4× width to the target width.
        var columns = Weights(bigWidth, targetWidth, (double)bigWidth / targetWidth, i => (i + 0.5) * bigWidth / targetWidth - 0.5);
        var rowsPerBand = bandRows ?? BandRows(width);
        var bandCount = (height + rowsPerBand - 1) / rowsPerBand;
        var scaleY = (double)height / targetHeight; // source rows per target row

        for (var band = 0; band < bandCount; band++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var first = band * rowsPerBand;                       // the band's own source rows: first..last-1
            var last = Math.Min(height, first + rowsPerBand);
            var from = Math.Max(0, first - Margin);               // with margins
            var to = Math.Min(height, last + Margin);

            // The target rows whose centre lies in the band's own rows, so every row belongs to exactly one band.
            var targetFirst = FirstTargetRow(first, scaleY, targetHeight);
            var targetLast = last == height ? targetHeight : FirstTargetRow(last, scaleY, targetHeight);
            if (targetFirst >= targetLast)
                continue;

            var rows = to - from;
            var slice = new byte[width * rows * 4];
            Buffer.BlockCopy(bgra, from * width * 4, slice, 0, slice.Length);
            var done = band;
            var bandProgress = progress is null ? null : new SyncProgress(p => progress.Report((done + p) / bandCount));
            var big = upscale(slice, width, rows, bandProgress, cancellationToken);
            var bigRows = rows * Factor;
            if (big.Length != bigWidth * bigRows * 4)
                throw new InvalidOperationException("The upscaler did not scale the picture 4×.");

            // Down the band: target row t sits at source row (t + 0.5)·scaleY − 0.5, which in the 4× band is
            // ((that − from) + 0.5)·4 − 0.5.
            var bigScale = scaleY * Factor;
            var rowWeights = Weights(bigRows, targetLast - targetFirst, bigScale,
                                     i => (((targetFirst + i + 0.5) * scaleY - 0.5 - from) + 0.5) * Factor - 0.5);
            Parallel.For(0, targetLast - targetFirst,
                         () => new float[bigWidth * 4],
                         (i, _, line) =>
                         {
                             // Down first, into one 4×-wide row, then across into the result.
                             var (start, weights) = rowWeights[i];
                             Array.Clear(line);
                             for (var k = 0; k < weights.Length; k++)
                             {
                                 var w = (float)weights[k];
                                 var offset = (start + k) * bigWidth * 4;
                                 for (var x = 0; x < bigWidth * 4; x++)
                                     line[x] += w * big[offset + x];
                             }
                             var target = (targetFirst + i) * targetWidth * 4;
                             for (var x = 0; x < targetWidth; x++)
                             {
                                 var (cs, cw) = columns[x];
                                 float b = 0, g = 0, r = 0, a = 0;
                                 for (var k = 0; k < cw.Length; k++)
                                 {
                                     var w = (float)cw[k];
                                     var p = (cs + k) * 4;
                                     b += w * line[p];
                                     g += w * line[p + 1];
                                     r += w * line[p + 2];
                                     a += w * line[p + 3];
                                 }
                                 result[target + x * 4] = ToByte(b);
                                 result[target + x * 4 + 1] = ToByte(g);
                                 result[target + x * 4 + 2] = ToByte(r);
                                 result[target + x * 4 + 3] = ToByte(a);
                             }
                             return line;
                         },
                         _ => { });
        }
        // The upscaler only draws colours: see-through parts (a PNG's) keep their transparency, smoothly scaled.
        if (HasTransparency(bgra))
        {
            var alpha = ImageMath.Resize(bgra, width, height, targetWidth, targetHeight, ImageMath.Resampler.Lanczos3);
            for (var i = 3; i < result.Length; i += 4)
                result[i] = alpha[i];
        }
        progress?.Report(1);
        return result;
    }

    private static bool HasTransparency(byte[] bgra)
    {
        for (var i = 3; i < bgra.Length; i += 4)
            if (bgra[i] != 255)
                return true;
        return false;
    }

    // The first target row whose centre lies at or below source row `row`.
    private static int FirstTargetRow(int row, double scaleY, int targetHeight) =>
        Math.Clamp((int)Math.Ceiling((row + 0.5) / scaleY - 0.5), 0, targetHeight);

    private static byte ToByte(float value) => (byte)Math.Clamp(MathF.Round(value), 0, 255);

    // For each target pixel: the first source pixel it reads and Lanczos-3 weights summing to 1. `scale` is source
    // pixels per target pixel; shrinking widens the kernel so every source pixel counts.
    private static (int Start, double[] Weights)[] Weights(int source, int target, double scale, Func<int, double> centreOf)
    {
        const double Radius = 3;
        var widen = Math.Max(1, scale);
        var support = Radius * widen;
        var result = new (int, double[])[target];
        for (var i = 0; i < target; i++)
        {
            var centre = centreOf(i);
            var start = Math.Clamp((int)Math.Floor(centre - support), 0, source - 1);
            var end = Math.Clamp((int)Math.Ceiling(centre + support), start, source - 1);
            var weights = new double[end - start + 1];
            double total = 0;
            for (var j = start; j <= end; j++)
                total += weights[j - start] = Lanczos3((j - centre) / widen);
            if (Math.Abs(total) < 1e-9)
            {
                var nearest = Math.Clamp((int)Math.Round(centre), 0, source - 1);
                result[i] = (nearest, [1.0]);
                continue;
            }
            for (var j = 0; j < weights.Length; j++)
                weights[j] /= total;
            result[i] = (start, weights);
        }
        return result;
    }

    private static double Lanczos3(double x)
    {
        x = Math.Abs(x);
        if (x < 1e-9)
            return 1;
        if (x >= 3)
            return 0;
        var px = Math.PI * x;
        return 3 * Math.Sin(px) * Math.Sin(px / 3) / (px * px);
    }

    // Reports on the calling thread (Progress<T> would post to a captured context and arrive late or out of order).
    // NeedsCleanup's limits, from 4xNomosWebPhoto and Real-ESRGAN side by side on clean, compressed and blurry
    // copies of test photos and Lasse's example (2026-12-02). A sharp photo keeps about 0.65 to 0.85 of the next
    // coarser level's detail at pixel level; one enlarged from a smaller copy about 0.5. A blocky photo's 8 × 8 JPEG
    // grid edges are about 1.35 times as strong as other edges at quality 30, 1.1 to 1.15 at 75 to 50 (which
    // Nomos copes with); a sharp web or camera photo can reach 1.3 to 1.45 too, with detail above 0.73, so
    // blockiness only counts on softer ones.
    private const double SoftDetail = 0.58;
    private const double Blocky = 1.3;
    private const double BlockySoftDetail = 0.7;

    /// <summary>
    /// True when the picture is already blurry (enlarged from a smaller copy) or heavily compressed: the photo
    /// model then sharpens its flaws, and Real-ESRGAN, trained on rougher pictures, smooths them away instead.
    /// </summary>
    public static bool NeedsCleanup(byte[] bgra, int width, int height)
    {
        var (detail, blockiness) = Roughness(bgra, width, height);
        return detail < SoftDetail || (blockiness > Blocky && detail < BlockySoftDetail);
    }

    /// <summary>
    /// Detail: how much the brightness differs from its 2 × 2 averages, compared with how much those differ from
    /// their own 2 × 2 averages. Blockiness: how much stronger the edges on the strongest 8-pixel grid are than the
    /// others (JPEG's blocks; the grid can be anywhere after a crop).
    /// </summary>
    public static (double Detail, double Blockiness) Roughness(byte[] bgra, int width, int height)
    {
        var (w, h) = (width & ~3, height & ~3);
        if (w < 16 || h < 16)
            return (1, 1);
        var luma = new float[w * h];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var i = (y * width + x) * 4;
                luma[y * w + x] = 0.114f * bgra[i] + 0.587f * bgra[i + 1] + 0.299f * bgra[i + 2];
            }
        }

        var (half, halfWidth) = (Halve(luma, w, h), w / 2);
        var quarter = Halve(half, halfWidth, h / 2);
        double fine = 0, coarse = 0;
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
                fine += Math.Abs(luma[y * w + x] - half[y / 2 * halfWidth + x / 2]);
        for (var y = 0; y < h / 2; y++)
            for (var x = 0; x < halfWidth; x++)
                coarse += Math.Abs(half[y * halfWidth + x] - quarter[y / 2 * (w / 4) + x / 4]);
        var detail = fine / w / h / (coarse / halfWidth / (h / 2) + 1e-3);

        var columns = new double[8];
        var rows = new double[8];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var v = luma[y * w + x];
                if (x + 1 < w)
                    columns[x & 7] += Math.Abs(luma[y * w + x + 1] - v);
                if (y + 1 < h)
                    rows[y & 7] += Math.Abs(luma[(y + 1) * w + x] - v);
            }
        }
        return (detail, (GridStrength(columns) + GridStrength(rows)) / 2);
    }

    private static float[] Halve(float[] pixels, int width, int height)
    {
        var (w, h) = (width / 2, height / 2);
        var half = new float[w * h];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var i = 2 * y * width + 2 * x;
                half[y * w + x] = (pixels[i] + pixels[i + 1] + pixels[i + width] + pixels[i + width + 1]) / 4;
            }
        }
        return half;
    }

    // The strongest of the 8 grid positions compared with the median of the other 7.
    private static double GridStrength(double[] edges)
    {
        var strongest = Array.IndexOf(edges, edges.Max());
        var others = edges.Where((_, i) => i != strongest).Order().ToArray();
        return edges[strongest] / (others[others.Length / 2] + 1e-3);
    }

    private sealed class SyncProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
