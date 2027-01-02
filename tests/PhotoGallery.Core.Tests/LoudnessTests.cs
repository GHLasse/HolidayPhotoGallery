using PhotoGallery.Core.Music;
using PhotoGallery.Core.Video;

namespace PhotoGallery.Core.Tests;

public class LoudnessTests
{
    private static PcmClip Sine(double amplitude, double seconds, double hz = 997)
    {
        var frames = (int)(seconds * AudioMix.SampleRate);
        var samples = new short[frames * 2];
        for (var i = 0; i < frames; i++)
            samples[i * 2] = samples[i * 2 + 1] = (short)Math.Round(amplitude * 32767 * Math.Sin(2 * Math.PI * hz * i / AudioMix.SampleRate));
        return new PcmClip(samples);
    }

    [Fact]
    public void AStereoSineAtMinus23DbMeasuresMinus23Lufs()
    {
        var found = Loudness.Measure(Sine(Math.Pow(10, -23 / 20.0), 5));
        Assert.Equal(-23, found.Lufs, 1);
        Assert.Equal(-23, found.PeakDb, 1);
    }

    [Fact]
    public void SilentStretchesAreLeftOutOfTheMeasurement()
    {
        var tone = Sine(0.1, 5).Samples;
        var withPause = new PcmClip([.. tone, .. new short[tone.Length]]);
        Assert.Equal(Loudness.Measure(new PcmClip(tone)).Lufs, Loudness.Measure(withPause).Lufs, 0);
    }

    [Fact]
    public void ASilentSongIsPlayedAsItIs() => Assert.Equal(1, Loudness.Gain(Loudness.Measure(new PcmClip(new short[88200]))), 6);

    [Theory]
    [InlineData(-12, 0, -4)]     // loud: turned down to -16
    [InlineData(-22, -8, 6)]     // quiet with room: turned up to -16
    [InlineData(-22, -2.5, 1.5)] // quiet with high peaks: only up to -1 dB
    public void TheGainBringsSongsToTheCommonLoudnessWithoutClipping(double lufs, double peak, double expected) =>
        Assert.Equal(expected, Loudness.GainDb(new SongLoudness(lufs, peak)), 6);

    [Fact]
    public void EveryBuiltInSongHasItsLoudness()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!Directory.Exists(Path.Combine(folder.FullName, "src")))
            folder = folder.Parent!;
        var assets = Path.Combine(folder.FullName, "src", "PhotoGallery.App", "Assets", "music");
        var catalogue = MusicCatalogue.Load(assets);
        var loudness = LoudnessCatalogue.Load(assets);
        Assert.All(catalogue.Tracks.Where(s => !s.Pending && !string.IsNullOrEmpty(s.File)), s => Assert.NotNull(loudness.LoudnessOf(s)));
    }

    [Fact]
    public async Task TheScanMeasuresEachSongOnce()
    {
        var database = Path.Combine(Path.GetTempPath(), $"loudness-{Guid.NewGuid()}.db");
        var path = Path.Combine(Path.GetTempPath(), "song.mp3");
        using (var index = new MusicIndex(database))
        {
            index.Save(new MusicTrack(path, Path.GetTempPath(), 10, 20, "t", "a", "b", "g", null, 200, 0, null, MusicSkip.None));
            var read = 0;
            Task<PcmClip?> Decode(string _) { read++; return Task.FromResult<PcmClip?>(Sine(0.1, 1)); }
            await LoudnessScanner.ScanAsync(index, Decode);
            await LoudnessScanner.ScanAsync(index, Decode);
            Assert.Equal(1, read);
            Assert.NotNull(index.GetLoudness(path));
        }
        File.Delete(database);
    }

    [Fact]
    public void TheSavedVideoPlaysASongAtTheSameGainAsTheShow()
    {
        var song = new Song("x", MusicSources.Lyria, "x.mp3", "", "T", "C", "l", 10, [], [], [], null);
        var recorder = new ShowRecorder();
        recorder.Step(new PhotoGallery.Core.Slideshow.Slide("a.jpg", false), new PhotoGallery.Core.Slideshow.CutTransition(), TimeSpan.FromSeconds(10));
        var script = recorder.Finish() with { Songs = [new ShowSong(song, "x.mp3", TimeSpan.Zero, TimeSpan.FromSeconds(10))] };
        var loud = new LoudnessCatalogue(new() { ["x"] = new SongLoudness(-10, 0) });
        var samples = Enumerable.Repeat((short)10000, AudioMix.SampleRate * 2 * 10).ToArray();
        var mix = AudioMix.For(script, _ => new PcmClip(samples), 1.0, loudness: loud);
        var buffer = new short[2];
        mix.Render(AudioMix.SampleRate * 5, 1, buffer);
        Assert.Equal(10000 * Math.Pow(10, -6 / 20.0), buffer[0], 0.6);
    }
}
