using PhotoGallery.Core.Music;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;

namespace PhotoGallery.App;

/// <summary>
/// Reads a song with Windows' own codecs (MP3, AAC, FLAC, WMA and what else Windows can play) by converting it to a
/// mono 22,050 Hz WAV in the temp folder, which is read and deleted at once. The song itself is only read.
/// </summary>
public sealed class WindowsAudioDecoder : IAudioDecoder
{
    public Task<float[]?> DecodeAsync(string path, CancellationToken cancel) => DecodeAsync(path, BeatSampleRate, cancel);

    public async Task<float[]?> DecodeAsync(string path, int sampleRate, CancellationToken cancel)
    {
        string? last = null;
        try
        {
            var source = await StorageFile.GetFileFromPathAsync(path);
            var folder = await StorageFolder.GetFolderFromPathAsync(Path.GetTempPath().TrimEnd('\\', '/'));
            // Windows may refuse a profile that is changed too much ("Unknown", e.g. for AAC in .m4a): the plain WAV profile
            // first (the reader brings any rate and channels to mono 22,050 Hz), then the song's rate in mono, then 44.1 kHz stereo.
            for (var attempt = 0; attempt < 3; attempt++)
            {
                cancel.ThrowIfCancellationRequested();
                var temp = Path.Combine(Path.GetTempPath(), "HolidayPhotoGallery-beats-" + Guid.NewGuid().ToString("N") + ".wav");
                try
                {
                    var target = await folder.CreateFileAsync(Path.GetFileName(temp), CreationCollisionOption.ReplaceExisting);
                    var profile = MediaEncodingProfile.CreateWav(AudioEncodingQuality.Medium);
                    if (attempt == 1)
                        profile.Audio = AudioEncodingProperties.CreatePcm((uint)sampleRate, 1, 16);
                    else if (attempt == 2)
                        profile.Audio = AudioEncodingProperties.CreatePcm(44100, 2, 16);
                    var prepared = await new MediaTranscoder().PrepareFileTranscodeAsync(source, target, profile);
                    if (!prepared.CanTranscode)
                    {
                        last = prepared.FailureReason.ToString();
                        continue;
                    }
                    await prepared.TranscodeAsync().AsTask(cancel);
                    var bytes = await File.ReadAllBytesAsync(temp, cancel);
                    if (BeatWav.Read(bytes) is { } wav)
                        return BeatWav.Resample(wav.Samples, wav.SampleRate, sampleRate);
                    last = "the converted sound is not a WAV the beat finder reads";
                }
                catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or IOException or UnauthorizedAccessException
                                               or ArgumentException or InvalidOperationException or NotSupportedException)
                {
                    last = ex.Message;
                }
                finally
                {
                    try
                    {
                        File.Delete(temp);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // left behind in the temp folder: Windows cleans it up
                    }
                }
            }
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or IOException or UnauthorizedAccessException
                                       or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            last = ex.Message;
        }
        // only when every way failed
        App.Trace($"beats: can't read {path}: {last}");
        return null;
    }

    private const int BeatSampleRate = LogMelSpectrogram.SampleRate;
}
