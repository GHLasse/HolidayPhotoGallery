namespace PhotoGallery.Core.Music;

/// <summary>Finds the mood fingerprint of the songs in the music index that don't have one yet, one song at a time.</summary>
public static class MoodScanner
{
    /// <summary>
    /// For each playable song without a fingerprint: decodes it at 48 kHz and saves what <paramref name="embed"/> says.
    /// A song that can't be read gets an empty fingerprint saved, so it isn't tried again until the file changes.
    /// <paramref name="beforeFile"/> runs before each song (the app waits its turn among the background jobs there).
    /// Returns how many songs were done.
    /// </summary>
    public static async Task<int> ScanAsync(MusicIndex index, Func<float[], CancellationToken, float[]?> embed, IAudioDecoder decoder,
        Func<Task<IDisposable?>>? beforeFile = null, Action<int, int>? progress = null, CancellationToken cancel = default)
    {
        var todo = index.GetWithoutMood();
        var n = 0;
        foreach (var track in todo)
        {
            cancel.ThrowIfCancellationRequested();
            n++;
            progress?.Invoke(n, todo.Count);
            using var turn = beforeFile is null ? null : await beforeFile();
            float[]? vector = null;
            try
            {
                var samples = await decoder.DecodeAsync(track.Path, ClapWindows.SampleRate, cancel);
                if (samples is { Length: > 0 })
                    vector = await Task.Run(() => embed(samples, cancel), cancel);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Microsoft.ML.OnnxRuntime.OnnxRuntimeException)
            {
                vector = null;
            }
            index.SaveMood(track, vector ?? []);
        }
        return n;
    }
}
