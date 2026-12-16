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
            var profile = MediaEncodingProfile.CreateWav(AudioEncodingQuality.High);
            profile.Audio.SampleRate = AudioMix.SampleRate;
            profile.Audio.ChannelCount = AudioMix.Channels;
            profile.Audio.BitsPerSample = 16;
            using var source = await file.OpenAsync(FileAccessMode.Read);
            using var stream = new InMemoryRandomAccessStream();
            var prepared = await new MediaTranscoder().PrepareStreamTranscodeAsync(source, stream, profile);
            if (!prepared.CanTranscode)
            {
                App.Trace($"decode {Path.GetFileName(path)}: {prepared.FailureReason}");
                return null;
            }
            await prepared.TranscodeAsync();
            stream.Seek(0);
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
