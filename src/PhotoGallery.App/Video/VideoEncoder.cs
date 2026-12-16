using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.Graphics.Canvas;
using PhotoGallery.Core.Video;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;
using Windows.Storage.Streams;

namespace PhotoGallery.App.Video;

/// <summary>
/// Turns a series of frames into an MP4 (H.264) with Windows' own media foundation: a <see cref="MediaStreamSource"/>
/// hands over raw BGRA frames when the transcoder asks for them, and <see cref="MediaTranscoder"/> encodes them (on the
/// graphics card where there is a hardware encoder). No FFmpeg and no extra codec. Frames are made on demand, one at a
/// time, so the memory used does not grow with the length of the show.
/// </summary>
public sealed class VideoEncoder
{
    /// <summary>Makes the picture for a frame. It is called in order, from frame 0, and may take a while (it is awaited).</summary>
    public delegate Task RenderFrame(int frame, TimeSpan time, CanvasRenderTarget target);

    private readonly VideoFormat _format;
    private readonly int _frames;
    private readonly RenderFrame _render;
    private readonly Func<TimeSpan, bool>? _sameAsLast;
    private byte[]? _lastBytes;
    private readonly AudioMix? _audio;

    /// <param name="audio">The soundtrack, or null for a silent video.</param>
    public VideoEncoder(VideoFormat format, TimeSpan length, RenderFrame render, AudioMix? audio = null, Func<TimeSpan, bool>? sameAsLast = null)
    {
        _audio = audio;
        _format = format;
        _frames = format.FrameCount(length);
        _render = render;
        _sameAsLast = sameAsLast;
    }

    public int FrameCount => _frames;

    /// <summary>Saves the video to <paramref name="path"/>. <paramref name="progress"/> gets the frame being made (1-based).</summary>
    /// <summary>How much sound was given to the encoder (known after saving).</summary>
    public double SoundSeconds { get; private set; }

    public async Task SaveAsync(string path, IProgress<int>? progress, CancellationToken cancel)
    {
        var device = CanvasDevice.GetSharedDevice();
        var target = new CanvasRenderTarget(device, _format.Width, _format.Height, 96);
        var next = 0;
        // A frame being made may not outlive the render target: when saving ends (done, failed or cancelled) the target is
        // only disposed once the frame in progress is finished, or the app crashed on Cancel (Lasse 2026-12-16).
        var gate = new SemaphoreSlim(1, 1);
        var closed = false;

        var props = VideoEncodingProperties.CreateUncompressed(MediaEncodingSubtypes.Bgra8, (uint)_format.Width, (uint)_format.Height);
        props.FrameRate.Numerator = (uint)_format.Fps;
        props.FrameRate.Denominator = 1;
        var source = new MediaStreamSource(new VideoStreamDescriptor(props))
        {
            BufferTime = TimeSpan.Zero,
            Duration = _format.FrameTime(_frames),
            CanSeek = false,
        };
        if (_audio is not null)
            source.AddStreamDescriptor(new AudioStreamDescriptor(AudioEncodingProperties.CreatePcm((uint)AudioMix.SampleRate, (uint)AudioMix.Channels, 16)));
        var audioNext = 0L;
        var audioLock = new object();
        source.SampleRequested += async (_, args) =>
        {
            var deferral = args.Request.GetDeferral();
            if (args.Request.StreamDescriptor is AudioStreamDescriptor && _audio is not null)
            {
                // The sound comes in pieces of about 0.1 s, made off the UI thread (a song is decoded when its turn comes).
                try
                {
                    if (cancel.IsCancellationRequested)
                    {
                        args.Request.Sample = null;
                        return;
                    }
                    const int pieceFrames = 4410;
                    var (first, count, bytes) = await Task.Run(() =>
                    {
                        lock (audioLock)
                        {
                            var firstFrame = audioNext;
                            var buffer = new short[pieceFrames * AudioMix.Channels];
                            var made = _audio.Render(firstFrame, pieceFrames, buffer);
                            audioNext += made;
                            var data = new byte[made * AudioMix.Channels * 2];
                            System.Buffer.BlockCopy(buffer, 0, data, 0, data.Length);
                            return (firstFrame, made, data);
                        }
                    });
                    if (count == 0)
                    {
                        args.Request.Sample = null; // the end of the sound
                        return;
                    }
                    var audioSample = MediaStreamSample.CreateFromBuffer(bytes.AsBuffer(), AudioMix.TimeOf(first));
                    audioSample.Duration = AudioMix.TimeOf(first + count) - AudioMix.TimeOf(first);
                    args.Request.Sample = audioSample;
                }
                catch (Exception ex)
                {
                    App.Trace("video sound: " + ex);
                    args.Request.Sample = null;
                    _error = ex;
                }
                finally
                {
                    deferral.Complete();
                }
                return;
            }
            await gate.WaitAsync();
            try
            {
                if (closed || next >= _frames || cancel.IsCancellationRequested)
                {
                    args.Request.Sample = null;   // the end of the stream
                    return;
                }
                var frame = next++;
                var time = _format.FrameTime(frame);
                // A photo standing still gives the same picture frame after frame: it is neither drawn nor turned again.
                if (_lastBytes is null || _sameAsLast?.Invoke(time) != true)
                {
                    await _render(frame, time, target);
                    _lastBytes = BottomUp(target.GetPixelBytes(), _format.Width * 4);
                }
                var sample = MediaStreamSample.CreateFromBuffer(_lastBytes.AsBuffer(), time);
                sample.Duration = _format.FrameTime(frame + 1) - time;
                args.Request.Sample = sample;
                progress?.Report(frame + 1);
            }
            catch (Exception ex)
            {
                App.Trace("video frame: " + ex);
                args.Request.Sample = null;
                _error = ex;
            }
            finally
            {
                gate.Release();
                deferral.Complete();
            }
        };

        var profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD1080p);
        profile.Audio = _audio is null ? null : AudioEncodingProperties.CreateAac((uint)AudioMix.SampleRate, (uint)AudioMix.Channels, 192_000);
        profile.Video.Width = (uint)_format.Width;
        profile.Video.Height = (uint)_format.Height;
        profile.Video.Bitrate = _format.BitRate;
        profile.Video.FrameRate.Numerator = (uint)_format.Fps;
        profile.Video.FrameRate.Denominator = 1;

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var folder = await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(path)!);
        var file = await folder.CreateFileAsync(Path.GetFileName(path), CreationCollisionOption.ReplaceExisting);
        try
        {
            try
            {
                using var stream = await file.OpenAsync(FileAccessMode.ReadWrite);
                var transcoder = new MediaTranscoder { HardwareAccelerationEnabled = true };
                var prepared = await transcoder.PrepareMediaStreamSourceTranscodeAsync(source, stream, profile);
                if (!prepared.CanTranscode)
                    throw new InvalidOperationException("The video could not be prepared: " + prepared.FailureReason);
                await prepared.TranscodeAsync().AsTask(cancel);
                if (_audio is not null)
                    SoundSeconds = AudioMix.TimeOf(audioNext).TotalSeconds;
                if (_audio is not null)
                    App.Trace($"video sound: {AudioMix.TimeOf(audioNext).TotalSeconds:0.0} s of sound given to the encoder");
                if (_error is { } error)
                    throw new InvalidOperationException("A frame could not be made: " + error.Message, error);
            }
            finally
            {
                // Wait for the frame in progress, then let no further one start.
                await gate.WaitAsync();
                closed = true;
                target.Dispose();
                gate.Release();
            }
        }
        catch
        {
            try { await file.DeleteAsync(); } catch (Exception) { /* a half-written file is left behind at worst */ }
            throw;
        }
    }

    /// <summary>
    /// The media pipeline reads uncompressed BGRA from the bottom row up (the usual bitmap order), while Win2D hands over
    /// the top row first; without turning the rows the picture came out upside down (Lasse 2026-12-15).
    /// </summary>
    private static byte[] BottomUp(byte[] topDown, int stride)
    {
        var result = new byte[topDown.Length];
        var rows = topDown.Length / stride;
        for (var row = 0; row < rows; row++)
            System.Buffer.BlockCopy(topDown, row * stride, result, (rows - 1 - row) * stride, stride);
        return result;
    }

    private Exception? _error;
}
