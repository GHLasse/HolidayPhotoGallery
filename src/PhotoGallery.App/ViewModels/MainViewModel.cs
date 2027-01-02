using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using System.Globalization;
using PhotoGallery.App.Imaging;
using PhotoGallery.Core.Housekeeping;
using PhotoGallery.Core;
using PhotoGallery.Core.Appearance;
using PhotoGallery.Core.Editing;
using PhotoGallery.Core.ExifTool;
using PhotoGallery.Core.Faces;
using PhotoGallery.Core.Geocoding;
using PhotoGallery.Core.Library;
using PhotoGallery.Core.Metadata;
using PhotoGallery.Core.Tagging;
using PhotoGallery.Core.Tracks;
using PhotoGallery.Core.Viewing;
using static PhotoGallery.Core.Localization.Strings;

namespace PhotoGallery.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private static readonly string DataFolder = LibrarySettings.DefaultDataFolder;
    private static readonly string SettingsPath = Path.Combine(DataFolder, "settings.json");
    private static readonly string TagModelFolder = TagModel.DefaultFolder(DataFolder);

    private readonly ExifToolProcess? _exifTool;
    private readonly PhotoIndex _index;
    private readonly PhotoMetadataService? _metadata;
    private readonly LibraryIndexer? _indexer;
    private readonly LibrarySettings _settings;

    private ObservableCollection<PhotoItemViewModel> _photos = [];
    private FolderNodeViewModel? _selectedFolder;
    private IReadOnlyList<string> _selectedTags = [];
    private string _searchText = "";
    private string? _sort;
    private int _minRating;
    private bool _unratedOnly;
    private bool _flaggedOnly;
    private MediaKind _media;
    private bool _withoutTags;
    private bool _unnamedFacesOnly;
    private bool _withoutLocation;
    private bool _hasReadOnlyPhotos;
    private DateTimeOffset? _takenFrom;
    private DateTimeOffset? _takenTo;
    private string _statusText = "";
    private bool _isBusy;
    private string _countText = "";
    private CancellationTokenSource? _searchDelay;
    private int _searchVersion;
    private bool _isUpdatingTags;
    private string? _selectedCamera;
    private int _cameraIndex;
    private bool _isUpdatingCameras;
    private List<CameraFilterViewModel> _cameras = [AllCameras, NoCamera];
    private ReverseGeocoder? _geocoder;
    private readonly PhotoEditService? _photoEditor;
    private readonly KeptModel<ImageTagger> _tagger = new("tagging");
    private readonly KeptModel<Core.Music.BeatFinder> _beatFinder = new("beat");
    private readonly KeptModel<Core.Music.ClapFinder> _moodFinder = new("song mood");
    private float[][]? _labelVectors;

    public MainViewModel()
    {
        _settings = LibrarySettings.Load(SettingsPath);
        _index = new PhotoIndex(Path.Combine(DataFolder, "index.db"));
        // Copies without the GPS position left from the last run (a share keeps its copies until the next one).
        _ = Task.Run(() => Core.Cloud.OutgoingCopies.Clear(OutgoingFolder));

        _exifTool = ExifToolProcess.TryStart(ExifToolProcess.DefaultLanes);
        if (_exifTool is not null)
        {
            _exifTool.Trouble += App.Trace;
            _metadata = new PhotoMetadataService(_exifTool);
            _metadata.WrongFormatFound += path => _uiContext?.Post(_ => _ = NoteHealthAsync(path), null);
            // Noted at once, so the error banner that follows can offer Repair for it.
            _metadata.BrokenXmpFound += path =>
            {
                NoteBrokenDetails(path);
                _uiContext?.Post(_ => _ = NoteHealthAsync(path, brokenDetails: true), null);
            };
            // M-6: a save first checks the file is as the index read it; another PC's change is merged in.
            _metadata.BasisFor = path => _index.GetPhoto(path);
            _metadata.ChangedElsewhere += (path, clashes) => _uiContext?.Post(_ => ChangedElsewhere(path, clashes), null);
            // A video playing in the viewer holds its file open, so the viewer lets go of it while it is saved.
            _metadata.ReleaseFile = path => ReleaseVideo?.Invoke(path) ?? Task.FromResult(false);
            _metadata.Released += path => _uiContext?.Post(_ => VideoReleased?.Invoke(path), null);
            _indexer = new LibraryIndexer(_index, _metadata);
            _photoEditor = new PhotoEditService(_metadata);
        }

        foreach (var folder in _settings.Folders.Where(f => !PrivateMarks.IsFolderPrivate(f)))
            Folders.Add(new FolderNodeViewModel(folder, isRoot: true));
    }

    /// <summary>"photo.jpg: why" for a list of failures, without naming the file twice when the reason already does.</summary>
    private static string FailureLine(string fileName, Exception ex) =>
        ex.Message.Contains(fileName, StringComparison.OrdinalIgnoreCase) ? ex.Message : $"{fileName}: {ex.Message}";

    /// <summary>Asked before details are saved into a video; true when the viewer stopped playing it to let go of the file.</summary>
    public Func<string, Task<bool>>? ReleaseVideo { get; set; }

    /// <summary>The video let go of through <see cref="ReleaseVideo"/> is saved, so it can play again (on the UI thread).</summary>
    public event Action<string>? VideoReleased;

    public ObservableCollection<FolderNodeViewModel> Folders { get; } = [];

    /// <summary>Lists the library's subfolders again, so folders made by an import or outside the app show.</summary>
    public void RefreshFolderTree()
    {
        foreach (var root in Folders)
            root.Refresh();
    }

    public ObservableCollection<TagFilterViewModel> Tags { get; } = [];

    /// <summary>"All cameras" followed by the cameras in the current folder.</summary>
    private static readonly CameraFilterViewModel AllCameras = new(null, Tr("All cameras"));

    // "No camera" is picked with a key no camera name can have.
    private const string NoCameraKey = "\u0001";
    private static readonly CameraFilterViewModel NoCamera = new(NoCameraKey, Tr("No camera"));

    /// <summary>"All cameras", then each camera in the current folder. Replaced as a whole, never edited.</summary>
    public List<CameraFilterViewModel> Cameras
    {
        get => _cameras;
        private set => SetProperty(ref _cameras, value);
    }

    public MetadataEditorViewModel Editor { get; } = new();

    public bool IsExifToolMissing => _exifTool is null;

    public bool HasNoFolders => _settings.Folders.Count == 0;

    public ObservableCollection<PhotoItemViewModel> Photos
    {
        get => _photos;
        private set
        {
            if (SetProperty(ref _photos, value))
                OnPropertyChanged(nameof(ShownDetails));
        }
    }

    /// <summary>
    /// What the info pane says about the folder, album, month or place shown while no photo is selected
    /// (under <see cref="HeaderText"/>).
    /// </summary>
    public string ShownDetails => IsAlbumView
        ? Albums.Count == 1 ? Tr("1 album") : Tr("{0:N0} albums", Albums.Count)
        : ViewSummary.Describe(Photos.Select(p => p.Photo).ToList());

    public string StatusText { get => _statusText; private set => SetProperty(ref _statusText, value); }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (value)
                _stopRequested = false;
            if (!SetProperty(ref _isBusy, value) || value)
                return;
            if (_queuedFolders.Count > 0)
                _ = RunQueuedFoldersAsync();
            // What the job just did may have given the background jobs new work (new or changed photos).
            StartBackgroundJobsSoon();
        }
    }

    // Library folders to read once the job that is running has finished: added or rescanned meanwhile.
    private readonly List<string> _queuedFolders = [];

    /// <summary>What waits for the running job, for the progress details; empty when nothing does.</summary>
    public string QueuedText => _queuedFolders.Count == 0 ? ""
        : Tr("Next: reading {0}", string.Join(", ", _queuedFolders.Select(f => Path.GetFileName(f) is { Length: > 0 } name ? name : f)));

    public bool HasQueuedWork => _queuedFolders.Count > 0;

    private void QueueFolders(IReadOnlyList<string> folders)
    {
        foreach (var folder in folders)
            if (!_queuedFolders.Contains(folder, StringComparer.OrdinalIgnoreCase))
                _queuedFolders.Add(folder);
        OnPropertyChanged(nameof(QueuedText));
        OnPropertyChanged(nameof(HasQueuedWork));
    }

    private async Task RunQueuedFoldersAsync()
    {
        // Let the finished job wrap up (its banner, refreshing the grid) before the next one starts.
        await Task.Delay(200);
        if (IsBusy || _queuedFolders.Count == 0)
            return;
        var folders = _queuedFolders.ToList();
        _queuedFolders.Clear();
        OnPropertyChanged(nameof(QueuedText));
        OnPropertyChanged(nameof(HasQueuedWork));
        await IndexFoldersAsync(folders);
    }

    private bool _stopRequested;

    /// <summary>Stops the long job that is running after the photo it is on; what is done stays done.</summary>
    public void StopBusyWork()
    {
        if (!IsBusy)
            return;
        _stopRequested = true;
        StatusText = Tr("Stopping…");
    }

    /// <summary>
    /// Setting a message shows it as a red banner; null does nothing, since banners close by themselves.
    /// Kept as a property so the many "error or null" results read naturally.
    /// </summary>
    public string? ErrorMessage
    {
        get => null;
        set
        {
            if (string.IsNullOrEmpty(value))
                return;
            // Photos whose save failed for broken details get a Repair button on the banner that says so.
            var broken = TakeBrokenDetails();
            Notify(value, NoticeSeverity.Error, actions: broken.Count == 0 ? null : (NoticeAction[])[new NoticeAction(Tr("Repair"), () => MendDetailsAsync(broken))]);
        }
    }

    /// <summary>The messages shown as banners at the top of the window, newest first.</summary>
    public ObservableCollection<Notice> Notices { get; } = [];

    /// <summary>A result for the user, shown as a blue banner; the filter row goes back to the photo count.</summary>
    public void Inform(string message) => Notify(message, NoticeSeverity.Info);

    /// <summary>A red banner with buttons, e.g. to show what went wrong.</summary>
    public void Fail(string message, IReadOnlyList<NoticeAction> actions) => Notify(message, NoticeSeverity.Error, actions: actions);

    /// <summary>A result with an Undo button on its banner.</summary>
    public void Inform(string message, Func<Task> undo) => Notify(message, NoticeSeverity.Info, RememberUndo(message, undo));

    /// <summary>News with buttons, such as a new version with "What's new" and "Update now", as a blue banner.</summary>
    public void Offer(string message, IReadOnlyList<NoticeAction> actions) => Notify(message, NoticeSeverity.Info, actions: actions);

    /// <summary>Something the user should do differently, shown as a yellow banner.</summary>
    public void Warn(string message) => Notify(message, NoticeSeverity.Warning);

    /// <summary>A yellow banner with buttons, e.g. to fix what was found.</summary>
    public void Warn(string message, IReadOnlyList<NoticeAction> actions) => Notify(message, NoticeSeverity.Warning, actions: actions);

    private const int MaxNotices = 3;

    private void Notify(string message, NoticeSeverity severity, Func<Task>? undo = null, IReadOnlyList<NoticeAction>? actions = null)
    {
        _noticesMade++;
        if (!IsBusy)
            StatusText = _countText;
        // The same message again moves to the top instead of showing twice.
        if (Notices.FirstOrDefault(n => n.Message == message) is { } same)
            Notices.Remove(same);
        var notice = new Notice(message, severity, undo, actions);
        Notices.Insert(0, notice);
        while (Notices.Count > MaxNotices)
            Notices.RemoveAt(Notices.Count - 1);
        _ = CloseLaterAsync(notice);
    }

    private async Task CloseLaterAsync(Notice notice)
    {
        await Task.Delay(notice.ShowFor);
        Notices.Remove(notice);
    }

    public void CloseNotice(Notice notice) => Notices.Remove(notice);

    /// <summary>The folder whose photos (including subfolders) are shown, or null for the whole library.</summary>
    public FolderNodeViewModel? SelectedFolder
    {
        get => _selectedFolder;
        set
        {
            if (SetProperty(ref _selectedFolder, value))
            {
                // A sort picked for one folder doesn't carry over: each folder starts in the default order.
                _sort = null;
                OnPropertyChanged(nameof(SortIndex));
                OnPropertyChanged(nameof(HeaderText));
                OnPropertyChanged(nameof(HeaderTip));
                // The last folder's photos go at once, and the grid says it is loading until the new ones are
                // there: in a big album they showed for a moment as if they belonged to the new one.
                _switchingFolder = true;
                Photos = [];
                OnPropertyChanged(nameof(IsLoading));
                _ = SearchAsync();
                _ = CheckReadOnlyAsync();
            }
        }
    }

    /// <summary>The order of the grid (an index into <see cref="PhotoSort.All"/>), for this folder only.</summary>
    public int SortIndex
    {
        get => PhotoSort.IndexOf(_sort ?? _settings.PhotoSort);
        set
        {
            var key = PhotoSort.All[Math.Clamp(value, 0, PhotoSort.All.Count - 1)].Key;
            if (key == (_sort ?? _settings.PhotoSort))
                return;
            _sort = key;
            OnPropertyChanged();
            _ = SearchAsync();
        }
    }

    /// <summary>The choices for what the app opens on, as Settings lists them.</summary>
    public static readonly (string Key, string Label)[] StartPages =
        [("albums", Tr("The albums")), ("folders", Tr("All photos, with the folders open")), ("last", Tr("Where I left off")), ("discover", Tr("Discover"))];

    public int StartPageIndex => Math.Max(0, Array.FindIndex(StartPages, p => p.Key == _settings.StartPage));

    public string StartPage => StartPages[StartPageIndex].Key;

    public string? LastPlace => _settings.LastPlace;

    public void SaveStartPage(int index)
    {
        var key = StartPages[Math.Clamp(index, 0, StartPages.Length - 1)].Key;
        if (key == _settings.StartPage)
            return;
        _settings.StartPage = key;
        _settings.Save(SettingsPath);
    }

    /// <summary>Remembers where the app was, for opening there next time; saved as it closes.</summary>
    public void SaveLastPlace(string place)
    {
        if (place == _settings.LastPlace)
            return;
        _settings.LastPlace = place;
        _settings.Save(SettingsPath);
    }

    /// <summary>The main window's size, position and maximized state as it last closed (null on a first start).</summary>
    public WindowPlacement? WindowPlacement => _settings.Window;

    /// <summary>Remembers the main window's size, position and maximized state; saved as it closes.</summary>
    public void SaveWindowPlacement(WindowPlacement placement)
    {
        var old = _settings.Window;
        if (old is not null && old.X == placement.X && old.Y == placement.Y && old.Width == placement.Width
            && old.Height == placement.Height && old.Scale == placement.Scale && old.Maximized == placement.Maximized)
            return;
        _settings.Window = placement;
        _settings.Save(SettingsPath);
    }

    /// <summary>Shows a folder's photos, as when it is picked in the folder tree.</summary>
    public void ShowFolder(string path)
    {
        IsAlbumView = false;
        SelectedFolder = new FolderNodeViewModel(path, isRoot: _settings.Folders.Contains(path, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>The order every folder starts in.</summary>
    public int DefaultSortIndex => PhotoSort.IndexOf(_settings.PhotoSort);

    public void SaveDefaultSort(int index)
    {
        var key = PhotoSort.All[Math.Clamp(index, 0, PhotoSort.All.Count - 1)].Key;
        if (key == _settings.PhotoSort)
            return;
        _settings.PhotoSort = key;
        _settings.Save(SettingsPath);
        _sort = null;
        OnPropertyChanged(nameof(SortIndex));
        _ = SearchAsync();
    }

    /// <summary>Photos must carry all of these tags.</summary>
    public IReadOnlyList<string> SelectedTags
    {
        get => _selectedTags;
        private set
        {
            _selectedTags = value;
            _ = SearchAsync();
        }
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
                _ = SearchSoonAsync();
        }
    }

    /// <summary>At least this many stars; 0 = any rating.</summary>
    public int MinRating
    {
        get => _minRating;
        set
        {
            if (!SetProperty(ref _minRating, Math.Clamp(value, 0, 5)))
                return;
            if (_minRating > 0 && _unratedOnly)
            {
                _unratedOnly = false; // "no stars" and "at least N stars" can't both hold
                OnPropertyChanged(nameof(UnratedOnly));
            }
            OnPropertyChanged(nameof(RatingFilterIndex));
            _ = SearchAsync();
        }
    }

    /// <summary>Shows only photos without stars; set from the rating filter or from "Still to do".</summary>
    public bool UnratedOnly
    {
        get => _unratedOnly;
        set
        {
            if (!SetProperty(ref _unratedOnly, value))
                return;
            if (value && _minRating > 0)
            {
                _minRating = 0;
                OnPropertyChanged(nameof(MinRating));
            }
            OnPropertyChanged(nameof(RatingFilterIndex));
            _ = SearchAsync();
        }
    }

    /// <summary>Index into the rating filter list: 0 = any, 1 = no rating, 2-6 = at least 1-5 stars.</summary>
    public int RatingFilterIndex
    {
        get => _unratedOnly ? 1 : _minRating == 0 ? 0 : _minRating + 1;
        set
        {
            if (value < 0 || value == RatingFilterIndex)
                return;
            if (value == 1)
                UnratedOnly = true;
            else
            {
                UnratedOnly = false;
                MinRating = value == 0 ? 0 : value - 1;
            }
        }
    }

    /// <summary>Shows only flagged photos.</summary>
    public bool FlaggedOnly
    {
        get => _flaggedOnly;
        set
        {
            if (SetProperty(ref _flaggedOnly, value))
                _ = SearchAsync();
        }
    }

    /// <summary>Photos and videos, only photos, or only videos (F-4); the media filter's index.</summary>
    public int MediaIndex
    {
        get => (int)_media;
        set
        {
            if (value >= 0 && SetProperty(ref _media, (MediaKind)value))
                _ = SearchAsync();
        }
    }

    /// <summary>Shows only photos without any of the user's own tags.</summary>
    public bool WithoutTags
    {
        get => _withoutTags;
        set
        {
            if (SetProperty(ref _withoutTags, value))
                _ = SearchAsync();
        }
    }

    /// <summary>
    /// The faces choice under Still to do. With Find people automatically on, shows only photos with a face
    /// that has no name yet, even when others on them are named; photos without faces (landscapes) and hidden
    /// faces don't count. With it off, shows the photos not looked at for faces yet (see <see cref="FacesToDoFilter"/>).
    /// </summary>
    public bool UnnamedFacesOnly
    {
        get => _unnamedFacesOnly;
        set
        {
            if (SetProperty(ref _unnamedFacesOnly, value))
                _ = SearchAsync();
        }
    }

    /// <summary>Shows only photos without a GPS position.</summary>
    public bool WithoutLocation
    {
        get => _withoutLocation;
        set
        {
            if (SetProperty(ref _withoutLocation, value))
                _ = SearchAsync();
        }
    }

    /// <summary>Index into <see cref="Cameras"/>; 0 shows every camera.</summary>
    public int CameraIndex
    {
        get => _cameraIndex;
        set
        {
            if (!SetProperty(ref _cameraIndex, value) || _isUpdatingCameras)
                return;
            _selectedCamera = value > 0 && value < Cameras.Count ? Cameras[value].Camera : null;
            _ = SearchAsync();
        }
    }

    public DateTimeOffset? TakenFrom
    {
        get => _takenFrom;
        set
        {
            if (SetProperty(ref _takenFrom, value))
                _ = SearchAsync();
        }
    }

    public DateTimeOffset? TakenTo
    {
        get => _takenTo;
        set
        {
            if (SetProperty(ref _takenTo, value))
                _ = SearchAsync();
        }
    }

    /// <summary>How many filters "Clear filters" would reset: the search text, each tag and person, and every other filter set.</summary>
    public int ActiveFilterCount =>
        (string.IsNullOrWhiteSpace(SearchText) ? 0 : 1) + SelectedTags.Count + SelectedPeople.Count +
        (MinRating > 0 || UnratedOnly ? 1 : 0) + (FlaggedOnly ? 1 : 0) + (RejectedOnly ? 1 : 0) + (_selectedCamera is null ? 0 : 1) + (_media == MediaKind.All ? 0 : 1) +
        (TakenFrom is null ? 0 : 1) + (TakenTo is null ? 0 : 1) +
        (WithoutTags ? 1 : 0) + (UnnamedFacesOnly ? 1 : 0) + (WithoutLocation ? 1 : 0) + (WithoutDate ? 1 : 0) + (DamagedOnly ? 1 : 0) + (QualityHintsOnly ? 1 : 0) + (SelectedPlace is null ? 0 : 1) +
        (OnGoogleOnly || NotOnGoogleOnly ? 1 : 0) + (OnOneDriveOnly || NotOnOneDriveOnly ? 1 : 0) + (_similarTo is null ? 0 : 1);

    /// <summary>
    /// True once the photos, filters and people from the index are shown (U-9): until then views show that
    /// they are loading instead of saying there is nothing.
    /// </summary>
    public bool HasLoaded { get; private set; }

    /// <summary>The grid or the album view is still waiting for its first content, or the grid for another folder’s photos.</summary>
    public bool IsLoading => IsAlbumView ? !_albumsLoaded : !HasLoaded || _switchingFolder;

    private bool _switchingFolder; // from choosing another folder or album until its photos are shown

    public string LoadingText => IsAlbumView ? Tr("Looking for albums…") : Tr("Loading the photos…");

    /// <summary>Shows what is already indexed straight away, then checks the folders for changes.</summary>
    public async Task InitializeAsync()
    {
        await SearchAsync();
        HasLoaded = true;
        OnPropertyChanged(nameof(HasLoaded));
        OnPropertyChanged(nameof(IsLoading));
        _ = LoadCloudUploadsAsync().ContinueWith(_ => RenameOwedCloudAlbumsAsync(), TaskScheduler.FromCurrentSynchronizationContext());
        if (IsExifToolMissing)
        {
            ErrorMessage = Tr("ExifTool was not found, so photos cannot be indexed or edited. Run scripts\\Get-ExifTool.ps1 and rebuild, or install ExifTool and add it to the PATH.");
            return;
        }
        await RescanAsync();
        _ = KeepBackgroundJobsGoingAsync();
        _ = KeepMemoryTidyAsync();
    }

    public async Task AddFolderAsync(string path)
    {
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (_settings.Folders.Any(f => string.Equals(f, path, StringComparison.OrdinalIgnoreCase)))
            return;

        _settings.Folders.Add(path);
        _settings.Save(SettingsPath);
        var node = new FolderNodeViewModel(path, isRoot: true);
        Folders.Add(node);
        OnPropertyChanged(nameof(HasNoFolders));
        OnPropertyChanged(nameof(HasNoAlbums));

        await IndexFoldersAsync((string[])[path]);
        SelectedFolder = node;
    }

    public async Task RemoveFolderAsync(FolderNodeViewModel node)
    {
        if (!node.IsRoot)
            return;
        _settings.Folders.RemoveAll(f => string.Equals(f, node.FullPath, StringComparison.OrdinalIgnoreCase));
        _settings.Save(SettingsPath);
        Folders.Remove(node);
        OnPropertyChanged(nameof(HasNoFolders));
        OnPropertyChanged(nameof(HasNoAlbums));

        await Task.Run(() => _index.RemoveFolder(node.FullPath));
        if (SelectedFolder == node)
            SelectedFolder = null;
        else
            await SearchAsync();
    }

    /// <summary>Checks every library folder for new, changed and deleted photos.</summary>
    public Task RescanAsync() => IndexFoldersAsync(_settings.Folders.ToList());

    /// <summary>The rescan asked for with the button: like <see cref="RescanAsync"/>, then says what it found.</summary>
    public Task RescanAndReportAsync() => IndexFoldersAsync(_settings.Folders.ToList(), report: true);

    private async Task IndexFoldersAsync(IReadOnlyList<string> folders, bool report = false)
    {
        if (_indexer is null)
            return;
        if (IsBusy)
        {
            // Another job (tagging, say) is running: the folders are read right after it, and the
            // progress details say so.
            QueueFolders(folders);
            return;
        }

        await WaitForSavesAsync(); // the info pane's edits are in the files first

        IsBusy = true;
        int read = 0, removed = 0, added = 0, updated = 0;
        try
        {
            var progress = new Progress<IndexProgress>(p =>
                StatusText = p.Total == 0 ? Tr("Checking {0}…", p.Folder)
                    // Unchanged photos read again after an app update: they are not new, so the text must not say so.
                    : p.Updating ? ProgressLabel.Of(Tr("Updating photo details in {0} for this app version", p.Folder), p.Processed, p.Total)
                    : ProgressLabel.Of(Tr("Reading new or changed photos in {0}", p.Folder), p.Processed, p.Total));

            foreach (var folder in folders)
            {
                if (_stopRequested)
                    break;
                try
                {
                    var changes = await _indexer.SyncFolderAsync(folder, progress, fileFailed: (path, ex) =>
                        App.Trace($"Could not read {path}: {ex}"));
                    (read, removed) = (read + changes.Read, removed + changes.Removed);
                    (added, updated) = (added + changes.New, updated + changes.Updated);
                    App.Trace($"Rescan of \"{folder}\": exists {Directory.Exists(folder)}, {changes.OnDisk} photos on disk, {changes.Known} in the index, " +
                              $"read {changes.New} new, {changes.Changed} changed, {changes.Updated} unchanged for this app version");
                    if (!Directory.Exists(folder))
                        Warn(Tr("The library folder {0} can't be found. Is the drive connected?", folder));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Whatever went wrong, the other library folders are still checked.
                    App.Trace($"Could not check {folder}: {ex}");
                    ErrorMessage = Tr("Could not read {0}: {1}", folder, ex.Message);
                }
            }
        }
        finally
        {
            IsBusy = false;
        }
        RefreshFolderTree();
        App.Trace($"Rescan of {folders.Count} folder(s): {added} new, {read - added - updated} changed, {updated} updated for this app version, {removed} removed");
        if (report)
            Inform(read - updated == 0 && removed == 0 ? Tr("No new, changed or deleted photos found.")
                : Tr("Photos read: {0}. Photos no longer there: {1}.", read - updated, removed));
        LivePhotos.Forget(); // new or moved clips
        await SearchAsync();
        await CheckReadOnlyAsync();
        if (IsAlbumView)
            await LoadAlbumsAsync();
        StartBackgroundJobs();
        _ = RefreshLibraryCountsAsync();
    }

    /// <summary>
    /// The path of the photo open in the viewer, which stays in the list while it is open even when it no longer
    /// matches the filter (e.g. repaired while Damaged files is chosen); null when the viewer is closed.
    /// </summary>
    public string? KeptOnShow { get; set; }

    /// <summary>Whether a search put <see cref="KeptOnShow"/> into the list although it doesn't match the filter.</summary>
    public bool KeptOnShowAdded { get; set; }

    // Old path to new path of the photos renamed last, until the list shows their new paths.
    private IReadOnlyDictionary<string, string>? _renamedPaths;

    /// <summary>Photos were renamed (old path to new path), just before the list is searched again.</summary>
    public event Action<IReadOnlyDictionary<string, string>>? PhotosRenamed;

    private void NoteRenamed(IEnumerable<(string OldPath, string NewPath)> renames)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (oldPath, newPath) in renames)
            map[oldPath] = newPath;
        if (map.Count == 0)
            return;
        _renamedPaths = map;
        if (KeptOnShow is { } kept)
            KeptOnShow = PhotoOnShow.Now(kept, map);
        PhotosRenamed?.Invoke(map);
    }

    private async Task SearchSoonAsync()
    {
        _searchDelay?.Cancel();
        var cts = _searchDelay = new CancellationTokenSource();
        await Task.Delay(300, cts.Token).ConfigureAwait(QuietlyOnUiThread);
        if (cts.IsCancellationRequested)
            return; // A newer keystroke replaced this search.
        await SearchAsync();
    }

    public async Task SearchAsync()
    {
        var version = ++_searchVersion;
        var query = new PhotoQuery
        {
            Folder = SelectedFolder?.FullPath,
            Sort = _sort ?? _settings.PhotoSort,
            Text = SearchText,
            Tags = SelectedTags,
            People = SelectedPeople,
            MinRating = MinRating,
            UnratedOnly = UnratedOnly,
            FlaggedOnly = FlaggedOnly,
            RejectedOnly = RejectedOnly,
            Media = _media,
            WithoutTags = WithoutTags,
            WithoutLocation = WithoutLocation,
            WithoutDate = WithoutDate,
            DamagedOnly = DamagedOnly,
            QualityHintsOnly = QualityHintsOnly,
            Countries = SelectedPlace?.CountryNames,
            City = SelectedPlace?.City,
            WithoutPlace = SelectedPlace?.IsNoPlace ?? false,
            Camera = _selectedCamera == NoCameraKey ? null : _selectedCamera,
            WithoutCamera = _selectedCamera == NoCameraKey,
            TakenFrom = TakenFrom?.Date,
            TakenTo = TakenTo?.Date,
        };
        query = FacesToDoFilter.Apply(query, UnnamedFacesOnly, FindPeopleAutomatically);

        var (photos, counts) = await Task.Run(() => (_index.Search(query), LibraryCounts(query.Folder)));
        if (version != _searchVersion)
            return; // A newer search has started meanwhile.
        (photos, var shares) = await WithMeaningAsync(query, photos);
        if (version != _searchVersion)
            return;
        var (tags, autoTagNames, cameras, people, dates, places) = counts;

        photos = FilterByCloud(photos);
        // The photo open in the viewer stays listed, at its place, while it is open (PhotoOnShow).
        var renamed = _renamedPaths;
        var keptAdded = false;
        if (KeptOnShow is { } kept)
        {
            var before = AllShown.Select(i => PhotoOnShow.Now(i.Path, renamed)).ToList();
            var at = PhotoOnShow.InsertAt(before, photos.Select(p => p.Path).ToList(), kept);
            if (at >= 0 && await Task.Run(() => _index.GetPhoto(kept)) is { } onShow)
            {
                if (version != _searchVersion)
                    return;
                var withIt = photos.ToList();
                withIt.Insert(Math.Min(at, withIt.Count), onShow);
                photos = withIt;
                keptAdded = true;
            }
        }
        var wasSwitching = _switchingFolder;
        _switchingFolder = false; // before the photos change, so "no photos match" can show for an empty result
        MatchShares = shares; // before the photos, which the grid groups by it
        var items = photos.Select(NewPhotoItem).ToList();
        // The tiles' quality hint icons: at once when the hints are loaded, else as soon as they are.
        if (_qualities is { } qualities)
            ShowQualityHints(items, qualities);
        else
            _ = ShowQualityHintsAsync(items);
        // Similar shots stacked before the photos show, when that is quick; else right after.
        var stacked = _vectors is not null ? await StackShotsAsync(version, items) : null;
        if (version != _searchVersion)
            return;
        AllShown = items;
        KeptOnShowAdded = keptAdded;
        Photos = new ObservableCollection<PhotoItemViewModel>(stacked ?? items);
        if (ReferenceEquals(_renamedPaths, renamed))
            _renamedPaths = null; // the list now has the new paths
        if (stacked is null)
            _ = RestackAsync(version, items);
        if (wasSwitching)
            OnPropertyChanged(nameof(IsLoading));
        AutoTagNames = autoTagNames;
        UpdateTags(tags);
        UpdatePeople(people);
        UpdateCameras(cameras);
        UpdateDates(dates);
        UpdatePlaces(places);
        _countText = photos.Count == 1 ? Tr("1 photo") : Tr("{0:N0} photos", photos.Count);
        if (!IsBusy)
            StatusText = _countText;
    }

    private sealed record Counts(
        IReadOnlyList<(string Tag, int Count)> Tags, IReadOnlySet<string> AutoTagNames, IReadOnlyList<(string Camera, int Count)> Cameras,
        IReadOnlyList<(string Name, int Count)> People, IReadOnlyList<DateCount> Dates, IReadOnlyList<PlaceCount> Places);

    private sealed record KeptCounts(long Change, string? Folder, Counts Counts);

    private KeptCounts? _counts; // set from the search's thread; one reference, so it is read whole

    // The filter lists count the whole library, so they only need counting again after the index changed
    // (or, for the cameras, in another folder). Saves a good part of every search in a large library.
    private Counts LibraryCounts(string? folder)
    {
        var change = _index.ChangeCount;
        if (_counts is { } kept && kept.Change == change && string.Equals(kept.Folder, folder, StringComparison.OrdinalIgnoreCase))
            return kept.Counts;
        var counts = new Counts(_index.GetTagTreeCounts(), _index.GetAutoTagNames(), _index.GetCameraCounts(folder),
                                _index.GetPeopleCounts(), _index.GetDateCounts(), _index.GetPlaceCounts());
        _counts = new KeptCounts(change, folder, counts);
        return counts;
    }

    private void UpdateTags(IReadOnlyList<(string Tag, int Count)> tags)
    {
        // Rebuilt only when the tags changed, keeping which ones are ticked. A ticked tag that
        // no photo carries any more drops out of the filter.
        if (tags.Count == Tags.Count && tags.Zip(Tags).All(p => p.First.Tag == p.Second.Tag && p.First.Count == p.Second.Count))
            return;

        var ticked = new HashSet<string>(Tags.Where(t => t.IsSelected).Select(t => t.Tag), StringComparer.OrdinalIgnoreCase);
        _isUpdatingTags = true;
        Tags.Clear();
        for (var i = 0; i < tags.Count; i++)
        {
            var (tag, count) = tags[i];
            // The list is in tree order, so a level's tags follow right after it.
            var item = new TagFilterViewModel(tag, count, OnTagSelectionChanged)
            {
                IsLevel = i + 1 < tags.Count && tags[i + 1].Tag.StartsWith(tag + PhotoGallery.Core.Metadata.TagTree.Separator, StringComparison.OrdinalIgnoreCase),
            };
            if (ticked.Contains(tag))
                item.IsSelected = true;
            Tags.Add(item);
        }
        _isUpdatingTags = false;

        var stillTicked = Tags.Where(t => t.IsSelected).Select(t => t.Tag).ToList();
        if (stillTicked.Count != _selectedTags.Count)
            SelectedTags = stillTicked;
    }

    /// <summary>Shows only photos with this tag (on top of the tags already ticked).</summary>
    public void FilterByTag(string tag)
    {
        if (Tags.FirstOrDefault(t => t.Tag.Equals(tag, StringComparison.OrdinalIgnoreCase)) is { } item)
            item.IsSelected = true;
    }

    private void UpdateCameras(IReadOnlyList<(string Camera, int Count)> cameras)
    {
        var wanted = cameras.Select(c => new CameraFilterViewModel(c.Camera, $"{c.Camera} ({c.Count:N0})")).ToList();
        if (wanted.SequenceEqual(Cameras.Skip(2)))
            return;

        // Rebuilding the list resets the combo box, so the chosen camera is put back afterwards.
        _isUpdatingCameras = true;
        try
        {
            Cameras = [AllCameras, NoCamera, .. wanted];
            var index = _selectedCamera switch
            {
                null => 0,
                NoCameraKey => 1,
                var camera => wanted.FindIndex(c => c.Camera == camera) is >= 0 and var i ? i + 2 : 0,
            };
            _cameraIndex = -1;
            CameraIndex = index;
        }
        finally
        {
            _isUpdatingCameras = false;
        }

        // The chosen camera has no photos in this folder: show all of them instead.
        if (_selectedCamera is not null && CameraIndex == 0)
        {
            _selectedCamera = null;
            _ = SearchAsync();
        }
    }

    private void OnTagSelectionChanged()
    {
        if (_isUpdatingTags)
            return;
        SelectedTags = Tags.Where(t => t.IsSelected).Select(t => t.Tag).ToList();
    }

    /// <summary>
    /// Takes the metadata panel's edits for the selected files: shown on the photos at once and written in the
    /// background (MainViewModel.SaveQueue.cs), so the panel is free for the next selection right away. False
    /// only when the typed date can't be understood (the panel keeps the edit to fix).
    /// </summary>
    public Task<bool> SaveEditsAsync()
    {
        if (_metadata is null || _indexer is null || !Editor.IsDirty)
            return Task.FromResult(true);

        var items = Editor.Items.ToList();
        var edits = new List<(PhotoItemViewModel Item, MetadataChanges Changes)>();
        foreach (var item in items)
        {
            if (!Editor.TryBuildChanges(item, out var changes))
                return Task.FromResult(false);
            // Only what changes: a removed tag is written only to the photos that have it.
            changes = PhotoEdits.WhatChanges(item.Photo, changes);
            if (!changes.IsEmpty)
                edits.Add((item, changes));
        }

        // What each photo had before, to put back with Undo.
        var before = edits.Select(e => (e.Item, Undo(e.Item.Photo, e.Changes))).ToList();
        QueueSave(edits, before);
        Editor.Load(items);
        return Task.FromResult(true);
    }

    // The changes that undo a save: the fields it changed, back to what the photo had.
    private static MetadataChanges Undo(IndexedPhoto old, MetadataChanges changes) => new()
    {
        Caption = changes.Caption is null ? null : old.Caption ?? "",
        Rating = changes.Rating is null ? null : old.Rating,
        Tags = changes.Tags is null ? null : old.Tags,
        AutoTags = changes.Tags is null ? null : old.AutoTags,
        DateTaken = changes.DateTaken is null ? null : old.DateTaken,
    };

    /// <summary>
    /// Writes many photos' edits behind a progress line, with Stop: the files are written side by side and read
    /// back a group at a time, and the info pane shows each group once (Lasse 2026-12-07: big date shifts,
    /// places and people edits wrote and re-read one file after another). Returns what failed.
    /// </summary>
    private async Task<List<string>> WriteChangesAsync(IReadOnlyList<(PhotoItemViewModel Item, MetadataChanges Changes)> edits,
                                                       Func<int, int, string>? progress = null)
    {
        var failures = new List<string>();
        if (_metadata is null || _indexer is null || _exifTool is null)
            return failures;
        var real = edits.Where(e => !e.Changes.IsEmpty).ToList();
        if (real.Count == 0)
            return failures;
        progress ??= (n, total) => ProgressLabel.Of(Tr("Saving"), n, total);
        await WaitForSavesAsync(); // the info pane's edits are in the files first
        IsBusy = true;
        try
        {
            var done = 0;
            StatusText = progress(1, real.Count);
            await foreach (var group in BatchWriter.WriteAsync(_metadata, _indexer,
                               ((string, MetadataChanges)[])[.. real.Select(e => (e.Item.Path, e.Changes with { SyncOtherDates = e.Changes.DateTaken is not null && _settings.KeepDatesInSync }))],
                               BatchWriter.SideBySide(_exifTool)))
            {
                using (Editor.HoldReloads())
                {
                    foreach (var result in group)
                    {
                        var item = real[done++].Item;
                        if (result.Photo is { } updated)
                            item.Photo = updated;
                        if (result.Error is { } ex)
                            failures.Add(FailureLine(item.FileName, ex));
                    }
                }
                StatusText = progress(done, real.Count);
                if (_stopRequested)
                    break; // Stop in the progress details: what is done stays done
            }
        }
        finally
        {
            IsBusy = false;
            StatusText = _countText;
        }
        return failures;
    }

    /// <summary>
    /// Turns the photos a quarter turn. JPEG and TIFF only get a new orientation tag, so nothing is
    /// re-encoded; other formats are turned pixel by pixel, keeping the version before in .originals.
    /// </summary>
    public async Task RotateAsync(IReadOnlyList<PhotoItemViewModel> items, bool clockwise)
    {
        if (_metadata is null || _indexer is null || items.Count == 0)
            return;

        var rotatable = items.Where(i => i.CanRotate).ToList();
        var skipped = items.Count - rotatable.Count;
        var skippedVideos = items.Count(i => i.IsVideo && !i.CanRotate);
        var failed = 0;

        await WaitForSavesAsync(); // the info pane's edits are in the files first

        IsBusy = true;
        try
        {
            for (var i = 0; i < rotatable.Count; i++)
            {
                if (_stopRequested)
                    break; // Stop in the progress details: what is done stays done
                var item = rotatable[i];
                if (rotatable.Count > 1)
                    StatusText = ProgressLabel.Of(Tr("Rotating photos"), i + 1, rotatable.Count);
                try
                {
                    if (item.IsVideo)
                    {
                        // MP4 and MOV keep a turn in their track header, so the video isn't re-encoded.
                        await _metadata.RotateVideoAsync(item.Path, clockwise);
                        if (await _indexer.RefreshFileAsync(item.Path) is { } updated)
                            item.Photo = updated;
                        await item.ReloadThumbnailAsync();
                    }
                    else if (SupportedFormats.CanRotateLosslessly(item.Path))
                    {
                        var current = item.Photo.Orientation;
                        var next = clockwise ? Orientation.RotateClockwise(current) : Orientation.RotateCounterClockwise(current);
                        await _metadata.WriteAsync(item.Path, new MetadataChanges { Orientation = next });
                        if (await _indexer.RefreshFileAsync(item.Path) is { } updated)
                            item.Photo = updated;
                        await item.ReloadThumbnailAsync();
                    }
                    else
                    {
                        await TurnPixelsAsync(item, clockwise);
                    }
                }
                catch (Exception ex) when (ex is ExifToolException or IOException or UnauthorizedAccessException or NotSupportedException
                                               or System.Runtime.InteropServices.COMException)
                {
                    failed++;
                    ErrorMessage = Tr("Could not rotate {0}: {1}", item.FileName, ex.Message) +
                        (Path.GetExtension(item.Path).ToLowerInvariant() is ".heic" or ".heif"
                            ? " " + Tr("Rotating HEIC needs the HEVC Video Extensions from the Microsoft Store.") : "");
                }
            }
        }
        finally
        {
            IsBusy = false;
            StatusText = _countText;
        }

        var done = rotatable.Count - failed;
        // One photo turned is seen on the photo itself, so only several get a banner.
        if (skipped == 0 && failed == 0 && done > 1)
            Inform(Tr("Rotated {0}.", PhotoCount(done)));
        else if (skipped > 0 && items.Count == 1)
            Warn(PixelTurner.CantRotateHint(items[0].Path));
        else if (skipped > 0 && skippedVideos == skipped)
            Warn(Tr("Rotated {0}. {1} skipped: only MP4, MOV, M4V and 3GP videos can be rotated.", PhotoCount(done), skipped));
        else if (skipped > 0 && skippedVideos == 0)
            Warn(Tr("Rotated {0}. {1} skipped: animated WebP pictures can't be rotated.", PhotoCount(done), skipped));
        else if (skipped > 0)
            Warn(Tr("Rotated {0}. {1} skipped: animated WebP pictures and AVI, MTS, MKV or WMV videos can't be rotated.", PhotoCount(done), skipped));
    }

    /// <summary>"1 photo" or "12 photos".</summary>
    public static string PhotoCount(int count) => count == 1 ? Tr("1 photo") : Tr("{0:N0} photos", count);

    /// <summary>Turns a photo whose format has no orientation tag, by saving its turned pixels as an edit.</summary>
    private async Task TurnPixelsAsync(PhotoItemViewModel item, bool clockwise)
    {
        var path = item.Path;
        var turn = clockwise ? 6 : 8;
        string newPath;
        if (WebpRotation.Handles(path))
        {
            // Windows can't write WebP: SkiaSharp turns it, lossless staying lossless.
            var (width, height) = await Task.Run(() => WebpRotation.TurnedSize(path));
            newPath = await _photoEditor!.SaveEditAsync(path, Path.GetExtension(path), width, height,
                                                        target => Task.Run(() => WebpRotation.Turn(path, target, clockwise)), turn: turn,
                                                        colourProfile: true);
        }
        else if (PixelTurner.Handles(path))
        {
            // GIF: every frame of an animation is turned with Windows' GIF codec.
            var (width, height) = await PixelTurner.TurnedSizeAsync(path);
            newPath = await _photoEditor!.SaveEditAsync(path, Path.GetExtension(path), width, height,
                                                        target => PixelTurner.TurnAsync(path, target, clockwise), turn: turn,
                                                        colourProfile: true);
        }
        else
        {
            // PNG and HEIC: Windows decodes them upright, and its encoders save them again (HEIC needs the HEVC Video Extensions).
            // With a colour profile, the pixels stay in its colours and it is kept (E-16).
            var colourProfile = (await _photoEditor!.InspectAsync(path, Path.GetExtension(path))).ColourProfile;
            var image = await ImageLoader.DecodePixelsAsync(path, uint.MaxValue, keepColours: colourProfile);
            var turned = await Task.Run(() => new DecodedImage(ImageMath.Rotate90(image.Pixels, image.Width, image.Height, clockwise), image.Height, image.Width));
            newPath = await _photoEditor!.SaveEditAsync(path, Path.GetExtension(path), turned.Width, turned.Height,
                                                        target => ImageEncoder.EncodeAsync(turned, target), turn: turn, colourProfile: colourProfile);
        }
        await AfterFileReplacedAsync(item, path, newPath);
    }

    /// <summary>Whether "Make editable" has anything to do in the selected folder (or the whole library).</summary>
    public bool HasReadOnlyPhotos
    {
        get => _hasReadOnlyPhotos;
        private set => SetProperty(ref _hasReadOnlyPhotos, value);
    }

    private List<string> ShownFolders() => SelectedFolder is { } folder ? [folder.FullPath] : [.. _settings.Folders];

    private async Task CheckReadOnlyAsync()
    {
        var folders = ShownFolders();
        var any = await Task.Run(() => folders.Any(ReadOnlyPhotos.HasAny));
        // Another folder may have been picked while this one was checked.
        if (folders.SequenceEqual(ShownFolders()))
            HasReadOnlyPhotos = any;
    }

    /// <summary>
    /// Clears the read-only mark from the photos in the selected folder, or in the whole library when
    /// no folder is selected, so ratings, tags and rotation can be saved into them.
    /// </summary>
    public async Task MakeEditableAsync()
    {
        var folders = ShownFolders();
        var changed = await Task.Run(() => folders.Sum(f => ReadOnlyPhotos.MakeWritable(f)));
        Inform(changed switch
        {
            0 => Tr("No read-only photos found."),
            1 => Tr("1 photo is now editable."),
            _ => Tr("{0:N0} photos are now editable.", changed),
        });
        await CheckReadOnlyAsync();
    }

    /// <summary>Sets one photo's star rating straight away, as the compare view does.</summary>
    public Task SetRatingAsync(PhotoItemViewModel item, int stars)
    {
        var before = Marks((PhotoItemViewModel[])[item]);
        QueueMarks((PhotoItemViewModel[])[item], new MetadataChanges { Rating = stars });
        RememberMarks(Tr("rating of {0}", item.FileName), before);
        return Task.CompletedTask;
    }

    /// <summary>Rates several photos at once, e.g. with the number keys in the grid.</summary>
    public Task SetRatingAsync(IReadOnlyList<PhotoItemViewModel> items, int stars)
    {
        var before = Marks(items);
        QueueMarks(items, new MetadataChanges { Rating = stars });
        RememberMarks(Tr("rating of {0}", PhotoCount(items.Count)), before);
        return Task.CompletedTask;
    }

    // Ratings, flags and reject marks show on the photos at once and are written in the background with the info
    // pane's edits (Lasse 2026-12-07: rating 1,000 photos waited for every file, one after another). They get no
    // banner; Ctrl+Z puts them back, and a file that can't be saved still says so.
    private void QueueMarks(IReadOnlyList<PhotoItemViewModel> items, MetadataChanges changes)
    {
        if (_metadata is null || items.Count == 0)
            return;
        QueueSave(((PhotoItemViewModel, MetadataChanges)[])[.. items.Select(i => (i, changes))], null);
        FlagsChanged?.Invoke();
    }

    /// <summary>
    /// Flags the photos, or unflags them when all of them are flagged already (the P key, like Lightroom).
    /// The flag shows on the thumbnails straight away, so no banner is needed.
    /// </summary>
    public Task ToggleFlagAsync(IReadOnlyList<PhotoItemViewModel> items)
    {
        if (_metadata is null || items.Count == 0)
            return Task.CompletedTask;
        var flag = items.Any(i => !i.Photo.Flagged);
        var before = Marks(items);
        QueueMarks(items, new MetadataChanges { Flagged = flag });
        RememberMarks(flag ? Tr("flag on {0}", PhotoCount(items.Count)) : Tr("removing the flag from {0}", PhotoCount(items.Count)), before);
        return Task.CompletedTask;
    }

    /// <summary>Raised after flags were written, so the info pane can show them.</summary>
    public event Action? FlagsChanged;

    /// <summary>
    /// Moves the date taken of the photos by <paramref name="delta"/> and optionally puts them in a new time zone
    /// (each photo gets that zone's offset on its own date).
    /// The camera's "digitized" date moves by the same amount. Photos without a date are skipped.
    /// </summary>
    public async Task ShiftDatesAsync(IReadOnlyList<PhotoItemViewModel> items, TimeSpan delta, TimeZoneChoice? newZone)
    {
        if (_metadata is null || _indexer is null)
            return;

        var dated = items.Where(i => i.Photo.DateTaken is not null).ToList();
        var failures = await WriteChangesAsync(((PhotoItemViewModel, MetadataChanges)[])[.. dated.Select(item =>
        {
            var date = item.Photo.DateTaken!.Value;
            return (item, new MetadataChanges
            {
                DateTaken = date.Shifted(delta, newZone?.OffsetFor(date.Local + delta)),
                ShiftCreateDateBy = delta,
                SyncOtherDates = _settings.KeepDatesInSync,
            });
        })], (n, total) => ProgressLabel.Of(Tr("Shifting dates"), n, total));

        ErrorMessage = failures.Count == 0 ? null : Tr("Some dates could not be changed.") + " " + string.Join(" ", failures);
        // Re-sort, since the photos' dates have moved.
        await SearchAsync();
        Inform(items.Count > dated.Count
            ? Tr("Changed the date of {0} photo(s); {1} without a date were left alone", dated.Count - failures.Count, items.Count - dated.Count)
            : Tr("Changed the date of {0} photo(s)", dated.Count - failures.Count));
    }

    /// <summary>Writes a GPS position into the photos, or with null removes their GPS information.</summary>
    public Task SetLocationAsync(IReadOnlyList<PhotoItemViewModel> items, GeoPosition? position) =>
        SetLocationsAsync(items.Select(i => (i, position)).ToList(), removing: position is null);

    /// <summary>Writes each photo's own GPS position (estimates, G-3).</summary>
    public Task SetLocationsAsync(IReadOnlyList<(PhotoItemViewModel Item, GeoPosition Position)> placed) =>
        SetLocationsAsync(placed.Select(p => (p.Item, (GeoPosition?)p.Position)).ToList(), removing: false);

    private async Task SetLocationsAsync(IReadOnlyList<(PhotoItemViewModel Item, GeoPosition? Position)> placed, bool removing)
    {
        if (_metadata is null || _indexer is null || placed.Count == 0)
            return;

        var items = placed.Select(p => p.Item).ToList();
        Dictionary<string, TrackMatch> fromTracks = removing ? [] : await TrackFactsAsync(placed);
        var failures = await WriteChangesAsync(((PhotoItemViewModel, MetadataChanges)[])[.. placed.Select(p =>
        {
            var changes = p.Position is { } position ? new MetadataChanges { Location = position } : new MetadataChanges { RemoveLocation = true };
            if (fromTracks.TryGetValue(p.Item.Path, out var track))
                changes = changes with { Altitude = track.Elevation, GpsTimeUtc = track.Utc };
            return (p.Item, changes);
        })], (n, total) => ProgressLabel.Of(Tr("Saving the location"), n, total));

        ErrorMessage = failures.Count == 0 ? null : Tr("Some locations could not be saved.") + " " + string.Join(" ", failures);
        var done = items.Count - failures.Count;
        Inform(removing
            ? Tr("Removed the location from {0} photo(s)", done)
            : Tr("Placed {0} photo(s) on the map", done));
    }

    /// <summary>Writes which way the camera looked into the photo (G-5), set with the map's arrow. Quietly, like a rating.</summary>
    public Task SetDirectionAsync(PhotoItemViewModel item, double degrees)
    {
        // Written in the background like a rating; dragging the arrow again before it is saved joins that save.
        if (_metadata is not null)
            QueueSave(((PhotoItemViewModel, MetadataChanges)[])[(item, new MetadataChanges { Direction = degrees })], null);
        return Task.CompletedTask;
    }

    /// <summary>
    /// The GPS tracks' facts for photos placed where a track was at the time (G-5): its height there and the
    /// moment, so the photo gets the track's altitude and GPS time. A pin dragged away from the track (more than
    /// 100 m) gets neither, since the track's height is then for another place.
    /// </summary>
    private async Task<Dictionary<string, TrackMatch>> TrackFactsAsync(IReadOnlyList<(PhotoItemViewModel Item, GeoPosition? Position)> placed)
    {
        try
        {
            var tracks = await TracksAsync();
            if (tracks.Count == 0)
                return [];
            var options = TrackOptions with { ReplaceExisting = true };
            var positions = placed.Where(p => p.Position is not null)
                                  .ToDictionary(p => p.Item.Path, p => p.Position!.Value, StringComparer.OrdinalIgnoreCase);
            return await Task.Run(() => TrackMatcher.Match(placed.Select(p => p.Item.Photo), tracks, options)
                .Where(m => positions.TryGetValue(m.Path, out var at) && LocationEstimate.Kilometres(at, m.Position) <= 0.1)
                .ToDictionary(m => m.Path, StringComparer.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            App.Trace($"Track facts for the placed photos: {ex.Message}");
            return [];
        }
    }

    /// <summary>
    /// Looks up country, region, city and district for each photo's GPS position (OpenStreetMap Nominatim,
    /// one request per second) and writes them into the file. Photos without GPS are skipped.
    /// </summary>
    public async Task AddPlaceNamesAsync(IReadOnlyList<PhotoItemViewModel> items)
    {
        if (_metadata is null || _indexer is null)
            return;
        if (items.Count == 0)
        {
            Warn(Tr("Select the photos to add place names to."));
            return;
        }

        var located = items.Where(i => i.Photo.Location is not null).ToList();
        var skipped = items.Count - located.Count;
        if (located.Count == 0)
        {
            Warn(Tr("None of the selected photos has a GPS position. Place them on the map first."));
            return;
        }

        _geocoder ??= new ReverseGeocoder(PlaceNameLanguageCode);
        var failures = new List<string>();
        var unknown = 0;
        await WaitForSavesAsync(); // the info pane's edits are in the files first
        IsBusy = true;
        try
        {
            for (var i = 0; i < located.Count; i++)
            {
                if (_stopRequested)
                    break; // Stop in the progress details: what is done stays done
                var item = located[i];
                StatusText = ProgressLabel.Of(Tr("Looking up places"), i + 1, located.Count);
                try
                {
                    var place = await _geocoder.LookUpAsync(item.Photo.Location!.Value);
                    if (place is null)
                    {
                        unknown++;
                        continue;
                    }
                    await _metadata.WriteAsync(item.Path, new MetadataChanges { Place = place, Altitude = await AltitudeToAddAsync(item.Path, item.Photo.Location!.Value) });
                    if (await _indexer.RefreshFileAsync(item.Path) is { } updated)
                        item.Photo = updated;
                }
                catch (HttpRequestException ex)
                {
                    // Without a connection every further lookup fails the same way.
                    failures.Add(Tr("The place lookup did not work ({0}). Check the internet connection.", ex.Message));
                    break;
                }
                catch (Exception ex) when (ex is ExifToolException or IOException or UnauthorizedAccessException or TaskCanceledException)
                {
                    failures.Add(FailureLine(item.FileName, ex));
                }
            }
        }
        finally
        {
            IsBusy = false;
        }

        ErrorMessage = failures.Count == 0 ? null : Tr("Some place names could not be added.") + " " + string.Join(" ", failures);
        var done = located.Count - unknown - failures.Count;
        var notes = new List<string>();
        if (skipped > 0)
            notes.Add(Tr("{0} without GPS skipped", skipped));
        if (unknown > 0)
            notes.Add(Tr("{0} with no place found", unknown));
        Inform(notes.Count > 0
            ? Tr("Added place names to {0} photo(s); {1}", Math.Max(done, 0), string.Join(", ", notes))
            : Tr("Added place names to {0} photo(s)", Math.Max(done, 0)));
    }

    /// <summary>The crop shape the crop tool starts with (a CropRatios key).</summary>
    public string CropRatio => _settings.CropRatio;

    /// <summary>"system", "light" or "dark".</summary>
    public string Theme => _settings.Theme;

    public string Palette => _settings.Palette;

    public void SaveAppearance(string theme, string palette)
    {
        _settings.Theme = theme;
        _settings.Palette = palette;
        _settings.Save(SettingsPath);
    }

    public void SaveCropRatio(string key)
    {
        _settings.CropRatio = key;
        _settings.Save(SettingsPath);
    }

    public static bool IsTagModelInstalled => TagModel.IsInstalled(TagModelFolder);

    /// <summary>The language the tag list is written in ("de" or "en"); Windows' language until the user picks one.</summary>
    public string AutoTagLanguage =>
        _settings.AutoTagging.Language ?? (CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "de" ? "de" : "en");

    /// <summary>The tags auto-tagging may use: the user's list, or the starter list in their language.</summary>
    public IReadOnlyList<string> AutoTagLabels => _settings.AutoTagging.Tags ?? AutoTags.StarterList(AutoTagLanguage);

    public double AutoTagThreshold => _settings.AutoTagging.Threshold;

    /// <summary>Saves the tag list (null means the starter list), its language and how clearly a tag must stand out.</summary>
    public void SaveAutoTagSettings(IReadOnlyList<string>? labels, string language, double threshold)
    {
        var before = (string.Join("\n", AutoTagLabels), AutoTagLanguage, AutoTagThreshold);
        _settings.AutoTagging.Tags = labels?.ToList();
        _settings.AutoTagging.Language = language;
        _settings.AutoTagging.Threshold = Math.Clamp(threshold, 0.01, 0.99);
        _settings.Save(SettingsPath);
        _labelVectors = null;
        // Another list, language or bar: photos that got no tags before may get some now.
        if (before != (string.Join("\n", AutoTagLabels), AutoTagLanguage, AutoTagThreshold))
            _index.ForgetAutoTagSeen();
    }

    /// <summary>Downloads the tagging model once (about 755 MB), showing progress in the filter row.</summary>
    public async Task<bool> DownloadTagModelAsync()
    {
        await WaitForSavesAsync(); // the info pane's edits are in the files first
        IsBusy = true;
        try
        {
            var progress = new Progress<double>(p => StatusText = Tr("Downloading the tagging model… {0:P0}", p));
            await TagModel.DownloadAsync(TagModelFolder, progress);
            Inform(Tr("The tagging model is ready."));
            _ = TagInBackgroundAsync();
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or TaskCanceledException)
        {
            ErrorMessage = Tr("The tagging model could not be downloaded ({0}). Check the internet connection and try again; what was already downloaded is kept.", ex.Message);
            StatusText = "";
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Recognises what is in each photo with the local model and writes the tags from the user's list
    /// that fit well enough, as normal tags noted in the file as auto tags. Earlier auto tags from the list are
    /// replaced; the user's own tags and auto tags from "Auto-tag with other tags…" stay.
    /// </summary>
    public async Task AutoTagAsync(IReadOnlyList<PhotoItemViewModel> items)
    {
        var labels = AutoTagLabels;
        if (labels.Count == 0 && items.Count > 0)
        {
            Warn(Tr("The auto-tag list is empty. Add tags to it in Settings."));
            return;
        }
        await AutoTagWithAsync(items, labels, null, bestOnly: false);
    }

    /// <summary>The tag lists used with "Auto-tag with other tags…", newest first.</summary>
    public IReadOnlyList<IReadOnlyList<string>> OtherTagLists => _settings.AutoTagging.OtherLists;

    /// <summary>Whether "Auto-tag with other tags…" last gave each photo only its best-fitting tag.</summary>
    public bool OtherTagsBestOnly => _settings.AutoTagging.OtherListBestOnly;

    /// <summary>
    /// "Auto-tag with other tags…" (Lasse, 2026-11-30): tags the photos with a list typed for this one job instead
    /// of the settings list, e.g. "indoors, outdoors" to sort a trip (<paramref name="bestOnly"/>: one tag per
    /// photo) or zoo animals (several per photo). The tags are auto tags like any other; running the same words
    /// again replaces their earlier guesses, and other auto tags stay.
    /// </summary>
    public async Task AutoTagWithOtherTagsAsync(IReadOnlyList<PhotoItemViewModel> items, IReadOnlyList<string> labels, bool bestOnly)
    {
        if (labels.Count == 0)
            return;
        _settings.AutoTagging.RememberOtherList(labels);
        _settings.AutoTagging.OtherListBestOnly = bestOnly;
        _settings.Save(SettingsPath);
        await AutoTagWithAsync(items, labels, labels, bestOnly);
    }

    /// <summary>
    /// Removes the auto tags of a typed list from the photos (Lasse, 2026-12-01). Only the photos that have one
    /// of them are written; the user's own tags and other auto tags stay.
    /// </summary>
    public async Task RemoveOtherTagsAsync(IReadOnlyList<PhotoItemViewModel> items, IReadOnlyList<string> labels)
    {
        if (_metadata is null || _indexer is null || labels.Count == 0)
            return;
        var todo = items.Select(i => (Item: i, New: AutoTags.RemoveFromList(i.Photo.Tags, i.Photo.AutoTags, labels)))
                        .Where(x => x.New is not null).ToList();
        if (todo.Count == 0)
        {
            Warn(Tr("None of the selected photos has these auto tags."));
            return;
        }

        var failures = await WriteChangesAsync(((PhotoItemViewModel, MetadataChanges)[])[.. todo.Select(x => (x.Item, new MetadataChanges { Tags = x.New!.Value.Tags, AutoTags = x.New!.Value.AutoTags }))],
            (n, total) => ProgressLabel.Of(Tr("Removing auto tags"), n, total));
        var done = todo.Count - failures.Count;

        ErrorMessage = failures.Count == 0 ? null : Tr("Some auto tags could not be removed.") + " " + string.Join(" ", failures);
        Inform(Tr("Removed auto tags from {0}", PhotoCount(done)));
        await RefreshTagsAsync();
    }

    // Tags the photos with labels (the settings list when otherLabels is null, else those typed for this job).
    private async Task AutoTagWithAsync(IReadOnlyList<PhotoItemViewModel> items, IReadOnlyList<string> labels,
                                        IReadOnlyList<string>? otherLabels, bool bestOnly)
    {
        if (_metadata is null || _indexer is null)
            return;
        if (items.Count == 0)
        {
            Warn(Tr("Select the photos to tag."));
            return;
        }

        var threshold = AutoTagThreshold;
        var failures = new List<string>();
        var tagged = 0;
        var added = 0;
        await WaitForSavesAsync(); // the info pane's edits are in the files first
        IsBusy = true;
        try
        {
            if (!_tagger.IsLoaded)
                StatusText = Tr("Loading the tagging model…");
            float[][] vectors;
            if (otherLabels is null)
                vectors = await LabelVectorsAsync();
            else
            {
                using var tagger = await UseTaggerAsync();
                var language = AutoTagLanguage;
                var prompts = otherLabels.Select(l => AutoTags.Prompt(l, language)).ToList();
                vectors = await Task.Run(() => tagger.Model.EmbedTexts(prompts));
            }

            for (var i = 0; i < items.Count; i++)
            {
                if (_stopRequested)
                    break; // Stop in the progress details: what is done stays done
                var item = items[i];
                StatusText = ProgressLabel.Of(Tr("Auto-tagging photos"), i + 1, items.Count);
                try
                {
                    // The vector kept from an earlier look at the photo, so a new tag list needs no photo opened.
                    var scores = ImageTagger.Scores(await PictureVectorAsync(item.Path, item.IsVideo), vectors);
                    var picked = bestOnly ? AutoTags.PickBest(labels, scores) : AutoTags.Pick(labels, scores, threshold);
                    // Each list replaces only its own earlier guesses, so the two kinds of auto tags live side by side.
                    var (tags, autoTags) = AutoTags.ReplaceFromList(item.Photo.Tags, item.Photo.AutoTags, labels, picked);
                    tagged++;
                    added += picked.Count;
                    if (tags.SequenceEqual(item.Photo.Tags) && autoTags.SequenceEqual(item.Photo.AutoTags, StringComparer.OrdinalIgnoreCase))
                        continue;
                    await _metadata.WriteAsync(item.Path, new MetadataChanges { Tags = tags, AutoTags = autoTags });
                    if (await _indexer.RefreshFileAsync(item.Path) is { } updated)
                        item.Photo = updated;
                }
                catch (Exception ex) when (ex is ExifToolException or IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
                {
                    failures.Add(FailureLine(item.FileName, ex));
                }
            }
        }
        catch (Exception ex) when (ex is Microsoft.ML.OnnxRuntime.OnnxRuntimeException or IOException or InvalidDataException)
        {
            // Downloads are checked for completeness, so the files are kept; the next attempt loads them again.
            _tagger.Drop();
            _labelVectors = null;
            failures.Add(Tr("The tagging model could not be loaded ({0}).", ex.Message));
        }
        finally
        {
            IsBusy = false;
        }

        ErrorMessage = failures.Count == 0 ? null : Tr("Some photos could not be tagged.") + " " + string.Join(" ", failures);
        Inform(Tr("Auto-tagged {0}, tags added: {1}", PhotoCount(tagged), added));
        await RefreshTagsAsync();
    }

    /// <summary>Removes the tags auto-tagging added from the photos; the user's own tags stay.</summary>
    public async Task RemoveAutoTagsAsync(IReadOnlyList<PhotoItemViewModel> items)
    {
        if (_metadata is null || _indexer is null)
            return;
        var tagged = items.Where(i => i.Photo.Tags.Any(t => AutoTags.IsAuto(t, i.Photo.AutoTags))).ToList();
        if (tagged.Count == 0)
        {
            Warn(items.Count == 0 ? Tr("Select the photos to remove auto tags from.") : Tr("None of the selected photos has auto tags."));
            return;
        }

        var failures = await WriteChangesAsync(((PhotoItemViewModel, MetadataChanges)[])[.. tagged.Select(item =>
        {
            var (tags, autoTags) = AutoTags.Replace(item.Photo.Tags, item.Photo.AutoTags, []);
            return (item, new MetadataChanges { Tags = tags, AutoTags = autoTags });
        })], (n, total) => ProgressLabel.Of(Tr("Removing auto tags"), n, total));

        ErrorMessage = failures.Count == 0 ? null : Tr("Some auto tags could not be removed.") + " " + string.Join(" ", failures);
        Inform(Tr("Removed auto tags from {0}", PhotoCount(tagged.Count - failures.Count)));
        await RefreshTagsAsync();
    }

    /// <summary>
    /// Writes a crop (fractions of the photo's width and height), a brightness curve, the Edit pane's sliders and
    /// flips into the photo at full resolution. <paramref name="straighten"/> turns the photo first (degrees,
    /// clockwise, before the flips); the crop was drawn on the straightened, flipped preview. The version before is
    /// kept in the hidden .originals folder.
    /// </summary>
    public async Task<bool> SaveEditAsync(PhotoItemViewModel item, Windows.Foundation.Rect? crop, byte[]? curve,
                                          Adjustments adjustments, bool flipHorizontal, bool flipVertical, double straighten,
                                          Look? look, int lookStrength, IReadOnlyList<RetouchStroke> strokes,
                                          IReadOnlyList<BeautyFace> faces, BeautyParts beautyParts, bool asJpeg,
                                          bool asCopy = false, int noiseStrength = 0,
                                          int deblurStrength = 0, int sharpenStrength = 0, int quickNoiseStrength = 0,
                                          ScaleUpTarget scaleUp = ScaleUpTarget.None, UpscaleQuality scaleUpQuality = UpscaleQuality.Best,
                                          bool scaleUpEvenIfSlow = false)
    {
        if (_photoEditor is null || _indexer is null)
            return false;

        var path = item.Path;
        var extension = EditedExtension(path, asJpeg);

        // The banners shown while saving (the info pane's edits written first) give way to the one for the edit.
        var noticesBefore = Notices.ToList();
        await WaitForSavesAsync(); // the info pane's edits are in the files first

        IsBusy = true;
        StatusText = Tr("Saving the edit of {0}…", item.FileName);
        try
        {
            // A photo with a colour profile (Display P3 from iPhones, Adobe RGB…) is edited in its own colours, and the
            // profile is kept; converted to sRGB, its strongest colours would be lost (E-16).
            var colourProfile = (await _photoEditor.InspectAsync(path, extension)).ColourProfile;
            var image = await ImageLoader.DecodePixelsAsync(path, uint.MaxValue, keepColours: colourProfile);
            var (fullWidth, fullHeight) = (image.Width, image.Height);
            // The grain the model took out for the Edit pane (worked out now if it isn't yet), before anything else (E-12).
            DenoisedPhoto? denoised = null;
            if (noiseStrength > 0)
            {
                denoised = await DenoiseAsync(path, new Progress<double>(p => StatusText = Tr("Reducing noise… {0:P0}", p)));
                StatusText = Tr("Saving the edit of {0}…", item.FileName);
                if (denoised.Noisy.Width != fullWidth || denoised.Noisy.Height != fullHeight)
                    denoised = null;
            }
            // The same for the blur (E-17).
            DeblurredPhoto? deblurred = null;
            if (deblurStrength > 0)
            {
                deblurred = await DeblurAsync(path, new Progress<double>(p => StatusText = Tr("Removing blur… {0:P0}", p)));
                StatusText = Tr("Saving the edit of {0}…", item.FileName);
                if (deblurred.Blurry.Width != fullWidth || deblurred.Blurry.Height != fullHeight)
                    deblurred = null;
            }
            FaceBox? kept = null;
            using var eraser = strokes.Any(k => k.Tool == RetouchTool.Erase) ? await Task.Run(() => UseEraser()) : null;
            image = await Task.Run(() =>
            {
                // The fast noise reduction, or the AI model's (one or the other), first (E-12).
                QuickNoiseReduction.Apply(image.Pixels, image.Width, image.Height, quickNoiseStrength);
                if (denoised is not null)
                    NoiseReduction.Apply(image.Pixels, denoised.Noisy.Pixels, denoised.Clean, noiseStrength);
                if (deblurred is not null)
                    BlurRemoval.Apply(image.Pixels, deblurred.Blurry.Pixels, deblurred.Sharp, deblurStrength);
                // Retouching first, on the photo as it was, where the strokes were placed (E-11).
                Retouch.Apply(image.Pixels, image.Width, image.Height, strokes, eraser?.Model);
                // Beauty too, on the faces where they were found (E-10).
                if (look is { Beauty: true })
                    Beauty.Apply(image.Pixels, image.Width, image.Height, faces, lookStrength, beautyParts);
                if (Math.Abs(straighten) >= 0.01)
                {
                    var (turned, tw, th) = Straighten.Apply(image.Pixels, image.Width, image.Height, straighten);
                    image = new DecodedImage(turned, tw, th);
                }
                var result = image;
                if (crop is { } c)
                {
                    // The frame was drawn on the flipped photo; on the photo as it is, it lies mirrored.
                    if (flipHorizontal)
                        c.X = Math.Max(0, 1 - c.X - c.Width);
                    if (flipVertical)
                        c.Y = Math.Max(0, 1 - c.Y - c.Height);
                    var x = (int)Math.Floor(c.X * image.Width);
                    var y = (int)Math.Floor(c.Y * image.Height);
                    var w = Math.Clamp((int)Math.Round(c.Width * image.Width), 1, image.Width - x);
                    var h = Math.Clamp((int)Math.Round(c.Height * image.Height), 1, image.Height - y);
                    result = new DecodedImage(ImageMath.Crop(image.Pixels, image.Width, image.Height, new PixelRect(x, y, w, h)), w, h);
                    // The part that was kept, so the people named in the photo move with it.
                    kept = new FaceBox((double)x / image.Width, (double)y / image.Height, (double)w / image.Width, (double)h / image.Height);
                }
                if (curve is not null)
                    ImageMath.ApplyCurve(result.Pixels, curve);
                if (look is not null)
                    Looks.Apply(result.Pixels, result.Width, result.Height, look, lookStrength);
                ImageAdjust.Apply(result.Pixels, result.Width, result.Height, adjustments);
                // Sharpening last, on the colours as they end up (E-17).
                Sharpen.Apply(result.Pixels, result.Width, result.Height, sharpenStrength);
                ImageAdjust.Flip(result.Pixels, result.Width, result.Height, flipHorizontal, flipVertical);
                return result;
            });
            // Scaled up last, so every edit is worked out at the photo's own size (see MainViewModel.ScaleUp.cs).
            if (scaleUp != ScaleUpTarget.None)
            {
                var edited = image;
                var scaling = new Progress<double>(p => StatusText = Tr("Scaling up… {0:P0}", p));
                var restoring = new Progress<double>(p => StatusText = Tr("Restoring faces… {0:P0}", p));
                StatusText = Tr("Scaling up… {0:P0}", 0);
                image = await Task.Run(() => ScaleUpPhoto(path, edited, scaleUp, scaleUpQuality, scaleUpEvenIfSlow, scaling, restoring));
                StatusText = Tr("Saving the edit of {0}…", item.FileName);
            }

            // A flip moves the people named in the photo too.
            var newPath = await _photoEditor.SaveEditAsync(path, extension, image.Width, image.Height,
                                                           target => ImageEncoder.EncodeAsync(image, target), kept,
                                                           ImageAdjust.FlipOrientation(flipHorizontal, flipVertical),
                                                           beforeCrop: Math.Abs(straighten) < 0.01 ? null
                                                               : box => Straighten.Box(box, fullWidth, fullHeight, straighten),
                                                           asCopy: asCopy, colourProfile: colourProfile,
                                                           // An HDR JPEG's gain map gets the same shape (E-16).
                                                           geometry: new EditGeometry(straighten, kept, flipHorizontal, flipVertical, Strokes: strokes));
            if (asCopy)
            {
                // The photo stays as it was; the copy joins the library next to it (E-5).
                await _indexer.RefreshFileAsync(newPath);
                await AfterTransferAsync();
                foreach (var notice in Notices.Except(noticesBefore).Where(n => n.Severity == NoticeSeverity.Info).ToList())
                    Notices.Remove(notice);
                Inform(Tr("Saved the edit as a copy: {0}.", Path.GetFileName(newPath)));
                return true;
            }
            await AfterFileReplacedAsync(item, path, newPath);
            foreach (var notice in Notices.Except(noticesBefore).Where(n => n.Severity == NoticeSeverity.Info).ToList())
                Notices.Remove(notice);
            // One banner, and its Undo takes the edit back.
            Inform(newPath == path ? Tr("Saved the edit of {0}.", item.FileName) : Tr("Saved the edit as {0}.", Path.GetFileName(newPath)),
                   () => UndoEditAsync(item));
            return true;
        }
        catch (Exception ex) when (ex is ExifToolException or IOException or UnauthorizedAccessException or NotSupportedException or System.Runtime.InteropServices.COMException
                                       or Microsoft.ML.OnnxRuntime.OnnxRuntimeException or OutOfMemoryException)
        {
            ErrorMessage = Tr("Could not save the edit of {0}: {1}", item.FileName, ex.Message) +
                (extension is ".heic" or ".heif" ? " " + Tr("Saving HEIC needs the HEVC Video Extensions from the Microsoft Store; you can save as JPEG instead.") : "");
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    // HEIC stays HEIC unless JPEG is asked for; formats Windows can't write (WebP, GIF) become JPEG.
    private static string EditedExtension(string path, bool asJpeg)
    {
        var extension = Path.GetExtension(path);
        var isJpeg = extension.ToLowerInvariant() is ".jpg" or ".jpeg" or ".jpe";
        return (asJpeg && !isJpeg) || !ImageEncoder.CanEncode(extension) ? ".jpg" : extension;
    }

    /// <summary>
    /// What saving the edit would lose (HDR, Lightroom's edits), to ask first (E-16); null when the photo can't be
    /// read, and then the save says what went wrong.
    /// </summary>
    public async Task<PhotoEditService.EditCheck?> CheckEditAsync(PhotoItemViewModel item, bool asJpeg)
    {
        if (_photoEditor is null)
            return null;
        await WaitForSavesAsync();
        try
        {
            return await _photoEditor.InspectAsync(item.Path, EditedExtension(item.Path, asJpeg));
        }
        catch (Exception ex) when (ex is ExifToolException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return null;
        }
    }

    public Task UndoEditAsync(PhotoItemViewModel item) =>
        RestoreAsync(item, _photoEditor is null ? null : _photoEditor.UndoAsync, name => Tr("Undid the last edit of {0}", name));

    public Task RevertEditAsync(PhotoItemViewModel item) =>
        RestoreAsync(item, _photoEditor is null ? null : _photoEditor.RevertAsync, name => Tr("Reverted to the original of {0}", name));

    private async Task RestoreAsync(PhotoItemViewModel item, Func<string, CancellationToken, Task<string>>? restore, Func<string, string> done)
    {
        if (restore is null)
            return;
        var path = item.Path;
        await WaitForSavesAsync(); // the info pane's edits are in the files first
        IsBusy = true;
        try
        {
            var restored = await restore(path, CancellationToken.None);
            await AfterFileReplacedAsync(item, path, restored);
            Inform(done(item.FileName));
        }
        catch (Exception ex) when (ex is ExifToolException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ErrorMessage = Tr("Could not restore {0}: {1}", item.FileName, ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    // The file may have a new name (e.g. a HEIC saved as JPEG, or reverted back), so the index follows it.
    private async Task AfterFileReplacedAsync(PhotoItemViewModel item, string oldPath, string newPath)
    {
        if (!string.Equals(oldPath, newPath, StringComparison.OrdinalIgnoreCase))
            await Task.Run(() => _index.Remove((string[])[oldPath]));
        if (await _indexer!.RefreshFileAsync(newPath) is { } updated)
            item.Photo = updated;
        await ForgetPictureAsync(oldPath, newPath);
        await item.ReloadThumbnailAsync();
        StartBackgroundJobsSoon(); // faces, vector, measure and file check for the new pixels
    }

    /// <summary>
    /// After the pixels changed (here or in another app): the faces, picture vector (L-7), fingerprint and
    /// quality measure found before are forgotten, so the background jobs work them out again.
    /// </summary>
    private async Task ForgetPictureAsync(string oldPath, string newPath)
    {
        await Task.Run(() =>
        {
            _index.ForgetFaces(newPath);
            _index.ForgetPictureVector(newPath);
            _index.ForgetPictureHash(newPath);
        });
        ForgetMatcher();
        _vectors?.Remove(oldPath);
        _vectors?.Remove(newPath);
        await ForgetQualityAsync(oldPath, newPath);
    }

    private async Task RefreshTagsAsync()
    {
        var (tags, autoTagNames) = await Task.Run(() => (_index.GetTagTreeCounts(), _index.GetAutoTagNames()));
        AutoTagNames = autoTagNames;
        UpdateTags(tags);
    }

    /// <summary>The tags auto-tagging added on every photo that has them.</summary>
    public IReadOnlySet<string> AutoTagNames { get; private set; } = new HashSet<string>();

    /// <summary>Whether the library's tag came from auto-tagging (shown with a mark).</summary>
    public bool IsAutoTag(string tag) => AutoTags.IsAuto(tag) || AutoTagNames.Contains(tag);

    /// <summary>Synchronous on purpose: the app exits as soon as the window's Closed handler returns.</summary>
    public void Dispose()
    {
        StopWatching();
        _upload?.Cancel();
        _googleAuth?.Dispose();
        _microsoftAuth?.Dispose();
        _exifTool?.Dispose();
        _index.Dispose();
        _musicIndex?.Dispose();
        _geocoder?.Dispose();
        _elevation?.Dispose();
        _tagger.Dispose();
        _beatFinder.Dispose();
        _moodFinder.Dispose();
        _eraser.Dispose();
        _beautyAnalyzer.Dispose();
        _faceAnalyzer.Dispose();
        _denoiser.Dispose();
        _deblurrer.Dispose();
    }
}
