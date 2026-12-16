using System.Numerics;

namespace PhotoGallery.Core.Music;

/// <summary>
/// The sound picture the mood model (CLAP, music audio half) reads: mono 48,000 Hz, a window of 10 s (480,000
/// samples, shorter songs repeated and padded with zeros), frames of 1,024 samples every 480 (1,001 frames, centred,
/// reflect padding), 64 mel bands from 50 to 14,000 Hz (Slaney scale and norm), power 2, then 10 x log10 (floor 1e-10).
/// Same numbers as transformers' <c>ClapFeatureExtractor</c> without fusion.
/// </summary>
public static class ClapMel
{
    public const int SampleRate = 48000, FftSize = 1024, Hop = 480, Bands = 64, WindowSamples = 10 * SampleRate;
    public const double LowHz = 50, HighHz = 14000;
    public const int Bins = FftSize / 2 + 1, Frames = WindowSamples / Hop + 1;

    private static readonly Lazy<float[][]> s_filters = new(BuildFilters);
    private static readonly Lazy<double[]> s_window = new(() =>
    {
        var w = new double[FftSize];
        for (var i = 0; i < FftSize; i++)
            w[i] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / FftSize);
        return w;
    });

    /// <summary>Exactly one window of samples: longer is cut, shorter is repeated to fill it (then zeros).</summary>
    public static float[] FitWindow(ReadOnlySpan<float> samples)
    {
        var window = new float[WindowSamples];
        if (samples.Length == 0)
            return window;
        if (samples.Length >= WindowSamples)
            samples[..WindowSamples].CopyTo(window);
        else
            for (var at = 0; at < WindowSamples; at += samples.Length)
                samples[..Math.Min(samples.Length, WindowSamples - at)].CopyTo(window.AsSpan(at));
        return window;
    }

    /// <summary>
    /// Where to take windows of a song of this many samples: up to <paramref name="count"/> spread evenly, skipping the
    /// first and last tenth (intros and fade-outs say little about the mood). A short song gives one window at 0.
    /// </summary>
    public static IReadOnlyList<int> WindowStarts(int samples, int count = 4)
    {
        if (samples <= WindowSamples)
            return [0];
        var from = (int)(samples * 0.1);
        var to = (int)(samples * 0.9) - WindowSamples;
        if (to <= from)
            return [Math.Max(0, (samples - WindowSamples) / 2)];
        var n = Math.Min(count, Math.Max(1, (to - from) / WindowSamples + 1));
        var starts = new List<int>(n);
        for (var i = 0; i < n; i++)
            starts.Add(n == 1 ? (from + to) / 2 : from + (int)((long)(to - from) * i / (n - 1)));
        return starts;
    }

    /// <summary>The frames (<see cref="Frames"/> x <see cref="Bands"/>, in dB) of one window of exactly <see cref="WindowSamples"/> samples.</summary>
    public static float[][] Compute(ReadOnlySpan<float> window)
    {
        if (window.Length != WindowSamples)
            throw new ArgumentException($"A CLAP window has {WindowSamples} samples.", nameof(window));
        var frames = new float[Frames][];
        var w = s_window.Value;
        var filters = s_filters.Value;
        var buffer = new Complex[FftSize];
        var power = new double[Bins];
        for (var f = 0; f < frames.Length; f++)
        {
            var start = f * Hop - FftSize / 2;
            for (var i = 0; i < FftSize; i++)
                buffer[i] = new Complex(At(window, start + i) * w[i], 0);
            Fft(buffer);
            for (var k = 0; k < Bins; k++)
            {
                var m = buffer[k].Magnitude;
                power[k] = m * m;
            }
            var row = new float[Bands];
            for (var b = 0; b < Bands; b++)
            {
                var filter = filters[b];
                double sum = 0;
                for (var k = 0; k < Bins; k++)
                    if (filter[k] != 0)
                        sum += power[k] * filter[k];
                row[b] = (float)(10 * Math.Log10(Math.Max(sum, 1e-10)));
            }
            frames[f] = row;
        }
        return frames;
    }

    private static double At(ReadOnlySpan<float> x, int i)
    {
        var n = x.Length;
        var period = 2 * (n - 1);
        i = ((i % period) + period) % period;
        return x[i < n ? i : period - i];
    }

    private static float[][] BuildFilters()
    {
        static double Mel(double hz) => hz < 1000 ? hz / (200.0 / 3) : 15 + Math.Log(hz / 1000) / (Math.Log(6.4) / 27);
        static double Hz(double mel) => mel < 15 ? mel * (200.0 / 3) : 1000 * Math.Exp((Math.Log(6.4) / 27) * (mel - 15));
        var points = new double[Bands + 2];
        var lo = Mel(LowHz);
        var hi = Mel(HighHz);
        for (var i = 0; i < points.Length; i++)
            points[i] = Hz(lo + (hi - lo) * i / (Bands + 1));
        var filters = new float[Bands][];
        for (var b = 0; b < Bands; b++)
        {
            var row = new float[Bins];
            var scale = 2.0 / (points[b + 2] - points[b]); // Slaney norm: equal area
            for (var k = 0; k < Bins; k++)
            {
                var freq = (double)SampleRate / 2 * k / (Bins - 1);
                var down = (freq - points[b]) / (points[b + 1] - points[b]);
                var up = (points[b + 2] - freq) / (points[b + 2] - points[b + 1]);
                row[k] = (float)(Math.Max(0, Math.Min(down, up)) * scale);
            }
            filters[b] = row;
        }
        return filters;
    }

    private static void Fft(Complex[] a)
    {
        var n = a.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            var bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1)
                j ^= bit;
            j ^= bit;
            if (i < j)
                (a[i], a[j]) = (a[j], a[i]);
        }
        for (var len = 2; len <= n; len <<= 1)
        {
            var angle = -2 * Math.PI / len;
            var wlen = new Complex(Math.Cos(angle), Math.Sin(angle));
            for (var i = 0; i < n; i += len)
            {
                var w = Complex.One;
                for (var j = 0; j < len / 2; j++)
                {
                    var u = a[i + j];
                    var v = a[i + j + len / 2] * w;
                    a[i + j] = u + v;
                    a[i + j + len / 2] = u - v;
                    w *= wlen;
                }
            }
        }
    }
}
