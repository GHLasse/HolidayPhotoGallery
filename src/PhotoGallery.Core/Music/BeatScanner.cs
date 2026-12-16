namespace PhotoGallery.Core.Music;

/// <summary>Turns a music file into a mono signal at 22,050 Hz (-1 to 1), or null when it can't be read. The app does this with Windows' own codecs.</summary>
public interface IAudioDecoder
{
    Task<float[]?> DecodeAsync(string path, CancellationToken cancel);

    /// <summary>The same at another sample rate (the mood model wants 48,000 Hz). A decoder that can't do this gives its own rate's signal resampled.</summary>
    async Task<float[]?> DecodeAsync(string path, int sampleRate, CancellationToken cancel) =>
        await DecodeAsync(path, cancel) is { } samples ? BeatWav.Resample(samples, LogMelSpectrogram.SampleRate, sampleRate) : null;
}

/// <summary>Finds the beats of the songs in the music index that don't have them yet, one song at a time.</summary>
public static class BeatScanner
{
    /// <summary>
    /// For each playable song without beats: decodes it, finds its beats and saves them. A song that can't be decoded
    /// or has no steady pulse gets an empty answer saved, so it isn't tried again until the file changes.
    /// <paramref name="beforeFile"/> runs before each song (the app waits its turn among the background jobs there);
    /// <paramref name="progress"/> gets (song being looked at, songs to do in all). Returns how many songs were done.
    /// </summary>
    public static async Task<int> ScanAsync(MusicIndex index, Func<float[], CancellationToken, BeatGrid> analyze, IAudioDecoder decoder,
        Func<Task<IDisposable?>>? beforeFile = null, Action<int, int>? progress = null, CancellationToken cancel = default)
    {
        index.ForgetEmptyBeatsOnce("decoder-2"); // songs that could not be read before the tolerant decoder get a second chance
        var todo = index.GetWithoutBeats();
        var n = 0;
        foreach (var track in todo)
        {
            cancel.ThrowIfCancellationRequested();
            n++;
            progress?.Invoke(n, todo.Count);
            using var turn = beforeFile is null ? null : await beforeFile();
            BeatGrid grid;
            try
            {
                var samples = await decoder.DecodeAsync(track.Path, cancel);
                grid = samples is { Length: > 0 } ? await Task.Run(() => analyze(samples, cancel), cancel) : new BeatGrid([], []);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Microsoft.ML.OnnxRuntime.OnnxRuntimeException)
            {
                grid = new BeatGrid([], []);
            }
            index.SaveBeats(track, grid);
        }
        return n;
    }
}
