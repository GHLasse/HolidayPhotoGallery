using System.Diagnostics;
using System.Reflection;
using PhotoGallery.Core.Settings;
using PhotoGallery.App.Native;
using PhotoGallery.Core;
using PhotoGallery.Core.Albums;
using PhotoGallery.Core.Cloud;
using PhotoGallery.Core.Library;
using static PhotoGallery.Core.Localization.Strings;

namespace PhotoGallery.App.ViewModels;

/// <summary>
/// What Google Photos and OneDrive share: which photos are up there, filtering by it, and uploading
/// albums and photos in the background.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>Which photos are on one service: from the album files, and the app's list of photos uploaded without an album.</summary>
    private sealed class CloudState(string looseUploadsFile)
    {
        public string LooseUploadsFile { get; } = looseUploadsFile;

        public Dictionary<string, string>? LooseUploads { get; set; }

        public HashSet<string> Uploaded { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private readonly Dictionary<CloudService, CloudState> _clouds = new()
    {
        [CloudService.GooglePhotos] = new(Path.Combine(DataFolder, "google-uploads.json")),
        [CloudService.OneDrive] = new(Path.Combine(DataFolder, "onedrive-uploads.json")),
    };

    private CancellationTokenSource? _upload;
    private string _uploadText = "";
    private bool _onGoogleOnly, _notOnGoogleOnly, _onOneDriveOnly, _notOnOneDriveOnly;

    public static string DisplayName(CloudService service) => service == CloudService.GooglePhotos ? "Google Photos" : "OneDrive";

    /// <summary>A value the build server put into the app (from the repository's secrets), or null.</summary>
    private static string? BuiltInValue(string key) =>
        typeof(MainViewModel).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(m => m.Key == key)?.Value is { Length: > 0 } value ? value : null;

    /// <summary>The app's Esri key for sharp satellite pictures on the map (from the build server), or null.</summary>
    public static string? SatelliteKey => BuiltInValue("EsriApiKey");

    /// <summary>
    /// Opens a web page in the default browser. Only https addresses: a link can come from an album file in a
    /// folder someone else made, and Windows would run a program for a file:// or network address.
    /// </summary>
    public static void OpenInBrowser(Uri uri)
    {
        if (!WebLinks.IsSafe(uri))
        {
            App.Trace($"link not opened, not an https address: {uri.Scheme}");
            return;
        }
        Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
    }

    /// <summary>What the running upload is doing, for the progress ring in the title bar; empty when nothing uploads.</summary>
    public string UploadText
    {
        get => _uploadText;
        private set
        {
            if (SetProperty(ref _uploadText, value))
                OnPropertyChanged(nameof(IsUploading));
        }
    }

    public bool IsUploading => UploadText.Length > 0;

    public void CancelUpload() => _upload?.Cancel();

    // ---- Filters: on a service, or not yet. Each pair excludes its other half. ----

    public bool OnGoogleOnly
    {
        get => _onGoogleOnly;
        set => SetCloudFilter(ref _onGoogleOnly, value, () => NotOnGoogleOnly = false);
    }

    public bool NotOnGoogleOnly
    {
        get => _notOnGoogleOnly;
        set => SetCloudFilter(ref _notOnGoogleOnly, value, () => OnGoogleOnly = false);
    }

    public bool OnOneDriveOnly
    {
        get => _onOneDriveOnly;
        set => SetCloudFilter(ref _onOneDriveOnly, value, () => NotOnOneDriveOnly = false);
    }

    public bool NotOnOneDriveOnly
    {
        get => _notOnOneDriveOnly;
        set => SetCloudFilter(ref _notOnOneDriveOnly, value, () => OnOneDriveOnly = false);
    }

    private bool IsCloudFilterActive => OnGoogleOnly || NotOnGoogleOnly || OnOneDriveOnly || NotOnOneDriveOnly;

    private void SetCloudFilter(ref bool field, bool value, Action clearOther, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (!SetProperty(ref field, value, name))
            return;
        if (value)
            clearOther();
        _ = SearchAsync();
    }

    private bool IsOn(CloudService service, string path) =>
        _clouds[service].Uploaded.Contains(path) || (service == CloudService.OneDrive && OneDrivePathFor(path) is not null);

    private IReadOnlyList<IndexedPhoto> FilterByCloud(IReadOnlyList<IndexedPhoto> photos)
    {
        if (!IsCloudFilterActive)
            return photos;
        return photos.Where(p =>
            (!OnGoogleOnly || IsOn(CloudService.GooglePhotos, p.Path)) &&
            (!NotOnGoogleOnly || !IsOn(CloudService.GooglePhotos, p.Path)) &&
            (!OnOneDriveOnly || IsOn(CloudService.OneDrive, p.Path)) &&
            (!NotOnOneDriveOnly || !IsOn(CloudService.OneDrive, p.Path))).ToList();
    }

    // The tile for a photo is kept from one search to the next, with its thumbnail, so changing a filter
    // in a large library doesn't load every thumbnail again.
    private readonly Dictionary<string, PhotoItemViewModel> _photoItems = new(StringComparer.OrdinalIgnoreCase);

    private PhotoItemViewModel NewPhotoItem(IndexedPhoto photo)
    {
        if (_photoItems.TryGetValue(photo.Path, out var item))
        {
            // Only a real change is passed on: the info pane reloads whenever a shown photo changes.
            if (!item.Photo.HasSameValues(photo))
            {
                var fileChanged = item.Photo.FileModifiedUtc != photo.FileModifiedUtc || item.Photo.FileSize != photo.FileSize;
                item.Photo = photo;
                if (fileChanged)
                    item.ForgetThumbnail();
            }
        }
        else
        {
            item = _photoItems[photo.Path] = new PhotoItemViewModel(photo);
        }
        item.IsOnGoogle = IsOn(CloudService.GooglePhotos, photo.Path);
        item.IsOnOneDrive = IsOn(CloudService.OneDrive, photo.Path);
        return item;
    }

    /// <summary>Reads which photos are on each service (from the album files and the app's lists), and marks them in the grid.</summary>
    public async Task LoadCloudUploadsAsync()
    {
        var roots = _settings.Folders.ToList();
        foreach (var (service, state) in _clouds)
        {
            // Started without waiting for it, so a failure here used to leave the marks empty without a word.
            var watch = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                (state.LooseUploads, state.Uploaded) = await Task.Run(() =>
                {
                    var loose = state.LooseUploads ?? LoadLooseUploads(service, state, roots);
                    return (loose, CloudUpload.UploadedPaths(service, roots, loose.Keys));
                });
                App.Trace($"cloud marks: {DisplayName(service)} {state.Uploaded.Count} photos, {watch.ElapsedMilliseconds} ms");
            }
            catch (Exception ex)
            {
                App.Trace($"cloud marks: {DisplayName(service)} failed: {ex}");
                Warn(Tr("Could not check which photos are in {0}: {1}", DisplayName(service), ex.Message));
            }
        }
        foreach (var item in Photos)
        {
            item.IsOnGoogle = IsOn(CloudService.GooglePhotos, item.Path);
            item.IsOnOneDrive = IsOn(CloudService.OneDrive, item.Path);
        }
        if (IsCloudFilterActive)
            await SearchAsync();
    }

    /// <summary>Uploads the album's photos (not those of albums inside it) to an album of the same name.</summary>
    public async Task UploadAlbumAsync(CloudService service, string folder)
    {
        var photos = await Task.Run(() => _index.Search(new PhotoQuery { Folder = folder })
            .Where(p => string.Equals(FindAlbumFor(p.Path), folder, StringComparison.OrdinalIgnoreCase))
            .Select(p => new UploadPhoto(p.Path, p.Caption))
            .ToList());
        if (photos.Count == 0)
        {
            Warn(Tr("“{0}” has no photos to upload.", AlbumName(folder)));
            return;
        }
        await UploadAsync(service, ((string?, List<UploadPhoto>)[])[(folder, photos)]);
    }

    /// <summary>
    /// Uploads the photos, each into the album there of the album it belongs to; or all of them into
    /// <paramref name="into"/>, an album already on the service.
    /// </summary>
    public Task UploadPhotosAsync(CloudService service, IReadOnlyList<PhotoItemViewModel> items, (CloudAlbumLink Link, string Name)? into = null) =>
        into is not null
            ? UploadAsync(service, ((string?, List<UploadPhoto>)[])[(null, items.Select(i => new UploadPhoto(i.Path, i.Photo.Caption)).ToList())], into)
            : UploadAsync(service, items
                .GroupBy(i => FindAlbumFor(i.Path), StringComparer.OrdinalIgnoreCase)
                .Select(g => (g.Key, g.Select(i => new UploadPhoto(i.Path, i.Photo.Caption)).ToList()))
                .ToList());

    public bool IsSignedIn(CloudService service) => service == CloudService.GooglePhotos ? IsGoogleSignedIn : IsOneDriveSignedIn;

    /// <summary>Runs in the background: the app stays usable, and the title bar shows how far it got.</summary>
    private async Task UploadAsync(CloudService service, IReadOnlyList<(string? Album, List<UploadPhoto> Photos)> groups,
        (CloudAlbumLink Link, string Name)? into = null)
    {
        var name = DisplayName(service);
        if (IsUploading)
        {
            Warn(Tr("An upload is still running. Start the next one when it has finished."));
            return;
        }
        if (CreateCloud(service) is not { } cloud)
        {
            Warn(Tr("Connect to {0} first: Settings › {1}.", name, Tr(SettingsCatalog.PageNameOf(SettingId.GooglePhotos))));
            return;
        }

        // Without the GPS position (Settings): a copy goes up instead, made just before it is sent.
        Func<UploadPhoto, CancellationToken, Task<UploadPhoto>>? prepare = null;
        if (_settings.SendWithoutGps)
        {
            if (_exifTool is not { } exifTool)
            {
                Warn(Tr("Nothing was uploaded: ExifTool, which takes the GPS position out, was not found."));
                return;
            }
            var folder = Path.Combine(OutgoingFolder, "Upload");
            prepare = (photo, ct) => OutgoingCopies.WithoutGpsAsync(exifTool, photo, folder, ct);
        }

        var state = _clouds[service];
        using var cancel = new CancellationTokenSource();
        _upload = cancel;
        var total = groups.Sum(g => g.Photos.Count);
        var done = 0;
        int uploaded = 0, already = 0, failed = 0;
        string? firstError = null;
        var datesSynced = 0;
        try
        {
            // The dates first ("Keep all dates in sync"), so the service sorts the photos by the date taken.
            UploadText = Tr("Checking the dates before the upload…");
            datesSynced = await SyncDatesBeforeSendingAsync(groups.SelectMany(g => g.Photos).Select(p => p.Path).ToList(), cancel.Token);
            UploadText = ProgressLabel.Of(Tr("Uploading to {0}", name), 0, total);
            using (cloud as IDisposable)
            {
                var roots = _settings.Folders.ToList();
                var linkedAlbums = await Task.Run(() => CloudUpload.LinkedAlbums(service, roots));
                foreach (var (album, list) in groups)
                {
                    var before = done;
                    var progress = new Progress<UploadProgress>(p =>
                    {
                        UploadText = ProgressLabel.Of(Tr("Uploading to {0}", name), before + list.Count - p.Total + p.Done, total);
                        // Each batch shows its marks at once, not only when the whole upload is through.
                        if (p.NewlyUploaded is { Count: > 0 } newly)
                            MarkUploaded(service, newly, true);
                    });
                    state.LooseUploads ??= LoadLooseUploads(service, state, roots);
                    var loose = state.LooseUploads;
                    var elsewhere = linkedAlbums.Where(l => !string.Equals(l.Key, album, StringComparison.OrdinalIgnoreCase))
                        .Select(l => l.Value).ToHashSet();
                    string? saveError = null;
                    var result = await Task.Run(() => CloudUpload.UploadAsync(cloud, album, list, progress, cancel.Token, loose, into, prepare,
                        elsewhere, () => saveError ??= TrySaveLooseUploads(service, state)));
                    if (saveError is not null)
                        Warn(Tr("Couldn't save which photos were uploaded: {0}", saveError));
                    done += list.Count;
                    uploaded += result.Uploaded;
                    already += result.AlreadyThere;
                    failed += result.Failed;
                    firstError ??= result.FirstError;
                }
            }
            Inform(datesSynced > 0
                ? Summary(name, uploaded, already, failed) + " " + Tr("Dates brought in line with the date taken in {0} first.", PhotoCount(datesSynced))
                : Summary(name, uploaded, already, failed));
            if (firstError is not null)
                Warn(Tr("Not uploaded: {0}", firstError));
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            Inform(Tr("Upload stopped. {0} Upload again to send the rest.", Summary(name, uploaded, already, failed)));
        }
        catch (CloudSignInRequiredException ex)
        {
            CloudSignInExpired(service);
            ErrorMessage = ex.Message;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException
                                       or Core.ExifTool.ExifToolException
                                       or Core.GooglePhotos.GooglePhotosException or Core.OneDrive.OneDriveException)
        {
            ErrorMessage = Tr("The upload to {0} stopped: {1} {2}", name, ex.Message, Summary(name, uploaded, already, failed));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Anything unexpected (e.g. an answer Google never gave before) stops the upload, not the app.
            App.Trace($"upload to {service} failed: {ex}");
            ErrorMessage = Tr("The upload to {0} stopped: {1} {2}", name, ex.Message, Summary(name, uploaded, already, failed));
        }
        finally
        {
            _upload = null;
            UploadText = "";
        }
        await LoadCloudUploadsAsync();
        if (IsAlbumView)
            await LoadAlbumsAsync();
    }

    private ICloudPhotos? CreateCloud(CloudService service) =>
        service == CloudService.GooglePhotos ? CreateGooglePhotos() : CreateOneDrive();

    /// <summary>Services whose saved sign-in was turned down since the app started, so Settings can say why it is signed out.</summary>
    private readonly HashSet<CloudService> _expiredSignIns = [];

    /// <summary>
    /// After a <see cref="CloudSignInRequiredException"/>: when the service turned the saved sign-in down, it is
    /// forgotten, so Settings › Linked apps shows "Sign in" instead of "Connected".
    /// </summary>
    private void CloudSignInExpired(CloudService service)
    {
        if (service == CloudService.GooglePhotos && _googleAuth is { IsSignedIn: false })
        {
            SignOutOfGoogle();
            _expiredSignIns.Add(service);
        }
        else if (service == CloudService.OneDrive && _microsoftAuth is { IsSignedIn: false })
        {
            SignOutOfOneDrive();
            _expiredSignIns.Add(service);
        }
    }

    /// <summary>Whether the service turned the saved sign-in down since the app started (and nobody signed in again).</summary>
    public bool SignInExpired(CloudService service) => _expiredSignIns.Contains(service) && !IsSignedIn(service);

    /// <summary>
    /// Asks the service whether the saved sign-in still works, so Settings doesn't show "Connected" for one
    /// that has run out. True when it was turned down and is now forgotten; being offline changes nothing.
    /// </summary>
    public async Task<bool> CheckSignInAsync(CloudService service)
    {
        if (!IsSignedIn(service))
            return false;
        (CreateCloud(service) as IDisposable)?.Dispose(); // Makes the sign-in session; it outlives the client.
        OAuthSession? auth = service == CloudService.GooglePhotos ? _googleAuth : _microsoftAuth;
        if (auth is null)
            return false;
        try
        {
            await Task.Run(() => auth.GetAccessTokenAsync());
            return false;
        }
        catch (CloudSignInRequiredException ex)
        {
            App.Trace($"{service} sign-in check: {ex.Message}");
            CloudSignInExpired(service);
            return !IsSignedIn(service);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or ObjectDisposedException)
        {
            return false;
        }
    }

    // The app's own list, and the hidden lists in the photos' folders, which survive losing the app's data.
    private static Dictionary<string, string> LoadLooseUploads(CloudService service, CloudState state, IReadOnlyList<string> roots)
    {
        var loose = CloudUpload.LoadLooseUploads(state.LooseUploadsFile);
        var inFolders = UploadFile.Find(service, roots);
        // Lists from before the folder files existed are copied into the folders once.
        var missing = loose.Where(u => !inFolders.ContainsKey(u.Key) && File.Exists(u.Key)).ToDictionary();
        if (missing.Count > 0)
            UploadFile.Save(service, missing);
        foreach (var (path, id) in inFolders)
            loose.TryAdd(path, id);
        return loose;
    }

    // Called from the upload after every batch, off the UI thread; returns why it failed, or null.
    private static string? TrySaveLooseUploads(CloudService service, CloudState state)
    {
        try
        {
            Dictionary<string, string> items;
            lock (state)
                items = new Dictionary<string, string>(state.LooseUploads!, StringComparer.OrdinalIgnoreCase);
            UploadFile.Save(service, items);
            CloudUpload.SaveLooseUploads(state.LooseUploadsFile, items);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }
    }

    /// <summary>Shows or clears the service's mark on the photos in the grid, and in the cloud filter.</summary>
    private void MarkUploaded(CloudService service, IEnumerable<string> paths, bool on)
    {
        var state = _clouds[service];
        foreach (var path in paths)
        {
            if (on)
                state.Uploaded.Add(path);
            else
                state.Uploaded.Remove(path);
            if (_photoItems.TryGetValue(path, out var item))
            {
                if (service == CloudService.GooglePhotos)
                    item.IsOnGoogle = IsOn(service, path);
                else
                    item.IsOnOneDrive = IsOn(service, path);
            }
        }
    }

    private static string Summary(string name, int uploaded, int already, int failed)
    {
        var parts = new List<string> { uploaded == 1 ? Tr("1 photo uploaded to {0}.", name) : Tr("{0:N0} photos uploaded to {1}.", uploaded, name) };
        if (already > 0)
            parts.Add(already == 1 ? Tr("1 was already there.") : Tr("{0:N0} were already there.", already));
        if (failed > 0)
            parts.Add(failed == 1 ? Tr("1 didn't upload.") : Tr("{0:N0} didn't upload.", failed));
        return string.Join(' ', parts);
    }

    /// <summary>Runs the browser sign-in and keeps the sign-in it gives. Returns why it failed, or null.</summary>
    private static async Task<string?> SignInAsync(OAuthSession auth, CloudService service, CancellationToken cancellationToken)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(10));
            CloudCredentials.Save(service, await auth.SignInAsync(OpenInBrowser, timeout.Token));
            return null;
        }
        catch (OperationCanceledException)
        {
            return cancellationToken.IsCancellationRequested ? Tr("Sign-in cancelled.") : Tr("The sign-in took too long. Please try again.");
        }
        catch (CloudSignInRequiredException ex)
        {
            return ex.Message;
        }
        catch (HttpRequestException ex)
        {
            return Tr("Couldn't reach {0} ({1}). Check the internet connection.", DisplayName(service), ex.Message);
        }
    }
}
