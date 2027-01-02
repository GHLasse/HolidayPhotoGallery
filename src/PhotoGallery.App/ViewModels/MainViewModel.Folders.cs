using PhotoGallery.Core.Albums;
using PhotoGallery.Core.Cloud;
using PhotoGallery.Core.Library;
using static PhotoGallery.Core.Localization.Strings;

namespace PhotoGallery.App.ViewModels;

/// <summary>New folder, Rename and Delete from the folder tree.</summary>
public sealed partial class MainViewModel
{
    /// <summary>
    /// False, with a banner saying why, when the folder can't be renamed or deleted now: a long job is working
    /// with the files, or it is or holds a folder that was added to the library.
    /// </summary>
    public bool CanChangeFolder(string folder)
    {
        if (IsBusy || IsUploading)
        {
            Warn(Tr("The app is still busy. Try again when it has finished."));
            return false;
        }
        if (_settings.Folders.FirstOrDefault(f => FolderActions.IsSameOrUnder(f, folder)) is { } root)
        {
            Warn(Tr("{0} is a library folder. Remove it from the library first.", root));
            return false;
        }
        return true;
    }

    public void NewFolder(string parent, string name)
    {
        string folder;
        try
        {
            folder = FolderActions.Create(parent, name);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ErrorMessage = Tr("Could not create the folder: {0}", ex.Message);
            return;
        }
        RefreshFolderTree();
        Inform(Tr("Created the folder {0}.", Path.GetFileName(folder)), () =>
        {
            try
            {
                // Only while it is still empty.
                Directory.Delete(folder, recursive: false);
                LeaveFolder(folder);
                RefreshFolderTree();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ErrorMessage = Tr("Could not remove the folder {0}: {1}", folder, ex.Message);
            }
            return Task.CompletedTask;
        });
    }

    public async Task RenameFolderAsync(string folder, string name, bool undoing = false)
    {
        if (!CanChangeFolder(folder))
            return;
        await WaitForSavesAsync(); // the info pane's edits are in the files first
        StopWatchingUnder(folder);
        // An album without a name of its own is called like its folder, in the cloud too.
        var albumName = AlbumFile.Read(folder) is { Name: null } ? AlbumName(folder) : null;
        string target;
        try
        {
            target = await Task.Run(() => FolderActions.Rename(folder, name));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ErrorMessage = Tr("Could not rename the folder {0}: {1}", folder, ex.Message);
            return;
        }
        await FollowFolderAsync(folder, target);
        await AfterTransferAsync();
        var message = Tr("Renamed {0} to {1}.", Path.GetFileName(folder), Path.GetFileName(target));
        if (undoing)
            Inform(message);
        else
            Inform(message, () => RenameFolderAsync(target, Path.GetFileName(folder), undoing: true));
        if (albumName is not null)
            await RenameCloudAlbumsAsync(target, albumName);
    }

    // Everything that knows photos by their path follows a folder to its new one.
    private async Task FollowFolderAsync(string folder, string target)
    {
        try
        {
            await Task.Run(() =>
            {
                // Left over from a folder of that name that went away outside the app.
                if (!string.Equals(folder, target, StringComparison.OrdinalIgnoreCase))
                    _index.RemoveFolder(target);
                _index.RenameFolder(folder, target);
                AlbumFile.FollowFolder(folder, target);
                foreach (var state in _clouds.Values)
                    CloudUpload.FollowFolder(state.LooseUploadsFile, folder, target);
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ErrorMessage = ex.Message; // the folder has its new name; only a note about it could not be written
        }
        foreach (var state in _clouds.Values)
            state.LooseUploads = null;
        for (var i = 0; i < _settings.MusicFolders.Count; i++)
            _settings.MusicFolders[i] = FolderActions.Moved(_settings.MusicFolders[i], folder, target);
        if (_settings.ImportFolder is { } import)
            _settings.ImportFolder = FolderActions.Moved(import, folder, target);
        _settings.Save(SettingsPath);
        FolderRenamed(folder, target);
        RefreshFolderTree();
    }

    /// <summary>The folder with everything in it goes to the Recycle Bin.</summary>
    public async Task DeleteFolderAsync(string folder, nint window)
    {
        if (!CanChangeFolder(folder))
            return;
        await WaitForSavesAsync();
        StopWatchingUnder(folder);
        var name = Path.GetFileName(folder);
        try
        {
            if (!await Native.RecycleBin.SendFolderAsync(folder, window))
                return;
        }
        catch (IOException ex)
        {
            ErrorMessage = ex.Message;
            RefreshFolderTree();
            await IndexFoldersAsync([folder], report: false); // part of it may be gone
            return;
        }
        await Task.Run(() => _index.RemoveFolder(folder));
        LeaveFolder(folder);
        if (_settings.ImportFolder is { } import && FolderActions.IsSameOrUnder(import, folder))
        {
            _settings.ImportFolder = null;
            _settings.Save(SettingsPath);
        }
        RefreshFolderTree();
        await AfterTransferAsync();
        Inform(Tr("Moved the folder {0} to the Recycle Bin.", name));
    }

    // The folder shown or the start page was in a folder that is gone: its parent takes their place.
    private void LeaveFolder(string folder)
    {
        if (Path.GetDirectoryName(folder) is not { } parent)
            return;
        if (SelectedFolder is { } selected && FolderActions.IsSameOrUnder(selected.FullPath, folder))
            ShowFolder(parent);
        if (_settings.LastPlace is { } last && last.StartsWith("folder:", StringComparison.Ordinal) &&
            FolderActions.IsSameOrUnder(last[7..], folder))
        {
            _settings.LastPlace = "folder:" + parent;
            _settings.Save(SettingsPath);
        }
    }

    // Windows refuses to rename a folder while one inside it is watched.
    private void StopWatchingUnder(string folder)
    {
        foreach (var path in _watchers.Keys.Where(p => FolderActions.IsSameOrUnder(p, folder)).ToList())
        {
            _watchers[path].Dispose();
            _watchers.Remove(path);
        }
    }
}
