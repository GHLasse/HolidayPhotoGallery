using System.Numerics;

namespace PhotoGallery.Core.Music;

/// <summary>
/// The sound picture the beat model reads (the one Beat This! was trained on): a mono signal at 22,050 Hz cut into
/// frames of 1,024 samples every 441 samples (50 frames a second), each turned into 128 mel bands between 30 and
/// 11,000 Hz (Slaney scale), then log(1 + 1000 x). Written to give the same numbers as torchaudio's
/// <c>MelSpectrogram</c> with <c>normalized="frame_length"</c>, <c>power=1</c> and centred frames (reflect padding).
/// </summary>
public static class LogMelSpectrogram
{
    public const int SampleRate = 22050, FftSize = 1024, Hop = 441, Bands = 128;
    public const double LowHz = 30, HighHz = 11000;
    public const int Bins = FftSize / 2 + 1;

    private static readonly Lazy<float[][]> s_filters = new(BuildFilters);
    private static readonly Lazy<double[]> s_window = new(() =>
    {
        var w = new double[FftSize];
        for (var i = 0; i < FftSize; i++)
            w[i] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / FftSize); // periodic Hann
        return w;
    });

    /// <summary>How many frames a signal of this many samples gives (frames are centred, so one more than whole hops).</summary>
    public static int FrameCount(int samples) => samples / Hop + 1;

    /// <summary>The frames of the signal (mono, 22,050 Hz, -1 to 1), each with <see cref="Bands"/> values.</summary>
    public static float[][] Compute(ReadOnlySpan<float> samples)
    {
        var frames = new float[FrameCount(samples.Length)][];
        var window = s_window.Value;
        var norm = 1 / Math.Sqrt(FftSize); // torchaudio's normalized="frame_length"
        var filters = s_filters.Value;
        var buffer = new Complex[FftSize];
        var magnitude = new double[Bins];
        for (var f = 0; f < frames.Length; f++)
        {
            var start = f * Hop - FftSize / 2;
            for (var i = 0; i < FftSize; i++)
                buffer[i] = new Complex(At(samples, start + i) * window[i], 0);
            Fft(buffer);
            for (var k = 0; k < Bins; k++)
                magnitude[k] = buffer[k].Magnitude * norm;
            var row = new float[Bands];
            for (var b = 0; b < Bands; b++)
            {
                var filter = filters[b];
                double sum = 0;
                for (var k = 0; k < Bins; k++)
                    if (filter[k] != 0)
                        sum += magnitude[k] * filter[k];
                row[b] = (float)Math.Log(1 + 1000 * sum);
            }
            frames[f] = row;
        }
        return frames;
    }

    // Reflect padding at both ends, like torch (no edge sample repeated).
    private static double At(ReadOnlySpan<float> x, int i)
    {
        if (x.Length == 0)
            return 0;
        var n = x.Length;
        if (n == 1)
            return x[0];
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
            for (var k = 0; k < Bins; k++)
            {
                var freq = (double)SampleRate / 2 * k / (Bins - 1);
                var down = -(points[b] - freq) / (points[b + 1] - points[b]);
                var up = (points[b + 2] - freq) / (points[b + 2] - points[b + 1]);
                row[k] = (float)Math.Max(0, Math.Min(down, up));
            }
            filters[b] = row;
        }
        return filters;
    }

    // In-place radix-2 FFT.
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
