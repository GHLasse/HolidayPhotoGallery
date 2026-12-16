using Microsoft.Graphics.Canvas;
using PhotoGallery.Core.Video;

namespace PhotoGallery.App.Video;

/// <summary>Saves a recorded show (<see cref="ShowScript"/>) as an MP4: the timeline, the slide drawing, the sound and the encoder together.</summary>
public sealed class ShowVideoExport
{
    private readonly ShowScript _script;
    private readonly VideoFormat _format;
    private readonly bool _withMusic;

    public ShowVideoExport(ShowScript script, VideoFormat format, bool withMusic)
    {
        _script = script;
        _format = format;
        _withMusic = withMusic && script.HasMusic;
        Timeline = new ShowTimeline(script);
    }

    public ShowTimeline Timeline { get; }

    /// <summary>How many songs could not be decoded and are missing from the soundtrack (known after saving).</summary>
    public int SongsMissing { get; private set; }

    public bool HasMusic => _withMusic;

    public int FrameCount => _format.FrameCount(Timeline.Length);

    /// <summary>The photo (counted from 1) a frame belongs to, for progress texts.</summary>
    public int SlideAt(int frame) => Timeline.At(_format.FrameTime(frame)).Index + 1;

    public async Task SaveAsync(string path, IProgress<int>? progress, CancellationToken cancel)
    {
        using var images = new SlideImages(CanvasDevice.GetSharedDevice(), _format.Width, _format.Height);
        using var renderer = new ShowRenderer(Timeline, images, _format);
        var audio = _withMusic ? AudioMix.For(_script, path =>
        {
            var clip = PcmDecoder.Decode(path);
            if (clip is null)
                SongsMissing++;
            return clip;
        }) : null;
        App.Trace($"save video: {_script.Steps.Count} slides, {Timeline.Length.TotalSeconds:0} s, songs {(_withMusic ? _script.Songs.Count : 0)}");
        var encoder = new VideoEncoder(_format, Timeline.Length, renderer.RenderAsync, audio);
        await encoder.SaveAsync(path, progress, cancel);
    }
}
