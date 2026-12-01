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
        Tags = changes.Tags ?? photo.Tags,
        AutoTags = changes.AutoTags ?? (changes.Tags is { } tags ? photo.AutoTags.Where(t => tags.Contains(t, StringComparer.OrdinalIgnoreCase)).ToList() : photo.AutoTags),
        DateTaken = changes.DateTaken ?? photo.DateTaken,
    };

    private async Task RunSaveQueueAsync()
    {
        try
        {
            var lastShown = 0L;
            while (_saveQueue.TryTake(out var item, out var path, out var changes))
            {
                // The count, a few times a second rather than for every file.
                if (Environment.TickCount64 - lastShown > 250)
                {
                    lastShown = Environment.TickCount64;
                    ShowBackground("saving", Tr("Saving details: {0:N0} to go", _saveQueue.Count + 1));
                }
                string? failure = null;
                try
                {
                    if (_metadata is not null)
                        await _metadata.WriteAsync(path, changes with { SyncOtherDates = changes.DateTaken is not null && _settings.KeepDatesInSync });
                }
                catch (Exception ex) when (ex is ExifToolException or IOException or UnauthorizedAccessException)
                {
                    failure = FailureLine(item.FileName, ex);
                }
                // What the file holds now (the edit, or after a failure what it had before), unless another edit of
                // it is still waiting: then the photo keeps showing that one.
                if (!_saveQueue.IsWaiting(path))
                {
                    try
                    {
                        if (_indexer is not null && await _indexer.RefreshFileAsync(path) is { } updated && !_saveQueue.IsWaiting(path))
                            item.Photo = updated;
                    }
                    catch (Exception ex) when (ex is ExifToolException or IOException or UnauthorizedAccessException)
                    {
                        App.Trace($"Reading {path} back after saving: {ex.Message}");
                    }
                }

                foreach (var (job, count, failures) in _saveQueue.Done(failure))
                    ReportSave(job, count, failures);
                if (_saveQueue.Count == 0)
                {
                    ShowBackground("saving", null);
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
