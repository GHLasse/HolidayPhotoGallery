using Microsoft.Graphics.Canvas;
using PhotoGallery.Core.Music;
using PhotoGallery.Core.Video;

namespace PhotoGallery.App.Video;

/// <summary>Saves a recorded show (<see cref="ShowScript"/>) as an MP4: the timeline, the slide drawing, the sound and the encoder together.</summary>
public sealed class ShowVideoExport
{
    private readonly ShowScript _script;
    private readonly VideoFormat _format;
    private readonly bool _withMusic;
    private readonly MoveStyle? _style;
    private readonly PageMoves? _pages;
    private readonly ILoudnessLookup? _loudness;

    public ShowVideoExport(ShowScript script, VideoFormat format, bool withMusic, MoveStyle? style = null, PageMoves? pages = null, ILoudnessLookup? loudness = null)
    {
        _loudness = loudness;
        _pages = pages;
        _style = style;
        _script = script;
        _format = format;
        _withMusic = withMusic && script.HasMusic;
        Timeline = new ShowTimeline(script);
    }

    public ShowTimeline Timeline { get; }

    /// <summary>How many songs could not be decoded and are missing from the soundtrack (known after saving).</summary>
    public int SongsMissing { get; private set; }

    /// <summary>Seconds of sound the encoder received, and how many sound tracks the saved file holds (-1 unknown); only with music.</summary>
    public double SoundSeconds { get; private set; }

    public int SoundTracksInFile { get; private set; } = -1;

    public bool HasMusic => _withMusic;

    public int FrameCount => _format.FrameCount(Timeline.Length);

    /// <summary>The photo (counted from 1) a frame belongs to, for progress texts.</summary>
    public int SlideAt(int frame) => Timeline.At(_format.FrameTime(frame)).Index + 1;

    public async Task SaveAsync(string path, IProgress<int>? progress, CancellationToken cancel)
    {
        using var images = new SlideImages(CanvasDevice.GetSharedDevice(), _format.Width, _format.Height);
        using var thumbs = new SlideImages(CanvasDevice.GetSharedDevice(), Math.Max(2, _format.Width / 3), Math.Max(2, _format.Height / 3), 24);
        using var renderer = new ShowRenderer(Timeline, images, _format, _style, thumbs, _pages is null ? null : _pages.FrameAsync);
        // The soundtrack: the songs (if wanted) and the sound of the video clips in the show, the music quiet under them.
        var hasClips = _script.Steps.Any(step => step.Slide.IsVideo);
        var audio = _withMusic || hasClips ? AudioMix.For(_withMusic ? _script : _script with { Songs = [] }, path =>
        {
            var clip = PcmDecoder.Decode(path);
            if (clip is null)
                SongsMissing++;
            return clip;
        }, 0.8, hasClips ? path => PcmDecoder.Decode(path) : null, _loudness) : null;
        App.Trace($"save video: {_script.Steps.Count} slides, {Timeline.Length.TotalSeconds:0} s, songs {(_withMusic ? _script.Songs.Count : 0)}");
        // Which moves the show used and which of them the video draws as the player does (the others come out as a plain fade).
        var moves = _script.Steps.GroupBy(step => step.Transition.Key).Select(g => (Key: g.Key, Count: g.Count())).ToList();
        App.Trace("save video moves: " + string.Join(", ", moves.Select(m => $"{m.Key} x{m.Count}{(ShowRenderer.IsDrawn(m.Key, _pages is not null) ? "" : " (plain fade)")}")));
        if (_script.Departure is not null)
            App.Trace($"save video: flight from home {_script.Departure.Length.TotalSeconds:0.0} s");
        App.Trace($"save video names: {_script.Steps.Count(step => step.Names is not null)} slides with names");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var encoder = new VideoEncoder(_format, Timeline.Length, renderer.RenderAsync, audio, renderer.SameAsLast);
        await encoder.SaveAsync(path, progress, cancel);
        if (_pages is not null)
            App.Trace($"save video page moves: {_pages.FailedMoves} could not be built");
        App.Trace($"save video done: {FrameCount} frames in {clock.Elapsed.TotalSeconds:0} s, {renderer.StillFrames} of them a photo standing still (not drawn again)");
        if (audio is not null)
        {
            SoundSeconds = encoder.SoundSeconds;
            try
            {
                var clip = await Windows.Media.Editing.MediaClip.CreateFromFileAsync(await Windows.Storage.StorageFile.GetFileFromPathAsync(path));
                SoundTracksInFile = clip.EmbeddedAudioTracks.Count;
            }
            catch (Exception ex)
            {
                App.Trace("video sound: could not look into the saved file: " + ex.Message);
                SoundTracksInFile = -1; // unknown
            }
            App.Trace($"video sound: {SoundTracksInFile} sound track(s) in the file, {SoundSeconds:0.0} s given, {SongsMissing} song(s) not read");
        }
    }
}
