namespace PhotoGallery.Core.Music;

/// <summary>
/// Which 10 seconds of a song the mood model listens to: four windows at 15, 35, 55 and 75 % of the song (mono,
/// 48,000 Hz). A song shorter than 10 s is repeated to fill one window. The mood model builds its own sound picture
/// from the raw samples.
/// </summary>
public static class ClapWindows
{
    public const int SampleRate = 48000, WindowSamples = 10 * SampleRate;

    private static readonly double[] Places = [0.15, 0.35, 0.55, 0.75];

    /// <summary>The windows of a song, each exactly <see cref="WindowSamples"/> long.</summary>
    public static IReadOnlyList<float[]> Cut(ReadOnlySpan<float> samples)
    {
        if (samples.Length == 0)
            return [];
        if (samples.Length <= WindowSamples)
            return [Fit(samples)];
        var windows = new List<float[]>();
        foreach (var place in Places)
        {
            var start = (int)Math.Clamp(samples.Length * place - WindowSamples / 2.0, 0, samples.Length - WindowSamples);
            var window = new float[WindowSamples];
            samples.Slice(start, WindowSamples).CopyTo(window);
            windows.Add(window);
        }
        return windows;
    }

    /// <summary>Exactly one window: shorter signals are repeated to fill it.</summary>
    public static float[] Fit(ReadOnlySpan<float> samples)
    {
        var window = new float[WindowSamples];
        if (samples.Length == 0)
            return window;
        for (var at = 0; at < WindowSamples; at += samples.Length)
            samples[..Math.Min(samples.Length, WindowSamples - at)].CopyTo(window.AsSpan(at));
        return window;
    }
}
