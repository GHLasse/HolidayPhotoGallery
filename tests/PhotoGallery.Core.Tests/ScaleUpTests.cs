using PhotoGallery.Core.Editing;

namespace PhotoGallery.Core.Tests;

public sealed class ScaleUpTests
{
    // A stand-in for the AI model: plain Lanczos, exactly 4×.
    private static byte[] Plain4x(byte[] bgra, int width, int height, IProgress<double>? progress, CancellationToken token) =>
        ImageMath.Resize(bgra, width, height, width * 4, height * 4, ImageMath.Resampler.Lanczos3);

    private static byte[] Gradient(int width, int height, byte alpha = 255)
    {
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var i = (y * width + x) * 4;
                pixels[i] = (byte)(x * 255 / (width - 1));
                pixels[i + 1] = (byte)(y * 255 / (height - 1));
                pixels[i + 2] = (byte)((x + y) % 2 == 0 ? 60 : 200 - (x * 100 / width)); // fine checker detail
                pixels[i + 3] = alpha;
            }
        return pixels;
    }

    [Fact]
    public void Target_size_follows_the_long_edge_and_keeps_the_shape()
    {
        Assert.Equal((1920, 1440), ScaleUp.TargetSize(1000, 750, ScaleUpTarget.Hd));
        Assert.Equal((2560, 3840), ScaleUp.TargetSize(2000, 3000, ScaleUpTarget.FourK));
        Assert.Equal((7680, 5120), ScaleUp.TargetSize(6000, 4000, ScaleUpTarget.EightK));
    }

    [Fact]
    public void A_photo_already_that_large_is_not_scaled()
    {
        Assert.Null(ScaleUp.TargetSize(4000, 3000, ScaleUpTarget.FourK));
        Assert.Null(ScaleUp.TargetSize(1920, 1080, ScaleUpTarget.Hd));
        Assert.Null(ScaleUp.TargetSize(1000, 750, ScaleUpTarget.None));
    }

    [Fact]
    public void Bands_keep_the_4x_picture_small_for_8k()
    {
        // A 4000 px wide photo is 16000 px wide at 4×: each band of it stays near 40 million pixels.
        var rows = ScaleUp.BandRows(4000);
        Assert.InRange(16L * 4000 * (rows + 32), 1, 40_000_000);
        var bands = ScaleUp.Bands(4000, 2667);
        Assert.Equal(0, bands[0].Start);
        Assert.Equal(2667, bands[^1].Start + bands[^1].Rows);
    }

    [Theory]
    [InlineData(300, 200, 640, 427)]   // a little over 2×
    [InlineData(120, 90, 1920, 1440)]  // 16×: the 4× result is scaled up further
    [InlineData(500, 333, 600, 400)]   // just above the photo's size
    public void Bands_join_without_seams(int width, int height, int targetWidth, int targetHeight)
    {
        var photo = Gradient(width, height);
        var whole = ScaleUp.Apply(photo, width, height, targetWidth, targetHeight, Plain4x, bandRows: 10_000);
        var banded = ScaleUp.Apply(photo, width, height, targetWidth, targetHeight, Plain4x, bandRows: 37);
        Assert.Equal(whole.Length, banded.Length);
        var worst = 0;
        for (var i = 0; i < whole.Length; i++)
            worst = Math.Max(worst, Math.Abs(whole[i] - banded[i]));
        Assert.True(worst <= 2, $"bands differ by up to {worst} levels");
    }

    [Fact]
    public void The_result_looks_like_the_photo()
    {
        const int W = 200, H = 150;
        var photo = Gradient(W, H);
        var big = ScaleUp.Apply(photo, W, H, 1920, 1440, Plain4x, bandRows: 50);
        // Back at the photo's size it matches the photo (but for the fine checker, which averages out).
        var small = ImageMath.Resize(big, 1920, 1440, W, H, ImageMath.Resampler.Bicubic);
        double diff = 0;
        for (var i = 0; i < small.Length; i += 4)
            diff += Math.Abs(small[i] - photo[i]) + Math.Abs(small[i + 1] - photo[i + 1]);
        Assert.True(diff / (W * H * 2) < 3, $"mean difference {diff / (W * H * 2):F1}");
    }

    [Fact]
    public void Transparency_is_kept()
    {
        var photo = Gradient(64, 48, alpha: 0);
        var big = ScaleUp.Apply(photo, 64, 48, 1920, 1440, Plain4x);
        Assert.All(Enumerable.Range(0, 100), i => Assert.Equal(0, big[i * 4 + 3]));
    }

    [Fact]
    public void Progress_runs_once_from_start_to_end()
    {
        var reports = new List<double>();
        byte[] Counting(byte[] bgra, int width, int height, IProgress<double>? progress, CancellationToken token)
        {
            progress?.Report(0.5);
            progress?.Report(1);
            return Plain4x(bgra, width, height, progress, token);
        }
        ScaleUp.Apply(Gradient(100, 100), 100, 100, 1920, 1920, Counting, new InlineProgress(reports.Add), bandRows: 25);
        Assert.Equal(reports.OrderBy(r => r), reports);
        Assert.Equal(1, reports[^1]);
    }

    [UpscaleModelFact]
    public void Bands_join_without_seams_with_the_real_model()
    {
        using var upscaler = Upscaler.Load(UpscaleModel.ModelPath(UpscaleModelFactAttribute.Folder!, UpscaleQuality.Fast), processorOnly: true);
        const int W = 120, H = 90;
        var photo = Gradient(W, H);
        byte[] Model(byte[] bgra, int width, int height, IProgress<double>? p, CancellationToken token) =>
            upscaler.Upscale(bgra, width, height, p, token);
        var whole = ScaleUp.Apply(photo, W, H, 640, 480, Model, bandRows: 10_000);
        var banded = ScaleUp.Apply(photo, W, H, 640, 480, Model, bandRows: 32);
        // Rows near each band's edge are drawn from a slightly different tile, so allow small differences only.
        var worst = 0.0;
        for (var y = 0; y < 480; y++)
        {
            double row = 0;
            for (var i = y * 640 * 4; i < (y + 1) * 640 * 4; i++)
                row += Math.Abs(whole[i] - banded[i]);
            worst = Math.Max(worst, row / (640 * 3));
        }
        Assert.True(worst < 3, $"a row differs by {worst:F1} levels on average");
    }

    private sealed class InlineProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }

    // A made-up photo with detail at every size, like leaves or hair: random values at each scale, smoothed.
    private static byte[] Textured(int width, int height, int seed = 1)
    {
        var random = new Random(seed);
        var value = new double[width * height];
        for (var cell = 1; cell <= 32; cell *= 2)
        {
            var (cw, ch) = (width / cell + 2, height / cell + 2);
            var grid = new double[cw * ch];
            for (var i = 0; i < grid.Length; i++)
                grid[i] = random.NextDouble() * 48 / Math.Sqrt(cell);
            for (var y = 0; y < height; y++)
                for (var x = 0; x < width; x++)
                {
                    var (gx, gy) = ((double)x / cell, (double)y / cell);
                    var (x0, y0) = ((int)gx, (int)gy);
                    var (fx, fy) = (gx - x0, gy - y0);
                    value[y * width + x] += (grid[y0 * cw + x0] * (1 - fx) + grid[y0 * cw + x0 + 1] * fx) * (1 - fy)
                                           + (grid[(y0 + 1) * cw + x0] * (1 - fx) + grid[(y0 + 1) * cw + x0 + 1] * fx) * fy;
                }
        }
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < value.Length; i++)
        {
            var v = (byte)Math.Clamp(value[i] + 56, 0, 255);
            (pixels[i * 4], pixels[i * 4 + 1], pixels[i * 4 + 2], pixels[i * 4 + 3]) = (v, v, v, 255);
        }
        return pixels;
    }

    [Fact]
    public void A_sharp_photo_is_scaled_up_with_the_photo_model()
    {
        var sharp = Textured(320, 240);
        var (detail, blockiness) = ScaleUp.Roughness(sharp, 320, 240);
        Assert.InRange(detail, 0.58, 2);
        Assert.InRange(blockiness, 0, 1.3);
        Assert.False(ScaleUp.NeedsCleanup(sharp, 320, 240));
    }

    [Fact]
    public void A_photo_enlarged_from_a_smaller_copy_needs_cleaning_up()
    {
        var small = ImageMath.Resize(Textured(320, 240), 320, 240, 160, 120, ImageMath.Resampler.Lanczos3);
        var blurry = ImageMath.Resize(small, 160, 120, 320, 240, ImageMath.Resampler.Lanczos3);
        Assert.True(ScaleUp.Roughness(blurry, 320, 240).Detail < 0.58);
        Assert.True(ScaleUp.NeedsCleanup(blurry, 320, 240));
    }

    [Fact]
    public void Strong_JPEG_blocks_are_found_wherever_the_grid_is()
    {
        // Each 8 × 8 block a little lighter or darker as a whole, as heavy JPEG compression leaves it, with the
        // grid moved by 3 pixels as a crop would.
        var (width, height) = (320, 240);
        var small = ImageMath.Resize(Textured(width, height, seed: 2), width, height, width * 3 / 4, height * 3 / 4, ImageMath.Resampler.Lanczos3);
        var soft = ImageMath.Resize(small, width * 3 / 4, height * 3 / 4, width, height, ImageMath.Resampler.Lanczos3);
        var blocky = (byte[])soft.Clone();
        var random = new Random(3);
        for (var by = -3; by < height; by += 8)
            for (var bx = -3; bx < width; bx += 8)
            {
                var shift = random.Next(-12, 13);
                for (var y = Math.Max(0, by); y < Math.Min(height, by + 8); y++)
                    for (var x = Math.Max(0, bx); x < Math.Min(width, bx + 8); x++)
                        for (var c = 0; c < 3; c++)
                            blocky[(y * width + x) * 4 + c] = (byte)Math.Clamp(blocky[(y * width + x) * 4 + c] + shift, 0, 255);
            }
        Assert.True(ScaleUp.Roughness(soft, width, height).Blockiness < 1.3);
        Assert.True(ScaleUp.Roughness(blocky, width, height).Blockiness > 1.3);
        Assert.True(ScaleUp.NeedsCleanup(blocky, width, height));
    }

    [Fact]
    public void A_tiny_picture_is_not_judged()
    {
        Assert.False(ScaleUp.NeedsCleanup(new byte[10 * 10 * 4], 10, 10));
    }
}
