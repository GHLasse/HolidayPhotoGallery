using PhotoGallery.Core.ExifTool;
using PhotoGallery.Core.Library;
using PhotoGallery.Core.Metadata;
using static PhotoGallery.Core.Localization.Strings;

namespace PhotoGallery.App.ViewModels;

/// <summary>A rename or removal of a tag across the library, kept so it can be undone.</summary>
/// <param name="Files">Each changed photo with its tags before and after, and its auto tags before.</param>
public sealed record TagChange(string Description, IReadOnlyList<TagChange.File> Files)
{
    public bool Undone { get; set; }

    public sealed record File(string Path, IReadOnlyList<string> Before, IReadOnlyList<string> After, IReadOnlyList<string> AutoBefore);
}

/// <summary>Tag management (Settings › Tags): every tag in the library, renamed, merged or removed in all photos at once.</summary>
public sealed partial class MainViewModel
{
    public Task<IReadOnlyList<TagCount>> GetTagOverviewAsync() => Task.Run(_index.GetTagOverview);

    /// <summary>
    /// Renames the tag (and the tags under it, for a group) in every photo that has it, or removes it when
    /// <paramref name="newName"/> is null. A name that already exists merges with it. Written into the files.
    /// Returns the change, for Undo; null when nothing was changed.
    /// </summary>
    public async Task<TagChange?> RenameTagEverywhereAsync(string tag, string? newName)
    {
        if (_metadata is null || _indexer is null)
            return null;
        if (IsBusy)
        {
            Warn(Tr("The app is still busy. Try again when it has finished."));
            return null;
        }
        newName = newName?.Trim().Trim('/');
        if (newName is { Length: 0 })
            return null;

        var paths = await Task.Run(() => _index.PathsWithTag(tag));
        // What each file had, to put back with Undo; only the files that were written are kept.
        var planned = new Dictionary<string, TagChange.File>(StringComparer.OrdinalIgnoreCase);
        var (written, failures) = await RewriteFilesAsync(paths, (path, read) =>
        {
            if (TagList.Rename(read.Tags, tag, newName) is not { } tags)
                return null;
            planned[path] = new TagChange.File(path, read.Tags, tags, read.AutoTags);
            // A renamed auto tag stays an auto tag.
            return new MetadataChanges { Tags = tags, AutoTags = TagList.Rename(read.AutoTags, tag, newName) };
        }, (n, total) => newName is null
            ? Tr("Removing “{0}” from {1:N0} of {2:N0} photos…", tag, n, total)
            : Tr("Renaming “{0}” in {1:N0} of {2:N0} photos…", tag, n, total), tagJob: true);
        var changed = written.Select(p => planned[p]).ToList();

        if (failures.Count > 0)
            ErrorMessage = Tr("{0:N0} photo(s) could not be changed (for example read-only ones).", failures.Count) + " " + string.Join(" ", failures.Take(3));
        var message = newName is null
            ? Tr("Removed “{0}” from {1:N0} photo(s)", tag, changed.Count)
            : Tr("Renamed “{0}” to “{1}” in {2:N0} photo(s)", tag, newName, changed.Count);
        TagChange? change = changed.Count == 0 ? null : new TagChange(message, changed);
        if (change is null)
            Inform(message);
        else
            Inform(message, () => UndoTagChangeAsync(change));
        await RefreshTagsAsync();
        return change;
    }

    /// <summary>
    /// Puts the tags of a rename or removal back. A photo whose tags changed again since is left as it is,
    /// so later work is never lost.
    /// </summary>
    public async Task UndoTagChangeAsync(TagChange change)
    {
        if (_metadata is null || change.Undone)
            return;
        if (IsBusy)
        {
            Warn(Tr("The app is still busy. Try again when it has finished."));
            return;
        }
        change.Undone = true;

        var files = change.Files.ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);
        var skipped = 0;
        var (restoredFiles, failures) = await RewriteFilesAsync([.. files.Keys], (path, read) =>
        {
            var file = files[path];
            // A photo whose tags changed again since is left as it is.
            if (!new HashSet<string>(read.Tags, StringComparer.OrdinalIgnoreCase).SetEquals(file.After))
            {
                skipped++;
                return null;
            }
            return new MetadataChanges { Tags = file.Before, AutoTags = file.AutoBefore };
        }, (n, total) => Tr("Undoing the tag change in {0:N0} of {1:N0} photos…", n, total), tagJob: true);
        var restored = restoredFiles.Count;

        if (failures.Count > 0)
            ErrorMessage = Tr("{0:N0} photo(s) could not be changed (for example read-only ones).", failures.Count) + " " + string.Join(" ", failures.Take(3));
        Inform(skipped == 0
            ? Tr("Undone: the tags of {0:N0} photo(s) are back as they were.", restored)
            : Tr("Undone in {0:N0} photo(s); {1:N0} had other tag changes since and were left as they are.", restored, skipped));
        await RefreshTagsAsync();
    }

    private double? _tagJobPercent;

    /// <summary>How far a tag rename, removal or undo has got (0 to 100), null while none runs; Settings › Tags shows it.</summary>
    public double? TagJobPercent
    {
        get => _tagJobPercent;
        private set => SetProperty(ref _tagJobPercent, value);
    }

    private async Task RefreshPhotoAsync(string path) =>
        ShowRefreshed(path, await _indexer!.RefreshFileAsync(path));

    // The tile of a changed photo shows its new details, when it is shown.
    private void ShowRefreshed(string path, IndexedPhoto? updated)
    {
        if (updated is not null && _photoItems.TryGetValue(path, out var item))
            item.Photo = updated;
    }
}
