namespace PhotoGallery.Core.Library;

/// <summary>
/// For files the app has just written: a virus scanner or the search index may open a new file for a moment, and Windows
/// then refuses to overwrite, move or delete it. That is over in a blink, so it is tried again for a few seconds
/// instead of failing the user's save.
/// </summary>
public static class BusyFile
{
    private const int SharingViolation = unchecked((int)0x80070020), LockViolation = unchecked((int)0x80070021);
    private static readonly int[] s_waits = [50, 100, 200, 400, 800, 1600];

    /// <summary>Whether the file was refused because something else has it open right now.</summary>
    public static bool IsBusy(Exception exception) => exception is IOException { HResult: SharingViolation or LockViolation };

    /// <summary>Does <paramref name="action"/>, again after a short wait while the file is in use by something else.</summary>
    public static async Task RetryAsync(Action action, CancellationToken cancellationToken = default)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (IOException ex) when (attempt < s_waits.Length && IsBusy(ex))
            {
                await Task.Delay(s_waits[attempt], cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Deletes a temporary file, and never throws: clearing up must not hide why a save failed, nor fail one that worked.
    /// </summary>
    public static async Task DeleteTemporaryAsync(string path)
    {
        try
        {
            await RetryAsync(() => File.Delete(path)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Still in use: a hidden leftover is better than a failed save.
        }
    }
}
