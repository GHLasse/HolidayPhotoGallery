using PhotoGallery.Core.Albums;
using PhotoGallery.Core.Library;
using static PhotoGallery.Core.Localization.Strings;

namespace PhotoGallery.App.ViewModels;

/// <summary>"New album from selection": a new subfolder for the selected photos that is an album straight away.</summary>
public sealed partial class MainViewModel
{
    /// <summary>
    /// The folder a new album for these photos goes into: the folder they are all in, or the folder shown when
    /// they are spread over its subfolders. Null when they come from several places and no folder holds them all.
    /// </summary>
    public string? NewAlbumParent(IReadOnlyList<PhotoItemViewModel> photos)
    {
        if (photos.Count == 0)
            return null;
        var folders = photos.Select(p => p.Photo.Folder).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (folders is [var only])
            return only;
        if (SelectedFolder is { } shown && folders.All(f => IsInside(f, shown.FullPath)))
            return shown.FullPath;
        return null;
    }

    private static bool IsInside(string folder, string parent)
    {
        var top = Path.GetFullPath(parent).TrimEnd(Path.DirectorySeparatorChar);
        var path = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar);
        return path.Equals(top, StringComparison.OrdinalIgnoreCase) ||
               path.StartsWith(top + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Makes a subfolder called <paramref name="name"/> in <paramref name="parent"/>, moves the photos into it with
    /// everything that belongs to them (edit backups, sidecars, Live Photo videos, cloud and private marks, faces
    /// in the index) and makes it an album. One banner tells how it went; its Undo moves the photos back and removes
    /// the folder again if nothing else was put into it.
    /// </summary>
    public async Task CreateAlbumFromAsync(IReadOnlyList<PhotoItemViewModel> items, string parent, string name)
    {
        var todo = items.Select(i => i.Photo).ToList();
        if (todo.Count == 0)
            return;
        if (IsBusy)
        {
            Warn(Tr("The app is still busy. Try again when it has finished."));
            return;
        }

        string folder;
        try
        {
            folder = await Task.Run(() => NewAlbum.Create(parent, name));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            ErrorMessage = Tr("Could not make the album in {0}: {1}", parent, ex.Message);
            return;
        }
        RefreshFolderTree();

        await WaitForSavesAsync(); // the info pane's edits are in the files first
        var (done, failures) = await TransferPhotosAsync(todo, folder, copy: false);
        var albumName = AlbumName(folder);

        if (done.Count == 0)
        {
            // Nothing went in: the empty album would only be in the way.
            await Task.Run(() => NewAlbum.RemoveIfEmpty(folder));
            RefreshFolderTree();
        }
        if (failures.Count > 0)
        {
            ErrorMessage = done.Count == 0
                ? Tr("Could not move the photos into the new album.") + " " + string.Join(" ", failures.Take(3))
                : Tr("Made the album “{0}”, but {1:N0} photo(s) could not be moved into it.", albumName, failures.Count) + " " + string.Join(" ", failures.Take(3));
        }
        else if (done.Count > 0)
        {
            Inform(Tr("Made the album “{0}” with {1}.", albumName, PhotoCount(done.Count)), async () =>
            {
                await MoveBackAsync(done);
                await Task.Run(() => NewAlbum.RemoveIfEmpty(folder));
                RefreshFolderTree();
                await AlbumsChangedAsync();
            });
        }
        await AlbumsChangedAsync();
        await AfterTransferAsync();
    }
}
