using System.Text.Json;

namespace PhotoGallery.Core.Music;

/// <summary>
/// Where the beats and the first beats of the bars (downbeats) of one song lie, in seconds from its start.
/// Found once per song (built-in songs ship with theirs, found with the Beat This! model) and used by the slideshow
/// to change photos in the song's rhythm.
/// </summary>
public sealed class BeatGrid
{
    /// <summary>Fewer beats than this: a jingle or a song without a steady pulse.</summary>
    public const int MinBeats = 16;

    /// <summary>Median beat gap bounds in seconds (240 down to 40 beats per minute).</summary>
    public const double MinGap = 0.25, MaxGap = 1.5;

    /// <summary>Share of beat gaps that must be close to the median gap for a song to count as steady.</summary>
    public const double SteadyShare = 0.7;

    public BeatGrid(IReadOnlyList<double> beats, IReadOnlyList<double> downbeats)
    {
        Beats = beats.OrderBy(x => x).ToArray();
        Downbeats = downbeats.OrderBy(x => x).ToArray();
        MedianGap = Median(Beats);
        IsUsable = ComputeUsable();
    }

    public IReadOnlyList<double> Beats { get; }

    public IReadOnlyList<double> Downbeats { get; }

    /// <summary>The usual time between two beats; 0 when there are too few.</summary>
    public double MedianGap { get; }

    public double Bpm => MedianGap > 0 ? 60 / MedianGap : 0;

    /// <summary>Whether photos may follow it: enough beats, a normal tempo and a steady pulse.</summary>
    public bool IsUsable { get; }

    /// <summary>
    /// The time to change photo at when one is due at <paramref name="target"/>: the nearest bar start if it is within
    /// <paramref name="window"/> seconds, else the nearest beat if within, else the target itself.
    /// </summary>
    public double Snap(double target, double window)
    {
        if (!IsUsable || window <= 0)
            return target;
        if (Nearest(Downbeats, target) is { } bar && Math.Abs(bar - target) <= window)
            return bar;
        if (Nearest(Beats, target) is { } beat && Math.Abs(beat - target) <= window)
            return beat;
        return target;
    }

    private bool ComputeUsable()
    {
        if (Beats.Count < MinBeats || MedianGap < MinGap || MedianGap > MaxGap)
            return false;
        var steady = 0;
        for (var i = 1; i < Beats.Count; i++)
            if (Math.Abs(Beats[i] - Beats[i - 1] - MedianGap) <= MedianGap * 0.2)
                steady++;
        return steady >= (Beats.Count - 1) * SteadyShare;
    }

    private static double Median(IReadOnlyList<double> beats)
    {
        if (beats.Count < 3)
            return 0;
        var gaps = new double[beats.Count - 1];
        for (var i = 1; i < beats.Count; i++)
            gaps[i - 1] = beats[i] - beats[i - 1];
        Array.Sort(gaps);
        return gaps[gaps.Length / 2];
    }

    private static double? Nearest(IReadOnlyList<double> sorted, double target)
    {
        if (sorted.Count == 0)
            return null;
        var lo = 0;
        var hi = sorted.Count - 1;
        while (lo < hi)
        {
            var mid = (lo + hi) / 2;
            if (sorted[mid] < target)
                lo = mid + 1;
            else
                hi = mid;
        }
        var best = sorted[lo];
        if (lo > 0 && Math.Abs(sorted[lo - 1] - target) <= Math.Abs(best - target))
            best = sorted[lo - 1];
        return best;
    }
}

/// <summary>Where the beat grid of the song playing now comes from, and how far the song has played.</summary>
public interface IBeatClock
{
    /// <summary>The grid of the song playing now; null while it is not known (then photos keep their plain time).</summary>
    BeatGrid? Grid { get; }

    /// <summary>How far the song has played, null when nothing plays.</summary>
    TimeSpan? Position { get; }

    /// <summary>Changes whenever another song starts, so a plan made for the old position is dropped.</summary>
    int Generation { get; }
}

/// <summary>Where a song's beat grid comes from: shipped with the app for the built-in songs, found on this PC for the user's own.</summary>
public interface IBeatLookup
{
    /// <summary>The grid of a song, or null when it isn't known (yet) or has no steady pulse.</summary>
    BeatGrid? GridOf(Song song);
}

/// <summary>The first lookup that knows a song's beats.</summary>
public sealed class BeatLookups(params IBeatLookup[] sources) : IBeatLookup
{
    public BeatGrid? GridOf(Song song) => sources.Select(s => s.GridOf(song)).FirstOrDefault(g => g is not null);
}

/// <summary>The beats found for the user's own songs (<see cref="MusicIndex"/>), looked up by the song's file.</summary>
public sealed class FolderBeats(MusicIndex index) : IBeatLookup
{
    public BeatGrid? GridOf(Song song) =>
        song.IsBuiltIn || song.File is not { Length: > 0 } file ? null : index.GetBeats(file) is { IsUsable: true } grid ? grid : null;
}

/// <summary>The beat grids of the built-in songs, read from <c>beats.json</c> next to <c>tracks.json</c>.</summary>
public sealed class BeatCatalogue : IBeatLookup
{
    private readonly Dictionary<string, BeatGrid> _grids;

    public BeatCatalogue(Dictionary<string, BeatGrid> grids) => _grids = grids;

    public static BeatCatalogue Empty { get; } = new([]);

    public BeatGrid? GridOf(Song song) => song.IsBuiltIn ? GridOf(song.Id) : null;

    public BeatGrid? GridOf(string songId) => _grids.TryGetValue(songId, out var g) && g.IsUsable ? g : null;

    public static BeatCatalogue Load(string folder)
    {
        try
        {
            return Parse(File.ReadAllText(Path.Combine(folder, "beats.json")));
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return Empty;
        }
    }

    public static BeatCatalogue Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var grids = new Dictionary<string, BeatGrid>();
        foreach (var song in doc.RootElement.EnumerateObject())
            grids[song.Name] = new BeatGrid(Times(song.Value, "beats"), Times(song.Value, "downbeats"));
        return new BeatCatalogue(grids);
    }

    private static double[] Times(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Number).Select(x => x.GetDouble()).ToArray()
            : [];
}
