using PhotoGallery.Core.ExifTool;
using PhotoGallery.Core.Library;
using PhotoGallery.Core.Metadata;
using static PhotoGallery.Core.Localization.Strings;

namespace PhotoGallery.App.ViewModels;

/// <summary>
/// The info pane's edits are saved in the background, one after another (Lasse 2026-11-02): the photos show
/// the new details at once, the pane moves on to the next selection straight away, and the files are written
/// behind it. Nothing waits for a save, and no edit can land on photos that are no longer selected.
/// </summary>
public sealed partial class MainViewModel
{
    // One save the user made: reported ("Saved 64 photos" with Undo) once all its files are written.
    private sealed record SaveJob(IReadOnlyList<(PhotoItemViewModel Item, MetadataChanges Changes)>? Undo);

    // Only files the edit changes are queued, and a file still waiting takes a later edit into the same write
    // (Lasse 2026-12-01: removing a tag from 2,500 photos wrote all 2,500, even the 2,436 without it).
    private readonly WriteQueue<PhotoItemViewModel, SaveJob> _saveQueue = new();
    private TaskCompletionSource? _savesDone;

    /// <summary>Edits still waiting to be written into their files.</summary>
    public bool HasPendingSaves => _savesDone is not null;

    /// <summary>Finishes once every queued edit is written (at once when there are none).</summary>
    public Task WaitForSavesAsync() => _savesDone?.Task ?? Task.CompletedTask;

    /// <summary>
    /// Shows the edits on the photos now and writes them into the files in the background. Edits that change
    /// nothing on their photo are dropped.
    /// </summary>
    private void QueueSave(
        IReadOnlyList<(PhotoItemViewModel Item, MetadataChanges Changes)> edits,
        IReadOnlyList<(PhotoItemViewModel Item, MetadataChanges Changes)>? undo)
    {
        var real = edits.Select(e => (e.Item, Changes: PhotoEdits.WhatChanges(e.Item.Photo, e.Changes)))
                        .Where(e => !e.Changes.IsEmpty).ToList();
        if (real.Count == 0)
            return;
        // Thousands of photos change here at once; the info pane shows them once, not as each one changes.
        using (Editor.HoldReloads())
        {
            foreach (var (item, changes) in real)
                item.Photo = Applied(item.Photo, changes);
        }
        _saveQueue.Add(new SaveJob(undo), real.Select(e => (e.Item, e.Item.Path, e.Changes)));
        if (_savesDone is null)
        {
            _savesDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _ = RunSaveQueueAsync();
        }
    }

    // The photo as it will be once the edit is written.
    private static IndexedPhoto Applied(IndexedPhoto photo, MetadataChanges changes) => photo with
    {
        Caption = changes.Caption is null ? photo.Caption : changes.Caption.Length == 0 ? null : changes.Caption,
        Rating = changes.Rating ?? photo.Rating,
        Flagged = changes.Flagged ?? (changes.Rejected == true ? false : photo.Flagged),
        Rejected = changes.Rejected ?? photo.Rejected,
        Tags = changes.Tags ?? photo.Tags,
        AutoTags = changes.AutoTags ?? (changes.Tags is { } tags ? photo.AutoTags.Where(t => tags.Contains(t, StringComparer.OrdinalIgnoreCase)).ToList() : photo.AutoTags),
        DateTaken = changes.DateTaken ?? photo.DateTaken,
        Direction = changes.Direction ?? photo.Direction,
    };

    // Files are written side by side and read back a group at a time (Lasse 2026-12-07).
    private async Task RunSaveQueueAsync()
    {
        try
        {
            var sideBySide = _exifTool is null ? 1 : BatchWriter.SideBySide(_exifTool);
            var saved = 0;
            while (_saveQueue.TakeBatch(BatchWriter.GroupSize(sideBySide)) is { Count: > 0 } group)
            {
                ShowBackground("saving", ProgressLabel.Of(Tr("Saving details"), JobProgress.FromLeft(saved, _saveQueue.Count + group.Count)));
                saved += group.Count;
                IReadOnlyList<WriteResult> results;
                if (_metadata is not null && _indexer is not null)
                {
                    results = await BatchWriter.WriteGroupAsync(_metadata, _indexer,
                        ((string, MetadataChanges)[])[.. group.Select(g => (g.Path, g.Changes with { SyncOtherDates = g.Changes.DateTaken is not null && _settings.KeepDatesInSync }))],
                        sideBySide);
                }
                else
                {
                    results = (WriteResult[])[.. group.Select(g => new WriteResult(g.Path, null, null))];
                }

                // Thousands of photos change here; the info pane shows them once per group, not as each one changes.
                using (Editor.HoldReloads())
                {
                    for (var i = 0; i < group.Count; i++)
                    {
                        var (item, path, _) = group[i];
                        var result = results[i];
                        if (result.Error is { } ex)
                            App.Trace($"Saving {path}: {ex.Message}");
                        // What the file holds now (the edit, or after a failure what it had before), unless another
                        // edit of it is waiting: then the photo keeps showing that one.
                        if (result.Photo is { } updated && !_saveQueue.IsWaiting(path))
                            item.Photo = updated;
                        foreach (var (job, count, failures) in _saveQueue.Done(path, result.Error is { } e ? FailureLine(item.FileName, e) : null))
                            ReportSave(job, count, failures);
                    }
                }
                if (_saveQueue.Count == 0)
                {
                    ShowBackground("saving", null);
                    FlagsChanged?.Invoke();
                    await RefreshTagsAsync(); // the tag list and counts, once the queue is empty
                    StartBackgroundJobsSoon(); // e.g. the fingerprints follow the files' new times
                }
            }
        }
        finally
        {
            ShowBackground("saving", null);
            var done = _savesDone;
            _savesDone = null;
            done?.TrySetResult();
            // Queued while the last write was finishing.
            if (_saveQueue.Count > 0)
            {
                _savesDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _ = RunSaveQueueAsync();
            }
        }
    }

    /// <summary>
    /// Changes many files that must be read first (people, tag renames…) behind a progress line, with Stop (Lasse
    /// 2026-12-07): each group of files is read with one read, written side by side and read back with one read,
    /// instead of a read, a write and another read one file after another. <paramref name="change"/> gets each
    /// file's metadata as it is in the file and returns the edit, or null to leave the file alone. Returns the
    /// files that changed and what failed. A <paramref name="tagJob"/> shows its progress in Settings › Tags.
    /// </summary>
    private async Task<(List<string> Changed, List<string> Failures)> RewriteFilesAsync(
        IReadOnlyList<string> paths, Func<string, PhotoMetadata, MetadataChanges?> change, Func<int, int, string> doing,
        bool tagJob = false)
    {
        var failures = new List<string>();
        var changed = new List<string>();
        if (_metadata is null || _indexer is null || _exifTool is null || paths.Count == 0)
            return (changed, failures);
        var sideBySide = BatchWriter.SideBySide(_exifTool);
        var done = 0;
        await WaitForSavesAsync(); // the info pane's edits are in the files first
        IsBusy = true;
        try
        {
            foreach (var group in paths.Chunk(BatchWriter.GroupSize(sideBySide)))
            {
                if (_stopRequested)
                    break; // Stop in the progress details: what is done stays done
                StatusText = doing(done + 1, paths.Count);
                if (tagJob)
                    TagJobPercent = 100.0 * done / paths.Count; // Settings › Tags shows how far it has got
                done += group.Length;
                IReadOnlyDictionary<string, PhotoMetadata> current;
                try
                {
                    current = await _metadata.ReadAsync(group);
                }
                catch (Exception ex) when (ex is ExifToolException or IOException or System.Text.Json.JsonException)
                {
                    failures.AddRange(group.Select(p => FailureLine(Path.GetFileName(p), ex)));
                    continue;
                }
                var edits = new List<(string Path, MetadataChanges Changes)>();
                foreach (var path in group)
                {
                    if (!current.TryGetValue(path, out var metadata))
                        failures.Add(Tr("Could not read metadata from {0}.", Path.GetFileName(path)));
                    else if (change(path, metadata) is { IsEmpty: false } edit)
                        edits.Add((path, edit));
                }
                var results = await BatchWriter.WriteGroupAsync(_metadata, _indexer, edits, sideBySide);
                using (Editor.HoldReloads())
                {
                    foreach (var result in results)
                    {
                        ShowRefreshed(result.Path, result.Photo);
                        if (result.Error is { } ex)
                            failures.Add(FailureLine(Path.GetFileName(result.Path), ex));
                        else
                            changed.Add(result.Path);
                    }
                }
            }
        }
        finally
        {
            IsBusy = false;
            if (tagJob)
                TagJobPercent = null;
            StatusText = _countText;
        }
        return (changed, failures);
    }

    // "Saved 64 photos" with Undo, or what failed.
    private void ReportSave(SaveJob job, int count, IReadOnlyList<string> failures)
    {
        if (failures.Count > 0)
            ErrorMessage = failures.Count == 1 && count == 1 ? failures[0]
                : Tr("Some photos could not be saved.") + " " + string.Join(" ", failures.Take(3));
        if (job.Undo is not { } undo)
            return;
        var saved = failures.Count == 0 ? Tr("Saved {0}.", PhotoCount(count)) : Tr("Saved {0} of {1} photos", count - failures.Count, count);
        Inform(saved, () =>
        {
            QueueSave(undo, null);
            var undone = undo.Select(u => u.Item).ToHashSet();
            if (!Editor.IsDirty && Editor.Items.Any(undone.Contains))
                Editor.Load(Editor.Items.ToList());
            return WaitForSavesAsync();
        });
    }
}
