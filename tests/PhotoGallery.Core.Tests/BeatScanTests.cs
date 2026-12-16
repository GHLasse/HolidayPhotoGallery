using PhotoGallery.Core.Music;

namespace PhotoGallery.Core.Tests;

public sealed class BeatScanTests : IDisposable
{
    private readonly TempFolder _root = new();

    public void Dispose() => _root.Dispose();

    private sealed class FakeDecoder(Func<string, float[]?> decode) : IAudioDecoder
    {
        public List<string> Asked { get; } = [];

        public Task<float[]?> DecodeAsync(string path, CancellationToken cancel)
        {
            Asked.Add(Path.GetFileName(path));
            return Task.FromResult(decode(path));
        }
    }

    private static BeatGrid Steady() => new(Enumerable.Range(0, 100).Select(i => i * 0.5).ToList(), Enumerable.Range(0, 25).Select(i => i * 2.0).ToList());

    private MusicIndex NewIndex(params string[] names)
    {
        var index = new MusicIndex(Path.Combine(_root.Path, "music.db"));
        foreach (var name in names)
            index.Save(new MusicTrack(Path.Combine(_root.Path, name), _root.Path, 10, 20, name, "", "", "", null, 200, 0, null, MusicSkip.None));
        return index;
    }

    [Fact]
    public async Task FindsBeatsOnceAndSavesThemWithTheTempo()
    {
        using var index = NewIndex("a.mp3", "b.mp3");
        var decoder = new FakeDecoder(_ => new float[100]);
        Assert.Equal(2, index.GetAll().Count);
        Assert.Equal(2, index.GetUsable().Count);
        Assert.Equal(2, index.GetWithoutBeats().Count);
        var done = await BeatScanner.ScanAsync(index, (_, _) => Steady(), decoder);
        Assert.Equal(2, done);
        Assert.Equal(120, index.GetUsable()[0].Bpm);
        Assert.True(index.GetBeats(Path.Combine(_root.Path, "a.mp3"))!.IsUsable);
        Assert.Equal(25, index.GetBeats(Path.Combine(_root.Path, "a.mp3"))!.Downbeats.Count);
        // nothing left to do the second time
        Assert.Equal(0, await BeatScanner.ScanAsync(index, (_, _) => Steady(), decoder));
        Assert.Equal(2, decoder.Asked.Count);
    }

    [Fact]
    public async Task UnreadableSongIsNotTriedAgainUntilItChanges()
    {
        using var index = NewIndex("bad.mp3");
        var decoder = new FakeDecoder(_ => null);
        await BeatScanner.ScanAsync(index, (_, _) => Steady(), decoder);
        var path = Path.Combine(_root.Path, "bad.mp3");
        Assert.False(index.GetBeats(path)!.IsUsable);
        Assert.Equal(0, await BeatScanner.ScanAsync(index, (_, _) => Steady(), decoder));
        // the file changes (size/date): looked at again
        index.Save(new MusicTrack(path, _root.Path, 11, 21, "bad", "", "", "", null, 200, 0, null, MusicSkip.None));
        Assert.Null(index.GetBeats(path));
        Assert.Equal(1, await BeatScanner.ScanAsync(index, (_, _) => Steady(), decoder));
    }

    [Fact]
    public async Task RemovedSongsLoseTheirBeats()
    {
        using var index = NewIndex("a.mp3");
        await BeatScanner.ScanAsync(index, (_, _) => Steady(), new FakeDecoder(_ => new float[10]));
        var path = Path.Combine(_root.Path, "a.mp3");
        index.Remove([path]);
        index.Save(new MusicTrack(path, _root.Path, 10, 20, "a", "", "", "", null, 200, 0, null, MusicSkip.None));
        Assert.Null(index.GetBeats(path));
    }

    [Fact]
    public void ReadsWavFilesOfSeveralKinds()
    {
        static byte[] Wav(short format, short channels, int rate, short bits, byte[] data)
        {
            using var m = new MemoryStream();
            using var w = new BinaryWriter(m);
            w.Write("RIFF"u8.ToArray());
            w.Write(36 + data.Length);
            w.Write("WAVEfmt "u8.ToArray());
            w.Write(16);
            w.Write(format);
            w.Write(channels);
            w.Write(rate);
            w.Write(rate * channels * bits / 8);
            w.Write((short)(channels * bits / 8));
            w.Write(bits);
            w.Write("data"u8.ToArray());
            w.Write(data.Length);
            w.Write(data);
            return m.ToArray();
        }
        var pcm16 = new byte[8];
        BitConverter.GetBytes((short)16384).CopyTo(pcm16, 0);
        BitConverter.GetBytes((short)-32768).CopyTo(pcm16, 2);
        BitConverter.GetBytes((short)8192).CopyTo(pcm16, 4);
        BitConverter.GetBytes((short)8192).CopyTo(pcm16, 6);
        var (mono, rate) = BeatWav.Read(Wav(1, 1, 22050, 16, pcm16))!.Value;
        Assert.Equal(22050, rate);
        Assert.Equal([0.5f, -1f, 0.25f, 0.25f], mono);
        var (stereo, _) = BeatWav.Read(Wav(1, 2, 22050, 16, pcm16))!.Value;
        Assert.Equal([-0.25f, 0.25f], stereo); // channels averaged
        var floats = new byte[4];
        BitConverter.GetBytes(0.75f).CopyTo(floats, 0);
        Assert.Equal([0.75f], BeatWav.Read(Wav(3, 1, 44100, 32, floats))!.Value.Samples);
        Assert.Null(BeatWav.Read("not a wav file at all, but long enough to be looked at......"u8));
    }

    [Fact]
    public void PiecesOverlapLikeBeatThisAndCoverTheWholeSong()
    {
        Assert.Equal([-6], BeatFinder.Starts(1000));
        var starts = BeatFinder.Starts(10_000);
        Assert.Equal(-6, starts[0]);
        Assert.Equal(10_000 - (BeatFinder.ChunkSize - BeatFinder.Border), starts[^1]); // the last piece ends with the song
        Assert.All(starts.Zip(starts.Skip(1)), p => Assert.True(p.Second - p.First <= BeatFinder.ChunkSize - 2 * BeatFinder.Border));
    }

    [Fact]
    public void PostprocessPicksPeaksMergesNeighboursAndMovesBarStartsOntoBeats()
    {
        var beat = Enumerable.Repeat(-5f, 400).ToArray();
        var down = Enumerable.Repeat(-5f, 400).ToArray();
        foreach (var f in new[] { 50, 100, 150, 200 })
            beat[f] = 3;
        beat[101] = 3; // two neighbouring frames: one beat at 100.5
        down[99] = 2; // a bar start a frame off the beat
        var grid = BeatFinder.Postprocess(beat, down);
        Assert.Equal([1.0, 2.01, 3.0, 4.0], grid.Beats);
        Assert.Equal([2.01], grid.Downbeats);
    }

    [Fact]
    public async Task OwnSongsGetTheirGridFromTheIndexAndBuiltInOnesFromTheCatalogue()
    {
        using var index = NewIndex("a.mp3");
        await BeatScanner.ScanAsync(index, (_, _) => Steady(), new FakeDecoder(_ => new float[10]));
        var own = new Song("folder:a", MusicSources.Folder, Path.Combine(_root.Path, "a.mp3"), "", "A", "", "", 200, [], [], [], null);
        var builtIn = new Song("lyria-01", MusicSources.Lyria, "lyria-01.mp3", "", "B", "", "", 180, [], [], [], null);
        var beats = string.Join(",", Enumerable.Range(0, 40).Select(i => (i * 0.5).ToString(System.Globalization.CultureInfo.InvariantCulture)));
        var catalogue = BeatCatalogue.Parse("{\"lyria-01\":{\"beats\":[" + beats + "],\"downbeats\":[0,2]}}");
        var lookup = new BeatLookups(catalogue, new FolderBeats(index));
        Assert.NotNull(lookup.GridOf(own));
        Assert.NotNull(lookup.GridOf(builtIn));
        Assert.Null(lookup.GridOf(own with { File = Path.Combine(_root.Path, "other.mp3") }));
    }

    [Fact]
    public void ResamplingKeepsTheLengthInSeconds()
    {
        var one = new float[44100];
        Assert.Equal(22050, BeatWav.Resample(one, 44100, 22050).Length);
        Assert.Same(one, BeatWav.Resample(one, 44100, 44100));
        var ramp = Enumerable.Range(0, 100).Select(i => (float)i).ToArray();
        Assert.Equal(10f, BeatWav.Resample(ramp, 100, 50)[5], 3);
    }

    [Fact]
    public async Task SongsFoundEmptyBeforeGetOneSecondChanceOnly()
    {
        using var index = NewIndex("old.m4a");
        var path = Path.Combine(_root.Path, "old.m4a");
        // an empty result from an older version of the reader: marker not yet set
        index.SaveBeats(index.GetUsable().Single(), new BeatGrid([], []));
        Assert.Equal(1, await BeatScanner.ScanAsync(index, (_, _) => Steady(), new FakeDecoder(_ => null)));
        Assert.Equal(0, await BeatScanner.ScanAsync(index, (_, _) => Steady(), new FakeDecoder(_ => null))); // not again
        Assert.NotNull(index.GetBeats(path));
    }
}
