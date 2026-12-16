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
    public async Task<float[]?> DecodeAsync(string path, CancellationToken cancel)
    {
        var temp = Path.Combine(Path.GetTempPath(), "HolidayPhotoGallery-beats-" + Guid.NewGuid().ToString("N") + ".wav");
        try
        {
            var source = await StorageFile.GetFileFromPathAsync(path);
            var folder = await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(temp)!);
            var target = await folder.CreateFileAsync(Path.GetFileName(temp), CreationCollisionOption.ReplaceExisting);
            var profile = MediaEncodingProfile.CreateWav(AudioEncodingQuality.Medium);
            profile.Audio = AudioEncodingProperties.CreatePcm(BeatSampleRate, 1, 16);
            var prepared = await new MediaTranscoder().PrepareFileTranscodeAsync(source, target, profile);
            if (!prepared.CanTranscode)
            {
                App.Trace($"beats: can't read {path}: {prepared.FailureReason}");
                return null;
            }
            await prepared.TranscodeAsync().AsTask(cancel);
            var bytes = await File.ReadAllBytesAsync(temp, cancel);
            return WavReader.Read(bytes) is { } wav ? WavReader.Resample(wav.Samples, wav.SampleRate, BeatSampleRate) : null;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or IOException or UnauthorizedAccessException
                                       or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            App.Trace($"beats: can't read {path}: {ex.Message}");
            return null;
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

    private const int BeatSampleRate = LogMelSpectrogram.SampleRate;
}
