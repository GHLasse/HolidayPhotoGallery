using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace PhotoGallery.Core.Music;

/// <summary>Gives a song's fingerprint with the CLAP audio model (<see cref="ClapModel"/>): each window on its own, averaged, unit length.</summary>
public sealed class ClapFinder : IDisposable
{
    private readonly InferenceSession _session;

    private ClapFinder(InferenceSession session) => _session = session;

    public static ClapFinder Load(string modelPath, int threads)
    {
        using var options = new SessionOptions();
        ModelThreads.ApplyForBackground(options, Math.Max(1, threads));
        return new ClapFinder(new InferenceSession(modelPath, options));
    }

    /// <summary>The fingerprint of a mono 48 kHz signal (-1 to 1), or null when it is empty or silent.</summary>
    public float[]? Embed(ReadOnlySpan<float> samples, CancellationToken cancel = default)
    {
        float[]? sum = null;
        foreach (var window in ClapWindows.Cut(samples))
        {
            cancel.ThrowIfCancellationRequested();
            var input = new DenseTensor<float>(window, [1, window.Length]);
            using var results = _session.Run([NamedOnnxValue.CreateFromTensor("waveform", input)]);
            var vector = results.First().AsEnumerable<float>().ToArray();
            sum ??= new float[vector.Length];
            for (var i = 0; i < vector.Length; i++)
                sum[i] += vector[i];
        }
        if (sum is null || sum.All(v => float.IsNaN(v) || v == 0))
            return null;
        return MoodProfile.Normalise(sum);
    }

    public void Dispose() => _session.Dispose();
}
