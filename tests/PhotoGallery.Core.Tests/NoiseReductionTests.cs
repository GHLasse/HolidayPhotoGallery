using PhotoGallery.Core.Editing;

namespace PhotoGallery.Core.Tests;

/// <summary>
/// A test that needs the downloaded noise reduction model (about 77 MB; CI downloads it on Linux); the folder is given
/// in PHOTOGALLERY_DENOISE_MODEL.
/// </summary>
public sealed class DenoiseModelFactAttribute : FactAttribute
{
    public static string? Folder => Environment.GetEnvironmentVariable("PHOTOGALLERY_DENOISE_MODEL");

    public DenoiseModelFactAttribute()
    {
        if (Folder is null || !DenoiseModel.IsInstalled(Folder))
            Skip = "The noise reduction model is not downloaded (set PHOTOGALLERY_DENOISE_MODEL to its folder).";
    }
}

public sealed class NoiseReductionTests
{
    // A soft scene: gradients and a few hard edges (a dark window frame), like a dim room.
    private static byte[] Scene(int width, int height)
    {
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var o = (y * width + x) * 4;
                var frame = (x % 97 < 6 || y % 83 < 6) ? 0.35 : 1.0;
                pixels[o] = (byte)((60 + x * 80 / width) * frame);
                pixels[o + 1] = (byte)((70 + y * 90 / height) * frame);
                pixels[o + 2] = (byte)((110 + (x + y) * 60 / (width + height)) * frame);
                pixels[o + 3] = 255;
            }
        }
        return pixels;
    }

    // Grain like a high ISO shot: Gaussian, a bit different in each colour.
    private static byte[] WithGrain(byte[] clean, double sigma, int seed = 7)
    {
        var random = new Random(seed);
        var noisy = (byte[])clean.Clone();
        for (var i = 0; i < noisy.Length; i++)
        {
            if (i % 4 == 3)
                continue;
            var g = Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());
            noisy[i] = (byte)Math.Clamp(Math.Round(clean[i] + g * sigma), 0, 255);
        }
        return noisy;
    }

    private static double Error(byte[] a, byte[] b)
    {
        double sum = 0;
        var n = 0;
        for (var i = 0; i < a.Length; i++)
        {
            if (i % 4 == 3)
                continue;
            var d = a[i] - b[i];
            sum += d * d;
            n++;
        }
        return Math.Sqrt(sum / n);
    }

    [Fact]
    public void Counts_the_tiles_a_picture_takes()
    {
        Assert.Equal(1, Denoiser.TileCount(100, 50));
        Assert.Equal(1, Denoiser.TileCount(224, 224));
        Assert.Equal(2, Denoiser.TileCount(225, 448));
        Assert.Equal(21 * 14, Denoiser.TileCount(4000, 2600));
    }

    [Theory]
    [InlineData(100)]
    [InlineData(256)]
    [InlineData(257)]
    [InlineData(700)]
    [InlineData(2048)]
    [InlineData(1801)]
    [InlineData(8064)]
    public void Tiles_lie_inside_the_photo_and_overlap_enough(int length)
    {
        var starts = Denoiser.TileStarts(length);
        Assert.Equal(0, starts[0]);
        if (length <= Denoiser.Tile)
        {
            Assert.Single(starts);
            return;
        }
        // The last tile ends exactly at the far edge, so no tile holds repeated or mirrored pixels.
        Assert.Equal(length - Denoiser.Tile, starts[^1]);
        for (var i = 1; i < starts.Length; i++)
            Assert.InRange(starts[i - 1] + Denoiser.Tile - starts[i], Denoiser.MinOverlap, Denoiser.Tile - 1);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(300)]
    [InlineData(700)]
    [InlineData(1801)]
    public void Tile_weights_add_up_to_one_everywhere(int length)
    {
        var starts = Denoiser.TileStarts(length);
        var total = new double[length];
        for (var i = 0; i < starts.Length; i++)
        {
            var weights = Denoiser.TileWeights(starts, i, length);
            for (var d = 0; d < weights.Length; d++)
            {
                total[starts[i] + d] += weights[d];
                // Next to a neighbour, a tile's own edge is never used.
                if ((i > 0 && d < Denoiser.Margin) || (i < starts.Length - 1 && d >= weights.Length - Denoiser.Margin))
                    Assert.Equal(0f, weights[d]);
            }
        }
        Assert.All(total, t => Assert.Equal(1.0, t, 4));
    }

    [Fact]
    public void Positions_past_the_edge_are_mirrored_back()
    {
        Assert.Equal([2, 1, 0, 1, 2, 3, 4, 3, 2], Enumerable.Range(-2, 9).Select(p => Denoiser.Mirror(p, 5)));
        Assert.Equal(0, Denoiser.Mirror(7, 1));
        Assert.Equal(1, Denoiser.Mirror(9, 2));
    }

    [Fact]
    public void Strength_zero_leaves_the_picture_alone()
    {
        var noisy = WithGrain(Scene(40, 30), 20);
        var picture = (byte[])noisy.Clone();
        NoiseReduction.Apply(picture, noisy, Scene(40, 30), 0);
        Assert.Equal(noisy, picture);
    }

    [Fact]
    public void Full_strength_gives_the_clean_picture_and_half_strength_half_the_grain()
    {
        var clean = Scene(40, 30);
        var noisy = WithGrain(clean, 20);

        var full = (byte[])noisy.Clone();
        NoiseReduction.Apply(full, noisy, clean, 100);
        Assert.Equal(clean, full);

        var half = (byte[])noisy.Clone();
        NoiseReduction.Apply(half, noisy, clean, 50);
        Assert.InRange(Error(half, clean), Error(noisy, clean) * 0.45, Error(noisy, clean) * 0.55);
        Assert.All(Enumerable.Range(0, half.Length / 4), p => Assert.Equal(255, half[p * 4 + 3]));
    }

    [Fact]
    public void The_grain_is_taken_from_a_picture_with_other_changes_too()
    {
        // The preview with a retouch stroke: the grain layer still comes off where nothing else changed.
        var clean = Scene(40, 30);
        var noisy = WithGrain(clean, 15);
        var picture = (byte[])noisy.Clone();
        for (var i = 0; i < 40 * 4; i += 4)
            picture[i] = picture[i + 1] = picture[i + 2] = 200; // first row painted over
        NoiseReduction.Apply(picture, noisy, clean, 100);
        Assert.Equal(clean.AsSpan(40 * 4).ToArray(), picture.AsSpan(40 * 4).ToArray());
    }

    [Fact]
    public void Pictures_of_other_sizes_are_refused()
    {
        Assert.Throws<ArgumentException>(() => NoiseReduction.Apply(new byte[16], new byte[16], new byte[8], 50));
    }

    // The tiles put back together must give what the model would give on the whole photo at once. A tiny stand-in
    // model (a 3 x 3 blur, TestData/blur3x3.onnx) shows that without the real one: away from the tile edges each pixel
    // sees the same neighbours either way, and at the photo's edges the tiles end where the photo ends.
    [Theory]
    [InlineData(700, 300)] // several tiles each way, flush with the edges
    [InlineData(200, 150)] // smaller than a tile: one tile, filled up past the photo with it mirrored
    [InlineData(260, 1)]   // a single row
    public void Tiles_join_up_to_the_whole_picture(int width, int height)
    {
        var random = new Random(3);
        var picture = new byte[width * height * 4];
        random.NextBytes(picture);
        using var denoiser = Denoiser.Load(Path.Combine(AppContext.BaseDirectory, "TestData", "blur3x3.onnx"), processorOnly: true);
        var result = denoiser.Denoise(picture, width, height);

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                for (var c = 0; c < 3; c++)
                {
                    double sum = 0;
                    for (var dy = -1; dy <= 1; dy++)
                        for (var dx = -1; dx <= 1; dx++)
                        {
                            var (yy, xx) = (y + dy, x + dx);
                            if (yy < 0 || xx < 0)
                                continue; // the model pads with black before the photo's first row and column
                            // Past the far edge: a side shorter than a tile is mirrored, a longer one ends with a tile.
                            if (height <= Denoiser.Tile)
                                yy = Denoiser.Mirror(yy, height);
                            if (width <= Denoiser.Tile)
                                xx = Denoiser.Mirror(xx, width);
                            if (yy >= height || xx >= width)
                                continue;
                            sum += picture[(yy * width + xx) * 4 + c];
                        }
                    var expected = Math.Round(sum / 9);
                    var o = (y * width + x) * 4;
                    Assert.True(Math.Abs(result[o + c] - expected) <= 1, $"Pixel {x},{y} channel {c}: {result[o + c]}, expected {expected}.");
                }
                Assert.Equal(picture[(y * width + x) * 4 + 3], result[(y * width + x) * 4 + 3]);
            }
        }
    }

    [DenoiseModelFact]
    public void Removes_grain_and_keeps_the_picture_and_its_edges()
    {
        // Not a multiple of the tile, so the edge tiles and their repeated borders are tested too.
        const int width = 300, height = 190;
        var clean = Scene(width, height);
        var noisy = WithGrain(clean, 18);

        using var denoiser = Denoiser.Load(DenoiseModel.ModelPath(DenoiseModelFactAttribute.Folder!), processorOnly: true);
        var reports = new List<double>();
        var result = denoiser.Denoise(noisy, width, height, new SyncProgress(reports.Add));

        Assert.Equal(noisy.Length, result.Length);
        Assert.Equal(1.0, reports[^1], 3);
        var before = Error(noisy, clean);
        var after = Error(result, clean);
        Assert.True(after < before * 0.5, $"The grain should mostly go: error {before:F1} before, {after:F1} after.");
        Assert.All(Enumerable.Range(0, result.Length / 4), p => Assert.Equal(255, result[p * 4 + 3]));
    }

    // A dim plain wall with a dark head in the middle, like Lasse's portrait: grain shows most on the flat wall.
    private static byte[] Wall(int width, int height)
    {
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var o = (y * width + x) * 4;
                var (dx, dy) = ((x - width / 2.0) / (width * 0.18), (y - height * 0.45) / (height * 0.3));
                var head = dx * dx + dy * dy < 1 ? 0.3 : 1.0;
                pixels[o] = (byte)((120 + x * 30 / width) * head);
                pixels[o + 1] = (byte)((175 + y * 25 / height) * head);
                pixels[o + 2] = (byte)((190 + (x + y) * 20 / (width + height)) * head);
                pixels[o + 3] = 255;
            }
        }
        return pixels;
    }

    private static double Error(byte[] a, byte[] b, int width, int left, int top, int right, int bottom)
    {
        double sum = 0;
        var n = 0;
        for (var y = top; y < bottom; y++)
            for (var x = left; x < right; x++)
                for (var c = 0; c < 3; c++)
                {
                    var d = a[(y * width + x) * 4 + c] - b[(y * width + x) * 4 + c];
                    sum += d * d;
                    n++;
                }
        return Math.Sqrt(sum / n);
    }

    [DenoiseModelFact]
    public void Takes_the_grain_off_the_edges_as_well_as_the_middle_without_patches()
    {
        // 700 x 480: the last column of tiles and the last row each have only a thin strip of the photo, which is
        // where the grain stayed on Lasse's portrait (and along the top).
        const int width = 700, height = 480;
        var clean = Wall(width, height);
        var noisy = WithGrain(clean, 18);
        using var denoiser = Denoiser.Load(DenoiseModel.ModelPath(DenoiseModelFactAttribute.Folder!), processorOnly: true);
        var result = denoiser.Denoise(noisy, width, height);

        var middle = Error(result, clean, width, 230, 330, 470, 470);
        var bands = new (string Name, double Error)[]
        {
            ("top", Error(result, clean, width, 0, 0, width, 12)),
            ("bottom", Error(result, clean, width, 0, height - 32, width, height)),
            ("left", Error(result, clean, width, 0, 0, 12, height)),
            ("right", Error(result, clean, width, width - 28, 0, width, height)),
        };
        var noise = Error(noisy, clean);
        foreach (var (name, error) in bands)
            Assert.True(error <= middle * 1.6 + 1, $"The {name} edge keeps grain: error {error:F1} there, {middle:F1} in the middle, {noise:F1} before.");

        // No tile may come out tinted or brighter than its neighbours: the average change over each 32-pixel square
        // stays small (the grain itself averages out to well under a level there).
        double worst = 0;
        var at = (0, 0, 0);
        for (var by = 0; by + 32 <= height; by += 16)
            for (var bx = 0; bx + 32 <= width; bx += 16)
                for (var c = 0; c < 3; c++)
                {
                    double sum = 0;
                    for (var y = by; y < by + 32; y++)
                        for (var x = bx; x < bx + 32; x++)
                            sum += result[(y * width + x) * 4 + c] - clean[(y * width + x) * 4 + c];
                    var mean = Math.Abs(sum / (32 * 32));
                    if (mean > worst)
                        (worst, at) = (mean, (bx, by, c));
                }
        Assert.True(worst <= 4, $"A patch changed colour by {worst:F1} levels on average (square at {at.Item1},{at.Item2}, channel {at.Item3}).");
    }

    private sealed class SyncProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}

public sealed class GraphicsCardGuardTests
{
    [Fact]
    public void A_run_that_never_ended_is_remembered_and_a_finished_one_is_not()
    {
        var folder = Path.Combine(Path.GetTempPath(), "guard-" + Guid.NewGuid().ToString("N"));
        try
        {
            var guard = new GraphicsCardGuard(folder, "denoise");
            Assert.False(guard.EndedTheAppBefore);
            using (guard.Running())
                Assert.True(new GraphicsCardGuard(folder, "denoise").EndedTheAppBefore); // as the next start would see it
            Assert.False(guard.EndedTheAppBefore);

            _ = guard.Running(); // the app ends here, the mark stays
            Assert.True(new GraphicsCardGuard(folder, "denoise").EndedTheAppBefore);
            Assert.False(new GraphicsCardGuard(folder, "erase").EndedTheAppBefore);
            guard.Forget();
            Assert.False(guard.EndedTheAppBefore);
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
        }
    }
}
