using PhotoGallery.Core.Video;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;
using Windows.Storage.Streams;

namespace PhotoGallery.App.Video;

/// <summary>Decodes a song (MP3, AAC, FLAC, …) with Windows' own codecs into the soundtrack's format: 16-bit stereo at 44.1 kHz.</summary>
public static class PcmDecoder
{
    public static async Task<PcmClip?> DecodeAsync(string path)
    {
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            var stream = new InMemoryRandomAccessStream();
            // Windows may refuse a profile that is changed too much ("Unknown"): the plain WAV profile first (the reader brings
            // any rate to the mix format), then the one with the mix format asked for, then a temporary file instead of memory.
            var done = false;
            for (var attempt = 0; attempt < 3 && !done; attempt++)
            {
                var profile = MediaEncodingProfile.CreateWav(AudioEncodingQuality.High);
                if (attempt == 1)
                {
                    profile.Audio.SampleRate = AudioMix.SampleRate;
                    profile.Audio.ChannelCount = AudioMix.Channels;
                    profile.Audio.BitsPerSample = 16;
                }
                try
                {
                    if (attempt < 2)
                    {
                        stream.Dispose();
                        stream = new InMemoryRandomAccessStream();
                        using var source = await file.OpenAsync(FileAccessMode.Read);
                        var prepared = await new MediaTranscoder().PrepareStreamTranscodeAsync(source, stream, profile);
                        if (!prepared.CanTranscode)
                        {
                            App.Trace($"decode {Path.GetFileName(path)}: attempt {attempt + 1} refused: {prepared.FailureReason}");
                            continue;
                        }
                        await prepared.TranscodeAsync();
                    }
                    else
                    {
                        var folder = await StorageFolder.GetFolderFromPathAsync(Path.GetTempPath().TrimEnd('\\', '/'));
                        var temp = await folder.CreateFileAsync("hpg-song-" + Guid.NewGuid().ToString("N") + ".wav", CreationCollisionOption.ReplaceExisting);
                        try
                        {
                            var prepared = await new MediaTranscoder().PrepareFileTranscodeAsync(file, temp, profile);
                            if (!prepared.CanTranscode)
                            {
                                App.Trace($"decode {Path.GetFileName(path)}: attempt 3 refused: {prepared.FailureReason}");
                                continue;
                            }
                            await prepared.TranscodeAsync();
                            stream.Dispose();
                            stream = new InMemoryRandomAccessStream();
                            using var input = await temp.OpenAsync(FileAccessMode.Read);
                            await RandomAccessStream.CopyAsync(input, stream);
                        }
                        finally
                        {
                            try { await temp.DeleteAsync(); } catch { }
                        }
                    }
                    done = true;
                }
                catch (Exception ex)
                {
                    App.Trace($"decode {Path.GetFileName(path)}: attempt {attempt + 1} failed: {ex.Message}");
                }
            }
            if (!done)
                return null;
            stream.Seek(0);
            using var _ = stream;
            var bytes = new byte[stream.Size];
            using (var reader = new DataReader(stream))
            {
                await reader.LoadAsync((uint)stream.Size);
                reader.ReadBytes(bytes);
            }
            var clip = WavReader.Parse(bytes);
            App.Trace(clip is null
                ? $"decode {Path.GetFileName(path)}: the converted sound is not 16-bit PCM ({bytes.Length} bytes)"
                : $"decode {Path.GetFileName(path)}: {clip.Length.TotalSeconds:0.0} s");
            return clip;
        }
        catch (Exception ex)
        {
            App.Trace($"decode {Path.GetFileName(path)}: {ex.Message}");
            return null;
        }
    }

    /// <summary>For the sound mix, which asks for a song on its own thread (never the UI thread).</summary>
    public static PcmClip? Decode(string path) => Task.Run(() => DecodeAsync(path)).GetAwaiter().GetResult();
}
