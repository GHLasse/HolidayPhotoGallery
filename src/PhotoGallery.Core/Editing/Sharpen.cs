namespace PhotoGallery.Core.Editing;

/// <summary>
/// The Edit pane's "Sharpen" slider (E-17): an unsharp mask, the light option next to the AI blur removal. It works on
/// brightness only, so edges get no coloured fringes; it leaves the faintest differences and the single-pixel grain
/// alone, so skies and walls get no extra grain; and an edge may not overshoot the light and dark next to it by much,
/// so strong settings give no bright or dark halos.
/// </summary>
public static class Sharpen
{
    /// <summary>Strength in percent (0 to 100); 0 means no sharpening.</summary>
    public const int Max = 100;

    // At full strength an edge gets 2.5 times its own contrast added (before the halo limit). The first version added
    // 1.5 times with a radius of under a pixel on the preview, which changed nothing visible on a soft photo (6.19).
    private const double FullAmount = 2.5;

    // Differences up to this (in 1/255) are taken for grain and not sharpened; just above it they fade in.
    private const int Threshold = 2;

    // The preview is worked out at this long side; Radius scales from it, so the slider shows what Save will do.
    private const double PreviewSide = 2048;

    /// <summary>
    /// The blur radius in pixels for a picture of this size: 1.3 pixels on the 2048 pixel preview, about 2.5 on a
    /// 12 MP photo, so the photo looks the same on screen whether it is the preview or the saved file.
    /// </summary>
    public static double Radius(int width, int height) => Math.Max(0.8, 1.3 * Math.Max(width, height) / PreviewSide);

    /// <summary>Sharpens the 8-bit BGRA picture in place by <paramref name="strength"/> percent.</summary>
    public static void Apply(byte[] bgra, int width, int height, int strength)
    {
        if (strength <= 0 || width < 3 || height < 3)
            return;
        if (bgra.Length != width * height * 4)
            throw new ArgumentException("The picture does not have this size.");
        var amount = (float)(Math.Min(strength, Max) * FullAmount / Max);
        var count = width * height;

        // Brightness (Rec. 601 weights, which follow what the eye sees well enough for this).
        var luma = new float[count];
        for (var p = 0; p < count; p++)
        {
            var i = p * 4;
            luma[p] = 0.114f * bgra[i] + 0.587f * bgra[i + 1] + 0.299f * bgra[i + 2];
        }
        var radius = Radius(width, height);
        var blurred = GaussianBlur(luma, width, height, radius);
        // Detail finer than a fraction of the radius is grain on a big photo, not an edge: it is left out.
        var fineSigma = radius * 0.3;
        var fine = fineSigma >= 0.5 ? GaussianBlur(luma, width, height, fineSigma) : luma;
        // The light and dark around each pixel, for the halo limit.
        var reach = Math.Max(1, (int)Math.Round(radius));
        var (low, high) = MinMax(luma, width, height, reach);

        Parallel.For(0, height, y =>
        {
            for (int x = 0, p = y * width; x < width; x++, p++)
            {
                var detail = fine[p] - blurred[p];
                var size = Math.Abs(detail);
                if (size <= Threshold)
                    continue;
                // Fades in over the next few levels, so there is no hard step between sharpened and left alone.
                var fade = Math.Min(1f, (size - Threshold) / (2f * Threshold));
                var wanted = luma[p] + detail * amount * fade;
                // An edge may go a little past the light and dark beside it, enough to look crisp, not to glow.
                var spare = 2f + 0.15f * (high[p] - low[p]);
                var add = Math.Clamp(wanted, low[p] - spare, high[p] + spare) - luma[p];
                var i = p * 4;
                for (var c = 0; c < 3; c++)
                    bgra[i + c] = (byte)Math.Clamp(MathF.Round(bgra[i + c] + add), 0f, 255f);
            }
        });
    }

    // The smallest and largest value in the square of reach pixels around each pixel (one pass each way).
    private static (float[] Low, float[] High) MinMax(float[] source, int width, int height, int reach)
    {
        var lowAcross = new float[source.Length];
        var highAcross = new float[source.Length];
        Parallel.For(0, height, y =>
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                float lo = float.MaxValue, hi = float.MinValue;
                for (int k = Math.Max(0, x - reach), end = Math.Min(width - 1, x + reach); k <= end; k++)
                {
                    var v = source[row + k];
                    if (v < lo) lo = v;
                    if (v > hi) hi = v;
                }
                lowAcross[row + x] = lo;
                highAcross[row + x] = hi;
            }
        });
        var low = new float[source.Length];
        var high = new float[source.Length];
        Parallel.For(0, height, y =>
        {
            int from = Math.Max(0, y - reach), to = Math.Min(height - 1, y + reach);
            for (var x = 0; x < width; x++)
            {
                float lo = float.MaxValue, hi = float.MinValue;
                for (var k = from; k <= to; k++)
                {
                    var i = k * width + x;
                    if (lowAcross[i] < lo) lo = lowAcross[i];
                    if (highAcross[i] > hi) hi = highAcross[i];
                }
                low[y * width + x] = lo;
                high[y * width + x] = hi;
            }
        });
        return (low, high);
    }

    private static float[] GaussianBlur(float[] source, int width, int height, double sigma)
    {
        var reach = Math.Max(1, (int)Math.Ceiling(sigma * 3));
        var kernel = new float[2 * reach + 1];
        double sum = 0;
        for (var k = -reach; k <= reach; k++)
            sum += kernel[k + reach] = (float)Math.Exp(-k * k / (2 * sigma * sigma));
        for (var k = 0; k < kernel.Length; k++)
            kernel[k] /= (float)sum;

        var across = new float[source.Length];
        Parallel.For(0, height, y =>
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                float v = 0;
                for (var k = -reach; k <= reach; k++)
                    v += kernel[k + reach] * source[row + Math.Clamp(x + k, 0, width - 1)];
                across[row + x] = v;
            }
        });
        var result = new float[source.Length];
        Parallel.For(0, height, y =>
        {
            for (var x = 0; x < width; x++)
            {
                float v = 0;
                for (var k = -reach; k <= reach; k++)
                    v += kernel[k + reach] * across[Math.Clamp(y + k, 0, height - 1) * width + x];
                result[y * width + x] = v;
            }
        });
        return result;
    }
}
