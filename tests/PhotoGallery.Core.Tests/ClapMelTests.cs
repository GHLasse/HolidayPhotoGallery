using PhotoGallery.Core.Music;

namespace PhotoGallery.Core.Tests;

public sealed class ClapMelTests
{
    [Fact]
    public void ShortSongRepeatsToFillWindow()
    {
        var w = ClapMel.FitWindow([1f, 2f, 3f]);
        Assert.Equal(ClapMel.WindowSamples, w.Length);
        Assert.Equal([1f, 2f, 3f, 1f, 2f], w[..5]);
        Assert.Equal(ClapMel.WindowSamples, ClapMel.FitWindow(new float[ClapMel.WindowSamples * 2]).Length);
    }

    [Fact]
    public void WindowStartsStayInsideSong()
    {
        var samples = 3 * 60 * ClapMel.SampleRate;
        var starts = ClapMel.WindowStarts(samples);
        Assert.Equal(4, starts.Count);
        Assert.All(starts, s => Assert.InRange(s, samples / 10, samples - ClapMel.WindowSamples));
        Assert.Equal(starts.OrderBy(s => s), starts);
        Assert.Equal([0], ClapMel.WindowStarts(ClapMel.SampleRate));
    }

    [Fact]
    public void ToneLightsTheRightBand()
    {
        var tone = Enumerable.Range(0, ClapMel.WindowSamples)
            .Select(i => (float)(0.5 * Math.Sin(2 * Math.PI * 1000 * i / ClapMel.SampleRate))).ToArray();
        var frames = ClapMel.Compute(tone);
        Assert.Equal(ClapMel.Frames, frames.Length);
        Assert.Equal(1001, frames.Length);
        var row = frames[500];
        Assert.Equal(64, row.Length);
        var loudest = Array.IndexOf(row, row.Max());
        Assert.InRange(loudest, 16, 19); // 1 kHz is mel 15 of 0.75-53.4 on 64 bands
        Assert.True(row.Max() - row.Min() > 40);
    }

    [Fact]
    public void ProfilesFitByOverlap()
    {
        var calm = MoodProfile.FromSimilarities([0.9f, 0.1f, 0.1f]);
        var party = MoodProfile.FromSimilarities([0.1f, 0.9f, 0.1f]);
        Assert.Equal(1f, calm.Shares.Sum(), 3);
        Assert.True(MoodProfile.Fit(calm, calm) > 0.99f);
        Assert.True(MoodProfile.Fit(calm, party) < 0.05f);
        Assert.Equal(calm.Shares.Select(s => (float)Math.Round(s * 255) / 255), MoodProfile.FromBytes(calm.ToBytes()).Shares);
        float[][] moods = [[1, 0], [0, 1]];
        var p = MoodProfile.FromEmbeddings([[3f, 0.2f]], moods);
        Assert.True(p.Shares[0] > 0.99f);
    }
}
