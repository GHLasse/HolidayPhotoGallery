using PhotoGallery.Core.Library;
using static PhotoGallery.Core.Localization.Strings;

namespace PhotoGallery.App.ViewModels;

/// <summary>
/// Private folders and photos (P-1): hidden everywhere until private mode is turned on. Private mode is never
/// saved, so the app always starts with it off.
/// </summary>
public sealed partial class MainViewModel
{
    private bool _isPrivateMode;

    public bool IsPrivateMode => _isPrivateMode;

    public async Task SetPrivateModeAsync(bool on)
    {
        if (on == _isPrivateMode)
            return;
        _isPrivateMode = on;
        await Task.Run(() => _index.ShowPrivate = on);
        FolderNodeViewModel.ShowPrivate = on;
        _vectors = null; // loaded again with or without the private photos
        // Only now: whoever listens asks the index, which must already answer for the new mode.
        OnPropertyChanged(nameof(IsPrivateMode));
        await PrivacyChangedAsync();
        if (on)
            StartBackgroundJobsSoon(); // place names look at the private photos only now
    }

    /// <summary>Makes a folder (with its subfolders) private, or public again.</summary>
    public async Task SetFolderPrivateAsync(FolderNodeViewModel node, bool isPrivate)
    {
        try
        {
            PrivateMarks.SetFolder(node.FullPath, isPrivate);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ErrorMessage = Tr("Could not change {0}: {1}", node.FullPath, ex.Message);
            return;
        }
        node.IsPrivate = isPrivate;
        await Task.Run(() => _index.RefreshPrivate(node.FullPath));
        if (isPrivate)
            NotePrivateOnce();
        await PrivacyChangedAsync();
    }

    /// <summary>Makes single photos private, or public again.</summary>
    public Task SetPhotosPrivateAsync(IReadOnlyList<PhotoItemViewModel> items, bool isPrivate) =>
        SetPathsPrivateAsync(items.Select(i => i.Path).ToList(), isPrivate,
            isPrivate ? Tr("Made {0} private.", PhotoCount(items.Count)) : Tr("Made {0} public again.", PhotoCount(items.Count)));

    /// <summary>
    /// Makes every photo of a person private, e.g. after a falling-out, or public again. Group photos with them
    /// go too. While private mode is off they then drop out of the People page, since none of their photos shows.
    /// </summary>
    public async Task SetPersonPrivateAsync(string name, bool isPrivate)
    {
        var paths = await Task.Run(() => _index.GetPathsWithPerson(name));
        if (paths.Count == 0)
            return;
        await SetPathsPrivateAsync(paths, isPrivate,
            isPrivate ? Tr("Made {0} with {1} private.", PhotoCount(paths.Count), name)
                      : Tr("Made {0} with {1} public again.", PhotoCount(paths.Count), name));
    }

    /// <summary>How many of the person's photos there are, and how many of them are private (only asked in private mode).</summary>
    public async Task<(int Total, int Private)> CountPersonPrivateAsync(string name) =>
        await Task.Run(() =>
        {
            var paths = _index.GetPathsWithPerson(name);
            var cache = new Dictionary<string, PrivateInfo?>(StringComparer.OrdinalIgnoreCase);
            return (paths.Count, paths.Count(p => PrivateMarks.IsPrivate(p, cache)));
        });

    private async Task SetPathsPrivateAsync(IReadOnlyList<string> paths, bool isPrivate, string done)
    {
        try
        {
            await Task.Run(() =>
            {
                PrivateMarks.SetFiles(paths, isPrivate);
                foreach (var folder in paths.Select(Path.GetDirectoryName).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
                    _index.RefreshPrivate(folder);
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ErrorMessage = Tr("Could not change {0}: {1}", Path.GetDirectoryName(paths[0]), ex.Message);
            return;
        }
        if (isPrivate)
            NotePrivateOnce();
        Inform(done);
        await PrivacyChangedAsync();
    }

    /// <summary>Whether the photo is private (only asked in private mode, where they show).</summary>
    public static bool IsPhotoPrivate(string path) => PrivateMarks.IsPrivate(path);

    private void NotePrivateOnce()
    {
        if (_settings.PrivateNoteShown)
            return;
        _settings.PrivateNoteShown = true;
        _settings.Save(SettingsPath);
        Warn(Tr("Private photos are hidden in this app only, until you turn private mode on in Settings. They are not encrypted: File Explorer and other apps still show them."));
    }

    /// <summary>Raised when what may be shown changes, before the lists follow: pictures kept by the view go.</summary>
    public event Action? PrivacyChanging;

    /// <summary>Raised once people and albums follow a privacy change, so pages built from them can be rebuilt.</summary>
    public event Action? PrivacyChanged;

    // Everything that lists photos follows: the folder tree, the grid and its filters, albums, people and the map.
    // People and albums come first: they are quick, while the search over a big library takes a moment.
    private async Task PrivacyChangedAsync()
    {
        _counts = null;
        _geoPoints = null;
        _qualities = null;
        RebuildFolderTree();
        PrivacyChanging?.Invoke();
        await AfterPeopleChangedAsync();
        await LoadAlbumsAsync();
        PrivacyChanged?.Invoke();
        if (!_isPrivateMode && SelectedFolder is { } selected && PrivateMarks.IsFolderPrivate(selected.FullPath))
            SelectedFolder = null;
        else
            await SearchAsync();
        // The duplicates in the Library menu and banner count only the photos that are shown.
        if (_duplicateCount > 0 || _settings.FindDuplicatesAutomatically)
            await CountDuplicatesAsync();
    }

    private void RebuildFolderTree()
    {
        Folders.Clear();
        foreach (var folder in _settings.Folders)
        {
            if (_isPrivateMode || !PrivateMarks.IsFolderPrivate(folder))
                Folders.Add(new FolderNodeViewModel(folder, isRoot: true));
        }
        OnPropertyChanged(nameof(HasNoFolders));
        OnPropertyChanged(nameof(HasNoAlbums));
    }
}
