using System.Runtime.CompilerServices;
using PhotoGallery.Core.ExifTool;
using PhotoGallery.Core.Metadata;

namespace PhotoGallery.Core.Library;

/// <summary>What became of one file's save.</summary>
/// <param name="Path">The file.</param>
/// <param name="Photo">What the file holds now (the edit, or after a failure what it had before); null when it could not be read back.</param>
/// <param name="Error">Why the save failed, or null.</param>
public sealed record WriteResult(string Path, IndexedPhoto? Photo, Exception? Error);

/// <summary>
/// Writes edits into many files at once (Lasse 2026-12-07: ratings, flags, dates, places and people on 1,000+
/// photos should save as fast as tags do). Files are written side by side, as many as ExifTool has processes to
/// spare, and read back in groups with one read and one index update per group instead of one per file.
/// </summary>
public static class BatchWriter
{
    /// <summary>How many files are written side by side: one ExifTool process stays free for the app's own reads.</summary>
    public static int SideBySide(ExifToolProcess exifTool) => Math.Max(1, exifTool.Lanes - 1);

    /// <summary>Files per group: enough to keep every process busy, few enough to show progress often.</summary>
    public static int GroupSize(int sideBySide) => Math.Clamp(sideBySide * 6, 8, 32);

    /// <summary>
    /// Writes the edits group by group and yields each group's results once it is written and read back, so
    /// the caller can show them (and stop between groups). Edits that change nothing are passed over.
    /// </summary>
    public static async IAsyncEnumerable<IReadOnlyList<WriteResult>> WriteAsync(
        PhotoMetadataService metadata, LibraryIndexer indexer,
        IReadOnlyList<(string Path, MetadataChanges Changes)> edits, int sideBySide,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var real = edits.Where(e => !e.Changes.IsEmpty).ToList();
        foreach (var group in real.Chunk(GroupSize(sideBySide)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return await WriteGroupAsync(metadata, indexer, group, sideBySide, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Writes one group of files side by side, then reads them all back with one read.</summary>
    public static async Task<IReadOnlyList<WriteResult>> WriteGroupAsync(
        PhotoMetadataService metadata, LibraryIndexer indexer,
        IReadOnlyList<(string Path, MetadataChanges Changes)> edits, int sideBySide,
        CancellationToken cancellationToken = default)
    {
        var errors = new Exception?[edits.Count];
        using (var slots = new SemaphoreSlim(Math.Max(1, sideBySide)))
        {
            // Off the caller's thread: the window stays free while the group is written.
            await Task.WhenAll(edits.Select((edit, i) => Task.Run(async () =>
            {
                await slots.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    await metadata.WriteAsync(edit.Path, edit.Changes, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is ExifToolException or IOException or UnauthorizedAccessException or NotSupportedException)
                {
                    errors[i] = ex;
                }
                finally
                {
                    slots.Release();
                }
            }, cancellationToken))).ConfigureAwait(false);
        }

        IReadOnlyDictionary<string, IndexedPhoto?> now;
        try
        {
            now = await Task.Run(() => indexer.RefreshFilesAsync([.. edits.Select(e => e.Path)], cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ExifToolException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            now = new Dictionary<string, IndexedPhoto?>();
        }
        return [.. edits.Select((e, i) => new WriteResult(e.Path, now.TryGetValue(e.Path, out var photo) ? photo : null, errors[i]))];
    }
}
