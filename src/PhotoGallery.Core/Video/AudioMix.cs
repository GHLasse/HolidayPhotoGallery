namespace PhotoGallery.Core.Video;

/// <summary>Decoded sound: 16-bit stereo samples, interleaved (left, right, left, …) at <see cref="AudioMix.SampleRate"/>.</summary>
public sealed class PcmClip(short[] samples)
{
    public short[] Samples { get; } = samples;

    public long Frames => Samples.Length / AudioMix.Channels;

    public TimeSpan Length => TimeSpan.FromSeconds(Frames / (double)AudioMix.SampleRate);
}

/// <summary>One sound placed in the video's soundtrack.</summary>
/// <param name="Load">Gets the sound when the mix reaches it (called once, from the thread that renders the sound).</param>
/// <param name="Start">When it begins, counted from the start of the video.</param>
/// <param name="Length">How long it plays at most (a song may be cut off by the end of the show).</param>
/// <param name="Volume">0 to 1.</param>
/// <param name="FadeIn">How long it takes to come up at its start.</param>
/// <param name="FadeOut">How long it takes to go down at its end.</param>
public sealed record MixTrack(Func<PcmClip?> Load, TimeSpan Start, TimeSpan Length, double Volume, TimeSpan FadeIn, TimeSpan FadeOut);

/// <summary>
/// Mixes the soundtrack of a video from its songs: each song at its place, with its fades, added together and kept
/// within range. It renders in chunks so the encoder can ask for the sound as it goes; a song is loaded when the
/// mix first needs it and let go when it is over.
/// </summary>
public sealed class AudioMix
{
    public const int SampleRate = 44100, Channels = 2;

    /// <summary>The soundtrack always fades out over this long at the end of the video.</summary>
    public static readonly TimeSpan EndFade = TimeSpan.FromSeconds(2);

    private readonly IReadOnlyList<MixTrack> _tracks;
    private readonly long _totalFrames;
    private readonly PcmClip?[] _clips;
    private readonly bool[] _loaded;

    public AudioMix(IReadOnlyList<MixTrack> tracks, TimeSpan length)
    {
        _tracks = tracks;
        _totalFrames = FrameOf(length);
        _clips = new PcmClip?[tracks.Count];
        _loaded = new bool[tracks.Count];
    }

    /// <summary>How many sample frames (one per channel pair) the soundtrack has.</summary>
    public long TotalFrames => _totalFrames;

    public static long FrameOf(TimeSpan time) => (long)Math.Round(time.TotalSeconds * SampleRate);

    public static TimeSpan TimeOf(long frame) => TimeSpan.FromSeconds(frame / (double)SampleRate);

    /// <summary>
    /// Fills <paramref name="buffer"/> with up to <paramref name="frames"/> frames from <paramref name="firstFrame"/>
    /// and returns how many it made (fewer at the end of the video, 0 after it).
    /// </summary>
    public int Render(long firstFrame, int frames, short[] buffer)
    {
        var count = (int)Math.Clamp(_totalFrames - firstFrame, 0, frames);
        if (count <= 0)
            return 0;
        var sum = new float[count * Channels];
        for (var t = 0; t < _tracks.Count; t++)
        {
            var track = _tracks[t];
            var start = FrameOf(track.Start);
            var end = Math.Min(start + FrameOf(track.Length), _totalFrames);
            if (firstFrame + count <= start)
                continue;
            if (firstFrame >= end)
            {
                _clips[t] = null; // over: let it go
                continue;
            }
            if (!_loaded[t])
            {
                _loaded[t] = true;
                _clips[t] = track.Load();
            }
            if (_clips[t] is not { } clip)
                continue;
            end = Math.Min(end, start + clip.Frames);
            var fadeIn = Math.Max(1, FrameOf(track.FadeIn));
            var fadeOut = Math.Max(1, FrameOf(track.FadeOut));
            for (var i = 0; i < count; i++)
            {
                var frame = firstFrame + i;
                if (frame < start || frame >= end)
                    continue;
                var gain = track.Volume;
                var sinceStart = frame - start;
                var untilEnd = end - frame;
                if (sinceStart < fadeIn)
                    gain *= sinceStart / (double)fadeIn;
                if (untilEnd < fadeOut)
                    gain *= untilEnd / (double)fadeOut;
                var at = (frame - start) * Channels;
                sum[i * 2] += (float)(clip.Samples[at] * gain);
                sum[i * 2 + 1] += (float)(clip.Samples[at + 1] * gain);
            }
        }
        var endFade = Math.Max(1, FrameOf(EndFade));
        for (var i = 0; i < count; i++)
        {
            var untilEnd = _totalFrames - (firstFrame + i);
            var gain = untilEnd < endFade ? untilEnd / (double)endFade : 1;
            buffer[i * 2] = Clip(sum[i * 2] * gain);
            buffer[i * 2 + 1] = Clip(sum[i * 2 + 1] * gain);
        }
        return count;
    }

    private static short Clip(double value) => (short)Math.Clamp((int)Math.Round(value), short.MinValue, short.MaxValue);

    /// <summary>The soundtrack of a show: its songs one after another, the first fading in and the last fading out with the video.</summary>
    public static AudioMix For(ShowScript script, Func<string, PcmClip?> decode, double volume = 0.8)
    {
        var tracks = new List<MixTrack>();
        for (var i = 0; i < script.Songs.Count; i++)
        {
            var song = script.Songs[i];
            tracks.Add(new MixTrack(() => decode(song.Path), song.Start, song.Length, volume,
                                    i == 0 ? TimeSpan.FromSeconds(1.5) : TimeSpan.FromSeconds(0.5), TimeSpan.FromSeconds(i == script.Songs.Count - 1 ? 2 : 0.5)));
        }
        return new AudioMix(tracks, script.Length);
    }
}
