using System.Text.Json;
using PhotoGallery.Core.Video;

namespace PhotoGallery.Core.Music;

/// <summary>How loud a song is: its integrated loudness (ITU-R BS.1770, in LUFS) and its highest sample (dB below full scale).</summary>
public sealed record SongLoudness(double Lufs, double PeakDb);

/// <summary>
/// Brings every slideshow song to the same loudness. Each song gets one fixed gain, used alike by the live show and the
/// saved video; the music files are never changed.
/// </summary>
public static class Loudness
{
    /// <summary>The loudness every song is brought to.</summary>
    public const double TargetLufs = -16;

    /// <summary>A song is never turned up so far that its highest sample passes this, so it can't clip.</summary>
    public const double PeakCeilingDb = -1;

    /// <summary>For a song not measured yet: about what a modern recording needs.</summary>
    public const double UnmeasuredGainDb = -4;

    private const double MaxBoostDb = 12, Silence = -70;

    /// <summary>The factor to play a song at (1 = as it is).</summary>
    public static double Gain(SongLoudness? song) => Math.Pow(10, GainDb(song) / 20);

    public static double GainDb(SongLoudness? song)
    {
        if (song is null)
            return UnmeasuredGainDb;
        if (song.Lufs <= Silence)
            return 0; // silence, or a song that couldn't be read
        return Math.Min(Math.Min(TargetLufs - song.Lufs, PeakCeilingDb - song.PeakDb), MaxBoostDb);
    }

    /// <summary>Measures decoded sound; a silent one gives -70 LUFS.</summary>
    public static SongLoudness Measure(PcmClip clip)
    {
        var samples = clip.Samples;
        var frames = (int)clip.Frames;
        var step = AudioMix.SampleRate / 10; // 100 ms; a block is four of them, so blocks overlap by 75 %
        var energy = new double[(frames + step - 1) / step]; // summed squares per step, both channels
        var peak = 0;
        var shelf = Filter.Shelf(AudioMix.SampleRate);
        var high = Filter.HighPass(AudioMix.SampleRate);
        for (var channel = 0; channel < AudioMix.Channels; channel++)
        {
            var first = shelf;
            var second = high;
            for (var i = 0; i < frames; i++)
            {
                var sample = samples[i * AudioMix.Channels + channel];
                peak = Math.Max(peak, Math.Abs((int)sample));
                var y = second.Next(first.Next(sample / 32768.0));
                energy[i / step] += y * y;
            }
        }

        var blocks = new List<double>();
        var whole = frames / step;
        for (var i = 0; i + 4 <= whole; i++)
            blocks.Add((energy[i] + energy[i + 1] + energy[i + 2] + energy[i + 3]) / (4.0 * step));
        if (blocks.Count == 0 && frames > 0)
            blocks.Add(energy.Sum() / frames); // shorter than one block

        // The two gates of BS.1770: leave out near silence, then everything 10 LU below the rest.
        var audible = blocks.Where(b => Lufs(b) > Silence).ToList();
        var lufs = Silence;
        if (audible.Count > 0)
        {
            var gate = Lufs(audible.Average()) - 10;
            lufs = Lufs(audible.Where(b => Lufs(b) > gate).Average());
        }
        var peakDb = peak == 0 ? Silence : 20 * Math.Log10(peak / 32768.0);
        return new SongLoudness(lufs, peakDb);
    }

    private static double Lufs(double meanSquare) => -0.691 + 10 * Math.Log10(meanSquare);

    /// <summary>One biquad of the K-weighting, worked out for the sample rate.</summary>
    private struct Filter
    {
        private double _b0, _b1, _b2, _a1, _a2, _z1, _z2;

        public static Filter Shelf(int rate)
        {
            const double f0 = 1681.974450955533, gain = 3.999843853973347, q = 0.7071752369554196;
            var k = Math.Tan(Math.PI * f0 / rate);
            var vh = Math.Pow(10, gain / 20);
            var vb = Math.Pow(vh, 0.4996667741545416);
            var a0 = 1 + k / q + k * k;
            return new Filter
            {
                _b0 = (vh + vb * k / q + k * k) / a0, _b1 = 2 * (k * k - vh) / a0, _b2 = (vh - vb * k / q + k * k) / a0,
                _a1 = 2 * (k * k - 1) / a0, _a2 = (1 - k / q + k * k) / a0,
            };
        }

        public static Filter HighPass(int rate)
        {
            const double f0 = 38.13547087602444, q = 0.5003270373238773;
            var k = Math.Tan(Math.PI * f0 / rate);
            var a0 = 1 + k / q + k * k;
            return new Filter { _b0 = 1, _b1 = -2, _b2 = 1, _a1 = 2 * (k * k - 1) / a0, _a2 = (1 - k / q + k * k) / a0 };
        }

        public double Next(double x)
        {
            var y = _b0 * x + _z1;
            _z1 = _b1 * x - _a1 * y + _z2;
            _z2 = _b2 * x - _a2 * y;
            return y;
        }
    }
}

/// <summary>Where the loudness of songs is looked up.</summary>
public interface ILoudnessLookup
{
    SongLoudness? LoudnessOf(Song song);
}

public sealed class LoudnessLookups(params ILoudnessLookup[] sources) : ILoudnessLookup
{
    public SongLoudness? LoudnessOf(Song song) => sources.Select(s => s.LoudnessOf(song)).FirstOrDefault(l => l is not null);
}

/// <summary>The loudness of the user's own songs, measured on this PC.</summary>
public sealed class FolderLoudness(MusicIndex index) : ILoudnessLookup
{
    public SongLoudness? LoudnessOf(Song song) => song is { IsBuiltIn: false, File: { } path } ? index.GetLoudness(path) : null;
}

/// <summary>The loudness of the built-in songs, measured once and shipped with them (loudness.json).</summary>
public sealed class LoudnessCatalogue(Dictionary<string, SongLoudness> songs) : ILoudnessLookup
{
    public static LoudnessCatalogue Empty { get; } = new([]);

    public SongLoudness? LoudnessOf(Song song) => song.IsBuiltIn ? songs.GetValueOrDefault(song.Id) : null;

    public static LoudnessCatalogue Load(string folder)
    {
        try
        {
            return Parse(File.ReadAllText(Path.Combine(folder, "loudness.json")));
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return Empty;
        }
    }

    public static LoudnessCatalogue Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var songs = new Dictionary<string, SongLoudness>();
        foreach (var song in doc.RootElement.EnumerateObject())
            songs[song.Name] = new SongLoudness(song.Value.GetProperty("lufs").GetDouble(), song.Value.GetProperty("peak").GetDouble());
        return new LoudnessCatalogue(songs);
    }
}

public static class LoudnessScanner
{
    /// <summary>
    /// Measures the songs of the index that haven't been measured (or whose file changed). A song that can't be read is
    /// remembered as silent, so it isn't tried again until the file changes.
    /// </summary>
    public static async Task ScanAsync(MusicIndex index, Func<string, Task<PcmClip?>> decode,
        Func<Task>? beforeFile = null, Action<int, int>? progress = null)
    {
        var missing = index.GetWithoutLoudness();
        for (var i = 0; i < missing.Count; i++)
        {
            if (beforeFile is not null)
                await beforeFile();
            progress?.Invoke(i + 1, missing.Count);
            var track = missing[i];
            SongLoudness? found = null;
            try
            {
                var clip = await decode(track.Path);
                if (clip is not null)
                    found = await Task.Run(() => Loudness.Measure(clip));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
            }
            index.SaveLoudness(track, found ?? new SongLoudness(Silence, Silence));
        }
    }

    private const double Silence = -70;
}
