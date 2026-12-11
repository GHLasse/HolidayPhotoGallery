using PhotoGallery.App.Imaging;
using PhotoGallery.Core.Editing;
using PhotoGallery.Core.ExifTool;
using PhotoGallery.Core.Library;
using static PhotoGallery.Core.Localization.Strings;

namespace PhotoGallery.App.ViewModels;

/// <summary>
/// Broken or missing thumbnails, offered in Repair: a small preview stored in the JPEG that is cut off or turned the
/// other way than the photo (found by the background file check, <see cref="PreviewCheck"/>), and photos Windows makes
/// no thumbnail of (seen in the grid, where the tile then shows the decoded photo instead of the file-type icon).
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>The grid found that Windows has no thumbnail of the photo: kept for Repair and the Damaged files filter.</summary>
    public async Task NoteWindowsThumbnailMissingAsync(PhotoItemViewModel item)
    {
        try
        {
            await Task.Run(() => _index.NoteWindowsThumbnail(item.Path, missing: true));
        }
        catch (Exception)
        {
            return; // the index is busy or closed; the tile notes it again next time
        }
        // Many tiles can find this at once while scrolling: the counts and the Repair button catch up once.
        if (_thumbnailNotesPending)
            return;
        _thumbnailNotesPending = true;
        await Task.Delay(TimeSpan.FromSeconds(2));
        _thumbnailNotesPending = false;
        DamagedCount = await Task.Run(_index.CountDamaged);
        HealthChanged?.Invoke();
    }

    private bool _thumbnailNotesPending;

    /// <summary>What is wrong with the photo's thumbnail: its stored preview looked at afresh, or what the grid saw.</summary>
    public async Task<PreviewHealth> ThumbnailProblemAsync(PhotoItemViewModel item)
    {
        if (item.IsVideo)
            return PreviewHealth.Fine;
        try
        {
            var inFile = await Task.Run(() => PreviewCheck.Check(item.Path));
            if (inFile != PreviewHealth.Fine)
                return inFile;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return PreviewHealth.Fine; // the file check tells about a file that can't be read
        }
        return await Task.Run(() => _index.GetPreviewHealth(item.Path)) == PreviewHealth.NoWindowsThumbnail
            ? PreviewHealth.NoWindowsThumbnail
            : PreviewHealth.Fine;
    }

    /// <summary>Those of <paramref name="items"/> whose thumbnail is broken or missing, as far as known.</summary>
    public async Task<List<PhotoItemViewModel>> ThumbnailProblemsAmongAsync(IReadOnlyList<PhotoItemViewModel> items)
    {
        var found = new List<PhotoItemViewModel>();
        foreach (var item in await DamagedAmongAsync(items))
            if (await ThumbnailProblemAsync(item) != PreviewHealth.Fine)
                found.Add(item);
        return found;
    }

    /// <summary>
    /// Renews the thumbnails of the photos: a broken or turned preview stored in a JPEG is made again from the photo
    /// (the picture isn't touched; the modified date moves on, so Windows makes its thumbnail afresh too), and Windows is
    /// asked to make its own thumbnail again instead of answering from its cache. Says how it went on a banner.
    /// </summary>
    public async Task RenewThumbnailsAsync(IReadOnlyList<PhotoItemViewModel> items)
    {
        await WaitForSavesAsync(); // the info pane's edits are in the files first
        IsBusy = true;
        var renewed = new List<PhotoItemViewModel>();
        var windowsHasNone = new List<PhotoItemViewModel>();
        string? error = null;
        try
        {
            foreach (var item in items)
            {
                StatusText = Tr("Renewing the thumbnail of {0}…", item.FileName);
                var path = item.Path;
                try
                {
                    // Each step goes into activity.log, so a crash shows where it happened.
                    var stored = await Task.Run(() => PreviewCheck.Check(path));
                    App.Trace($"thumbnail: stored preview of {path} is {stored}");
                    if (stored is PreviewHealth.Broken or PreviewHealth.Turned)
                    {
                        await WriteNewPreviewAsync(path);
                        App.Trace("thumbnail: wrote a new stored preview");
                    }
                    bool windows;
                    try
                    {
                        windows = await ImageLoader.HasWindowsThumbnailAsync(path, renew: true);
                    }
                    catch (Exception ex)
                    {
                        // Whatever Windows does with this file, the app carries on and says Windows still can't.
                        App.Trace($"thumbnail: asking Windows failed: {ex.GetType().Name}: {ex.Message}");
                        windows = false;
                    }
                    if (_indexer is not null && await _indexer.RefreshFileAsync(path) is { } updated)
                        item.Photo = updated;
                    await NoteHealthAsync(path);
                    await Task.Run(() => _index.NoteWindowsThumbnail(path, missing: !windows));
                    await item.ReloadThumbnailAsync();
                    (windows ? renewed : windowsHasNone).Add(item);
                }
                catch (Exception ex) when (ex is ExifToolException or IOException or UnauthorizedAccessException)
                {
                    App.Trace($"thumbnail: could not renew {path}: {ex.GetType().Name}: {ex.Message}");
                    error ??= Tr("Could not renew the thumbnail of {0}: {1}", item.FileName, ex.Message);
                }
            }
        }
        finally
        {
            IsBusy = false;
            StatusText = _countText;
        }
        DamagedCount = await Task.Run(_index.CountDamaged);
        HealthChanged?.Invoke();
        if (DamagedOnly)
            await SearchAsync();

        // One banner for the whole action: the worst news wins.
        if (error is not null)
            ErrorMessage = error;
        else if (windowsHasNone.Count > 0)
            Warn(windowsHasNone.Count == 1
                ? Tr("Windows still can’t make a thumbnail of {0}, so this app shows the photo itself. If other programs can’t open it either, choose Repair and replace it with another copy.", windowsHasNone[0].FileName)
                : Tr("Windows still can’t make a thumbnail of {0} photos, so this app shows the photos themselves. If other programs can’t open them either, choose Repair and replace them with other copies.", windowsHasNone.Count));
        else if (renewed.Count == 1)
            Inform(Tr("Renewed the thumbnail of {0}.", renewed[0].FileName));
        else if (renewed.Count > 1)
            Inform(Tr("Renewed the thumbnails of {0} photos.", renewed.Count));
    }

    // A new small preview made from the photo's pixels, written into its EXIF data; the old one is replaced.
    private async Task WriteNewPreviewAsync(string path)
    {
        if (_metadata is null)
            return;
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly))
            throw new IOException(Tr("the file is read-only. Use \"Make editable\" to unlock the photos in this folder."));
        var thumbnail = await Task.Run(() => EmbeddedThumbnail.Make(path))
            ?? throw new IOException(Tr("its picture can’t be read."));
        var file = Path.Combine(Path.GetDirectoryName(path)!, $".thumb-{Guid.NewGuid():N}.jpg");
        try
        {
            await File.WriteAllBytesAsync(file, thumbnail);
            await _metadata.WriteThumbnailAsync(path, file);
        }
        finally
        {
            File.Delete(file);
        }
    }
}
