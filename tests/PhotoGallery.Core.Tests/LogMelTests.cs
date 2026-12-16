using PhotoGallery.Core.Music;

namespace PhotoGallery.Core.Tests;

public sealed class LogMelTests
{
    private static float[] Tones() => Enumerable.Range(0, 22050 * 2)
        .Select(i => (float)(0.5 * Math.Sin(2 * Math.PI * 440 * i / 22050.0) + 0.2 * Math.Sin(2 * Math.PI * 1234.5 * i / 22050.0))).ToArray();

    [Fact]
    public void MatchesTorchaudioReference()
    {
        // numbers from beat_this.preprocessing.LogMelSpect (torchaudio) for the same two tones
        var frames = LogMelSpectrogram.Compute(Tones());
        Assert.Equal(101, frames.Length);
        int[] bands = [0, 5, 20, 40, 64, 100, 127];
        (int Frame, float[] Values)[] reference =
        [
            (0, [5.8139f, 5.9725f, 5.9801f, 4.9227f, 4.4234f, 3.4195f, 3.3488f]),
            (10, [0.1262f, 0.5895f, 2.1327f, 1.0221f, 0.0141f, 0.0007f, 0.0003f]),
            (50, [0.1274f, 0.5921f, 2.1292f, 0.9799f, 0.0302f, 0.0017f, 0.0004f]),
            (99, [2.8015f, 2.9442f, 3.1448f, 2.0918f, 1.5678f, 0.8616f, 0.8201f]),
            (100, [5.7995f, 5.959f, 5.9781f, 4.834f, 4.3818f, 3.3834f, 3.3133f]),
        ];
        foreach (var (frame, values) in reference)
            for (var i = 0; i < bands.Length; i++)
                Assert.True(Math.Abs(values[i] - frames[frame][bands[i]]) < 0.01f, $"frame {frame} band {bands[i]}: expected {values[i]}, got {frames[frame][bands[i]]}");
    }

    [Fact]
    public void EmptyAndTinySignalsDoNotFail()
    {
        Assert.Single(LogMelSpectrogram.Compute([]));
        Assert.Equal(LogMelSpectrogram.Bands, LogMelSpectrogram.Compute(new float[10])[0].Length);
    }
}
