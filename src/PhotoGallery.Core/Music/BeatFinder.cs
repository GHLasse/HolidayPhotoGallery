using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace PhotoGallery.Core.Music;

/// <summary>
/// Finds the beats and bar starts of a song with the Beat This! model (<see cref="BeatModel"/>). The song is cut into
/// pieces of 1,500 frames (30 s) that overlap a little, as the model's authors do, and the answers are joined; then
/// the simple "minimal" post-processing of Beat This! picks the peaks: the strongest frame within 70 ms with more than
/// even odds, neighbours merged, bar starts moved onto the nearest beat.
/// </summary>
public sealed class BeatFinder : IDisposable
{
    public const int FramesPerSecond = 50, ChunkSize = 1500, Border = 6;

    private readonly InferenceSession _session;
    private readonly string _input;

    private BeatFinder(InferenceSession session)
    {
        _session = session;
        _input = session.InputMetadata.Keys.First();
    }

    /// <summary>Opens the model on the processor (it is small enough to be quick there, and it runs quietly in the background).</summary>
    public static BeatFinder Load(string modelPath, int threads)
    {
        using var options = new SessionOptions();
        ModelThreads.ApplyForBackground(options, Math.Max(1, threads));
        return new BeatFinder(new InferenceSession(modelPath, options));
    }

    /// <summary>The beats of a mono signal at 22,050 Hz (-1 to 1). Returns false in <paramref name="grid"/> terms: an empty grid when there is none.</summary>
    public BeatGrid Analyze(ReadOnlySpan<float> samples, CancellationToken cancel = default)
    {
        var frames = LogMelSpectrogram.Compute(samples);
        var (beat, downbeat) = Predict(frames, cancel);
        return Postprocess(beat, downbeat);
    }

    private (float[] Beat, float[] Downbeat) Predict(float[][] spect, CancellationToken cancel)
    {
        var length = spect.Length;
        var beat = new float[length];
        var downbeat = new float[length];
        Array.Fill(beat, -1000f);
        Array.Fill(downbeat, -1000f);
        if (length == 0)
            return (beat, downbeat);
        var starts = Starts(length);
        // keep_first: later pieces are written first, earlier ones overwrite them
        for (var i = starts.Count - 1; i >= 0; i--)
        {
            cancel.ThrowIfCancellationRequested();
            var start = starts[i];
            var from = Math.Max(start, 0);
            var to = Math.Min(start + ChunkSize, length);
            var left = Math.Max(0, -start);
            var right = Math.Max(0, Math.Min(Border, start + ChunkSize - length));
            var count = left + (to - from) + right;
            var input = new DenseTensor<float>([1, count, LogMelSpectrogram.Bands]);
            for (var t = from; t < to; t++)
                spect[t].AsSpan().CopyTo(input.Buffer.Span.Slice((left + t - from) * LogMelSpectrogram.Bands, LogMelSpectrogram.Bands));
            using var results = _session.Run([NamedOnnxValue.CreateFromTensor(_input, input)]);
            var outputs = results.ToList();
            var b = outputs[0].AsTensor<float>().ToArray();
            var d = outputs[1].AsTensor<float>().ToArray();
            // the piece's frames minus a border on each side go into the whole song's frames
            var skip = Border;
            var take = count - 2 * Border;
            var target = start + Border;
            for (var k = 0; k < take; k++)
            {
                var at = target + k;
                if (at < 0 || at >= length)
                    continue;
                beat[at] = b[skip + k];
                downbeat[at] = d[skip + k];
            }
        }
        return (beat, downbeat);
    }

    /// <summary>Where the pieces start (negative: the first is padded), like Beat This!'s own splitting.</summary>
    internal static List<int> Starts(int length)
    {
        var starts = new List<int>();
        for (var s = -Border; s < length - Border; s += ChunkSize - 2 * Border)
            starts.Add(s);
        if (starts.Count == 0)
            starts.Add(-Border);
        if (length > ChunkSize - 2 * Border)
            starts[^1] = length - (ChunkSize - Border); // the last piece ends where the song ends
        return starts;
    }

    /// <summary>Beat This!'s "minimal" post-processing of the framewise answers.</summary>
    internal static BeatGrid Postprocess(float[] beat, float[] downbeat)
    {
        var beats = Peaks(beat).Select(f => f / FramesPerSecond).ToArray();
        var bars = Peaks(downbeat).Select(f => f / FramesPerSecond).ToList();
        if (beats.Length > 0)
            bars = bars.Select(t => beats.MinBy(b => Math.Abs(b - t))).Distinct().ToList();
        return new BeatGrid(beats, bars);
    }

    private static List<double> Peaks(float[] logits)
    {
        var frames = new List<int>();
        for (var i = 0; i < logits.Length; i++)
        {
            if (logits[i] <= 0)
                continue;
            var isMax = true;
            for (var j = Math.Max(0, i - 3); j <= Math.Min(logits.Length - 1, i + 3) && isMax; j++)
                isMax = logits[j] <= logits[i];
            if (isMax)
                frames.Add(i);
        }
        // peaks on neighbouring frames become one, at their average
        var result = new List<double>();
        if (frames.Count == 0)
            return result;
        double p = frames[0];
        var c = 1;
        for (var i = 1; i < frames.Count; i++)
        {
            if (frames[i] - p <= 1)
            {
                c++;
                p += (frames[i] - p) / c;
            }
            else
            {
                result.Add(p);
                p = frames[i];
                c = 1;
            }
        }
        result.Add(p);
        return result;
    }

    public void Dispose() => _session.Dispose();
}
