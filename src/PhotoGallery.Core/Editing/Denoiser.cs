using System.Diagnostics;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace PhotoGallery.Core.Editing;

/// <summary>
/// Removes grain from a picture with the SCUNet model (see <see cref="DenoiseModel"/>), for night and indoor shots
/// (E-12). Like the upscaler, it runs on the graphics card through DirectML (any DirectX 12 card) and on the processor
/// when there is no such card, it fails, or the user asked for that. The picture is done in overlapping tiles, so any
/// size works and memory stays small. How much of the result is used is up to <see cref="NoiseReduction.Apply"/>.
/// </summary>
public sealed class Denoiser : IDisposable
{
    /// <summary>The tile the model sees; a multiple of 64, so every level of the network divides it evenly.</summary>
    public const int Tile = 256;

    /// <summary>
    /// Neighbouring tiles share at least this many pixels. The model's answer near a tile's edge is a little off and
    /// it can drift in brightness or colour from tile to tile, so the shared part is cross-faded (see
    /// <see cref="TileWeights"/>) instead of being cut, which left seams and tinted squares on plain walls.
    /// </summary>
    public const int MinOverlap = 64;

    /// <summary>Pixels at a tile's edge inside the photo that are never used: the model has nothing to see past them.</summary>
    public const int Margin = 8;

    private const int Step = Tile - MinOverlap; // at most this many pixels between two tiles

    private readonly string _modelPath;
    private InferenceSession _session;
    private readonly string _input;
    private bool _checkedCard; // the graphics card's result was compared with the processor's

    private Denoiser(string modelPath, InferenceSession session, bool onGraphicsCard)
    {
        _modelPath = modelPath;
        _session = session;
        _input = session.InputMetadata.Keys.First();
        OnGraphicsCard = onGraphicsCard;
    }

    /// <summary>True while it runs on the graphics card, false on the processor.</summary>
    public bool OnGraphicsCard { get; private set; }

    /// <summary>Loads the model; on the graphics card unless <paramref name="processorOnly"/> or that fails.</summary>
    public static Denoiser Load(string modelPath, bool processorOnly = false)
    {
        if (!processorOnly)
        {
            try
            {
                return new Denoiser(modelPath, NewSession(modelPath, onGraphicsCard: true), true);
            }
            catch (Exception ex) when (ex is OnnxRuntimeException or EntryPointNotFoundException or DllNotFoundException)
            {
                // No DirectML here (or no card that can run it): the processor does the work.
            }
        }
        return new Denoiser(modelPath, NewSession(modelPath, onGraphicsCard: false), false);
    }

    private static InferenceSession NewSession(string modelPath, bool onGraphicsCard)
    {
        using var options = new SessionOptions { LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR };
        if (onGraphicsCard)
        {
            // DirectML needs these two.
            options.EnableMemoryPattern = false;
            options.ExecutionMode = ExecutionMode.ORT_SEQUENTIAL;
            // The model takes any size; DirectML works best (and most reliably) on a graph with fixed sizes, and the
            // app only ever gives it one tile at a time.
            options.AddFreeDimensionOverrideByName("batch", 1);
            options.AddFreeDimensionOverrideByName("height", Tile);
            options.AddFreeDimensionOverrideByName("width", Tile);
            options.AppendExecutionProvider_DML(0);
        }
        else
        {
            // Leave a core free so the app stays responsive.
            ModelThreads.Apply(options, ModelThreads.ForUser);
        }
        return new InferenceSession(modelPath, options);
    }

    /// <summary>How many tiles a picture of this size takes.</summary>
    public static int TileCount(int width, int height) => TileStarts(width).Length * TileStarts(height).Length;

    /// <summary>
    /// Where the tiles start along one side of the photo. They lie inside the photo, the last one flush with its far
    /// edge, and are spread evenly so neighbours share at least <see cref="MinOverlap"/> pixels. Tiles used to run
    /// on past the edge, filled with the edge pixels repeated: the last row and column of tiles then held a thin
    /// strip of the photo and a lot of stripes, and the model left the grain on that strip (Lasse's portrait).
    /// A side shorter than a tile gets one tile at 0, filled up with the photo mirrored.
    /// </summary>
    public static int[] TileStarts(int length)
    {
        if (length <= Tile)
            return [0];
        var count = (length - Tile + Step - 1) / Step + 1;
        var starts = new int[count];
        for (var i = 0; i < count; i++)
            starts[i] = (int)Math.Round((double)i * (length - Tile) / (count - 1));
        return starts;
    }

    /// <summary>
    /// How much each pixel along one side of tile <paramref name="index"/> counts where it overlaps its neighbours:
    /// nothing in the <see cref="Margin"/> next to a neighbour, then rising evenly to full across the shared part,
    /// so where two tiles overlap their weights add up to one. A side at the photo's edge has no neighbour and counts
    /// fully up to the edge.
    /// </summary>
    public static float[] TileWeights(int[] starts, int index, int length)
    {
        var size = Math.Min(Tile, length);
        var weights = new float[size];
        var before = index > 0 ? starts[index - 1] + Tile - starts[index] : 0;              // shared with the previous tile
        var after = index < starts.Length - 1 ? starts[index] + Tile - starts[index + 1] : 0; // and with the next
        for (var d = 0; d < size; d++)
        {
            var w = 1f;
            if (before > 0)
                w = Math.Min(w, Ramp(d, before));
            if (after > 0)
                w = Math.Min(w, Ramp(size - 1 - d, after));
            weights[d] = w;
        }
        return weights;
    }

    private static float Ramp(int fromEdge, int shared) =>
        Math.Clamp((fromEdge - Margin + 0.5f) / (shared - 2 * Margin), 0f, 1f);

    /// <summary>How long one tile takes here, measured on a second run (the first one sets the card up).</summary>
    public TimeSpan TimeTile()
    {
        var tile = new DenseTensor<float>([1, 3, Tile, Tile]);
        RunSafely(tile);
        var watch = Stopwatch.StartNew();
        RunSafely(tile);
        return watch.Elapsed;
    }

    /// <summary>The picture (8-bit BGRA) without its grain, the same size. Progress is a fraction from 0 to 1.</summary>
    public byte[] Denoise(byte[] bgra, int width, int height, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        var input = new DenseTensor<float>([1, 3, Tile, Tile]);
        var buffer = input.Buffer.Span;
        const int plane = Tile * Tile;
        var (rows, columns) = (TileStarts(height), TileStarts(width));
        var (count, done) = (rows.Length * columns.Length, 0);

        // Once, before the first photo: does the graphics card give what the processor gives?
        if (OnGraphicsCard && !_checkedCard)
        {
            var (checkTop, checkLeft) = ModelTileCheck.MostDetailed(bgra, width, height, Step);
            Fill(buffer, bgra, width, height, Math.Min(checkTop, rows[^1]), Math.Min(checkLeft, columns[^1]));
            CheckGraphicsCard(input);
        }

        // The tiles' answers are added up, each weighted, and divided by the weights. Only one row of tiles is held
        // at a time (a band Tile pixels high), so a 48 MP photo doesn't need gigabytes: rows above the next row of
        // tiles are finished and written out, and the band moves down.
        var result = new byte[bgra.Length];
        var keepHeight = Math.Min(Tile, height);
        var keepWidth = Math.Min(Tile, width);
        var sum = new float[keepHeight * width * 3];
        var total = new float[keepHeight * width];
        for (var r = 0; r < rows.Length; r++)
        {
            var top = rows[r];
            var rowWeights = TileWeights(rows, r, height);
            for (var c = 0; c < columns.Length; c++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var left = columns[c];
                var columnWeights = TileWeights(columns, c, width);
                Fill(buffer, bgra, width, height, top, left);
                var output = RunSafely(input);
                for (var y = 0; y < keepHeight; y++)
                {
                    var wy = rowWeights[y];
                    if (wy <= 0)
                        continue;
                    for (var x = 0; x < keepWidth; x++)
                    {
                        var w = wy * columnWeights[x];
                        if (w <= 0)
                            continue;
                        var from = y * Tile + x;
                        var to = y * width + left + x;
                        sum[to * 3] += w * output[2 * plane + from];
                        sum[to * 3 + 1] += w * output[plane + from];
                        sum[to * 3 + 2] += w * output[from];
                        total[to] += w;
                    }
                }
                progress?.Report((double)++done / count);
            }

            var finished = r < rows.Length - 1 ? rows[r + 1] - top : keepHeight;
            for (var y = 0; y < finished; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    var b = y * width + x;
                    var p = ((top + y) * width + x) * 4;
                    var w = total[b] > 0 ? total[b] : 1;
                    result[p] = ToByte(sum[b * 3] / w);
                    result[p + 1] = ToByte(sum[b * 3 + 1] / w);
                    result[p + 2] = ToByte(sum[b * 3 + 2] / w);
                    result[p + 3] = bgra[p + 3];
                }
            }
            // Move the rows still shared with the next row of tiles to the top of the band; clear the rest.
            var kept = keepHeight - finished;
            Array.Copy(sum, finished * width * 3, sum, 0, kept * width * 3);
            Array.Clear(sum, kept * width * 3, finished * width * 3);
            Array.Copy(total, finished * width, total, 0, kept * width);
            Array.Clear(total, kept * width, finished * width);
        }
        return result;
    }

    // The tile starting at (top, left). Tiles lie inside the photo; only a photo smaller than a tile leaves room,
    // which is filled with the photo mirrored, so the model sees grain there like everywhere else.
    private static void Fill(Span<float> buffer, byte[] bgra, int width, int height, int top, int left)
    {
        const int plane = Tile * Tile;
        for (var y = 0; y < Tile; y++)
        {
            var row = Mirror(top + y, height) * width;
            for (var x = 0; x < Tile; x++)
            {
                var i = (row + Mirror(left + x, width)) * 4;
                var o = y * Tile + x;
                buffer[o] = bgra[i + 2] / 255f;
                buffer[plane + o] = bgra[i + 1] / 255f;
                buffer[2 * plane + o] = bgra[i] / 255f;
            }
        }
    }

    /// <summary>A position past the end of a side of <paramref name="length"/> pixels, mirrored back into it (the edge pixel isn't doubled).</summary>
    public static int Mirror(int position, int length)
    {
        if (length == 1)
            return 0;
        var period = 2 * (length - 1);
        var p = position % period;
        if (p < 0)
            p += period;
        return p < length ? p : period - p;
    }

    private void CheckGraphicsCard(DenseTensor<float> input)
    {
        _checkedCard = true;
        float[] onCard;
        try
        {
            onCard = Run(input);
        }
        catch (OnnxRuntimeException)
        {
            UseProcessor();
            return;
        }
        using var processor = NewSession(_modelPath, onGraphicsCard: false);
        var onProcessor = Run(processor, input);
        if (!ModelTileCheck.Agrees(input.Buffer.Span, onCard, onProcessor))
            UseProcessor();
    }

    private void UseProcessor()
    {
        var session = NewSession(_modelPath, onGraphicsCard: false);
        _session.Dispose();
        _session = session;
        OnGraphicsCard = false;
    }

    private static byte ToByte(float value) => (byte)Math.Clamp(MathF.Round(value * 255f), 0f, 255f);

    // A graphics card can fail mid-way (an old driver, out of memory); the processor then takes over.
    private float[] RunSafely(DenseTensor<float> input)
    {
        try
        {
            var output = Run(input);
            // A tile that can't be right is done again on the processor, and so is the rest.
            if (!OnGraphicsCard || ModelTileCheck.LooksSane(input.Buffer.Span, output))
                return output;
        }
        catch (OnnxRuntimeException) when (OnGraphicsCard)
        {
        }
        UseProcessor();
        return Run(input);
    }

    private float[] Run(DenseTensor<float> input) => Run(_session, input);

    private float[] Run(InferenceSession session, DenseTensor<float> input)
    {
        using var results = session.Run([NamedOnnxValue.CreateFromTensor(_input, input)]);
        return results[0].AsTensor<float>() is DenseTensor<float> dense ? dense.Buffer.ToArray() : results[0].AsTensor<float>().ToArray();
    }

    public void Dispose() => _session.Dispose();
}
