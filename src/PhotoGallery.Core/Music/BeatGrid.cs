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

    /// <summary>What a change on a weaker beat costs, in photo times, on top of its distance from the wanted time.</summary>
    public const double HalfBarCost = 0.12, BeatCost = 0.3;

    /// <summary>A photo stays between this share of its time and <see cref="MaxStay"/> times it (more with a long bar).</summary>
    public const double MinStay = 0.5, MaxStay = 1.6;

    /// <summary>
    /// The time to change photo at, for a photo that came up at <paramref name="start"/> and is meant to stay
    /// <paramref name="photoTime"/> seconds. Changes fall on bar starts (main beats) first; where no bar start lies near
    /// enough, on the middle of a bar, and last of all on any beat, so photos stay longer or shorter than planned
    /// (e.g. 4 beats, then 2, then 2, or 4, 1, 1, 1, 1). Without a usable grid it is the plain time.
    /// </summary>
    public double Snap(double start, double photoTime)
    {
        if (!IsUsable || photoTime <= 0)
            return start + photoTime;
        return SnapEnd(start, photoTime, Math.Max(MinStay * photoTime, Math.Min(1.0, photoTime)), Math.Max(MaxStay * photoTime, photoTime + MedianGap));
    }

    /// <summary>
    /// The beat a stretch that starts at <paramref name="start"/> and is meant to last <paramref name="length"/> seconds
    /// should end on, between <paramref name="min"/> and <paramref name="max"/> seconds long: the best by distance from
    /// the wanted end (in lengths) plus the cost of the beat (bar start 0, middle of a bar, other beat). The wanted end
    /// itself when the grid isn't usable or no beat lies in range. Photos and moves both use it; <paramref name="weakBeatCost"/> makes the middle of a bar and the other beats count more against bar starts (moves).
    /// </summary>
    public double SnapEnd(double start, double length, double min, double max, double weakBeatCost = 1)
    {
        var plain = start + length;
        if (!IsUsable || length <= 0 || max < min)
            return plain;
        var best = plain;
        var bestCost = double.MaxValue;
        for (var i = LowerBound(Beats, start + min); i < Beats.Count && Beats[i] <= start + max; i++)
        {
            var cost = Math.Abs(Beats[i] - plain) / length + Strength(Beats[i]) * weakBeatCost;
            if (cost < bestCost)
            {
                bestCost = cost;
                best = Beats[i];
            }
        }
        return best;
    }

    /// <summary>Whether a beat is the first of a bar (a main beat).</summary>
    public bool IsBarStart(double beat) => Nearest(Downbeats, beat) is { } d && Math.Abs(d - beat) <= MedianGap * 0.3;

    /// <summary>Cost of a change at this beat: 0 on a bar start, a little on the middle of a bar, more on the others.</summary>
    private double Strength(double beat)
    {
        if (IsBarStart(beat))
            return 0;
        if (Downbeats.Count >= 2 && Nearest(Downbeats, beat) is { } bar)
        {
            var barLength = BarLength;
            // the middle of a bar: half a bar after its start (3/4 bars have none, the cost is then a plain beat)
            var after = beat - bar;
            if (after > 0 && Math.Abs(after - barLength / 2) <= MedianGap * 0.3)
                return HalfBarCost;
        }
        return BeatCost;
    }

    /// <summary>The usual time between two bar starts; 0 when unknown.</summary>
    public double BarLength
    {
        get
        {
            if (Downbeats.Count < 3)
                return 0;
            var gaps = new double[Downbeats.Count - 1];
            for (var i = 1; i < Downbeats.Count; i++)
                gaps[i - 1] = Downbeats[i] - Downbeats[i - 1];
            Array.Sort(gaps);
            return gaps[gaps.Length / 2];
        }
    }

    /// <summary>A musical phrase is this many bars (the usual 4).</summary>
    public const int PhraseBars = 4;

    /// <summary>
    /// Where a song that has to stop early should be silent: the end of the phrase (a whole number of
    /// <see cref="PhraseBars"/> bars from the first bar start) that ends at least <paramref name="minAfter"/> seconds after
    /// <paramref name="now"/> and, if there is none within <paramref name="maxAfter"/> seconds, the end of a bar, else the
    /// end of a beat, else <c>now + minAfter</c>. Null when the grid has no bars.
    /// </summary>
    public double? PhraseEnd(double now, double minAfter, double maxAfter)
    {
        if (!IsUsable || Downbeats.Count == 0)
            return null;
        var from = now + minAfter;
        var limit = now + maxAfter;
        for (var i = LowerBound(Downbeats, from); i < Downbeats.Count && Downbeats[i] <= limit; i++)
        {
            if (i % PhraseBars == 0)
                return Downbeats[i];
        }
        var bar = LowerBound(Downbeats, from);
        if (bar < Downbeats.Count && Downbeats[bar] <= limit)
            return Downbeats[bar];
        var beat = LowerBound(Beats, from);
        return beat < Beats.Count && Beats[beat] <= limit ? Beats[beat] : from;
    }

    private static int LowerBound(IReadOnlyList<double> sorted, double value)
    {
        var lo = 0;
        var hi = sorted.Count;
        while (lo < hi)
        {
            var mid = (lo + hi) / 2;
            if (sorted[mid] < value)
                lo = mid + 1;
            else
                hi = mid;
        }
        return lo;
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
