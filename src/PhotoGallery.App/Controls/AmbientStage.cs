using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using PhotoGallery.App.Imaging;
using PhotoGallery.Core.Library;

namespace PhotoGallery.App.Controls;

/// <summary>
/// Draws the ambient slideshow moves (DS-2: the light table and the page-turn flight) in a WebView2 that sits in front
/// of the slideshow's two picture layers, transparent and empty between moves. The page
/// (Assets/ambient/ambient.html) is told which photos to use, shows the outgoing photo exactly as it rests on screen
/// ("ready"), then moves when told to ("settled" when it has settled on the new photo, full screen). Photos reach the page
/// as JPEG copies in a temporary folder (deleted again when the show ends); nothing goes to the network.
/// </summary>
internal sealed class AmbientStage(WebView2 web, string assetFolder = "ambient", string page = "ambient.html")
{
    private const string PhotoHost = "ambient-photos.photogallery.local";

    private readonly string _pageHost = assetFolder + ".photogallery.local";

    private static readonly string s_photoFolder = Path.Combine(LibrarySettings.DefaultDataFolder, "slideshow-cache");

    private readonly Dictionary<string, Task<string?>> _photos = new(StringComparer.OrdinalIgnoreCase);
    private TaskCompletionSource<bool>? _ready, _done;
    private Task? _init;

    private int _shown;

    /// <summary>
    /// Puts the page in front of the pictures for a move (it is collapsed otherwise, so it can never hide a photo, and costs nothing between moves) and gives it a moment to get its size.
    /// </summary>
    public async Task ShowAsync()
    {
        _shown++;
        web.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
        await Task.Delay(80);
    }

    /// <summary>Takes the page away again (at once).</summary>
    public void Hide()
    {
        _shown++;
        // A WebView2 is a window of its own: it always sits in front of the XAML and ignores Translation and Opacity.
        web.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
    }

    /// <summary>Whether the page is loaded and can be used.</summary>
    public bool IsReady { get; private set; }

    public Task InitAsync() => _init ??= InitCoreAsync();

    private async Task InitCoreAsync()
    {
        try
        {
            Directory.CreateDirectory(s_photoFolder);
            var environment = await CoreWebView2Environment.CreateWithOptionsAsync(null, Path.Combine(LibrarySettings.DefaultDataFolder, "WebView2"),
                                                                                  new CoreWebView2EnvironmentOptions());
            web.DefaultBackgroundColor = Microsoft.UI.Colors.Transparent; // as the panorama's page (MainWindow.Panorama)
            await web.EnsureCoreWebView2Async(environment);
            var core = web.CoreWebView2;
            core.SetVirtualHostNameToFolderMapping(_pageHost, Path.Combine(AppContext.BaseDirectory, "Assets", assetFolder), CoreWebView2HostResourceAccessKind.Allow);
            core.SetVirtualHostNameToFolderMapping(PhotoHost, s_photoFolder, CoreWebView2HostResourceAccessKind.Allow);
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.IsPasswordAutosaveEnabled = false;
            core.Settings.IsGeneralAutofillEnabled = false;
            core.WebMessageReceived += OnMessage;
            var loaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _ready = loaded;
            web.Source = new Uri($"https://{_pageHost}/{page}");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            timeout.Token.Register(() => loaded.TrySetResult(false));
            IsReady = await loaded.Task;
            _ready = null;
            App.Trace($"ambient stage {page}: {(IsReady ? "ready" : "did not load")}");
            Hide(); // it only loaded while 1 pixel big: now it is out of the way until a move needs it
            web.Width = double.NaN;
            web.Height = double.NaN;
            web.HorizontalAlignment = Microsoft.UI.Xaml.HorizontalAlignment.Stretch;
            web.VerticalAlignment = Microsoft.UI.Xaml.VerticalAlignment.Stretch;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            App.Trace("ambient stage: " + ex.Message);
            IsReady = false;
        }
    }

    private void OnMessage(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        try
        {
            using var doc = JsonDocument.Parse(args.WebMessageAsJson);
            var type = doc.RootElement.TryGetProperty("type", out var t) ? t.GetString() : null;
            switch (type)
            {
                case "loaded":
                case "ready":
                    _ready?.TrySetResult(true);
                    break;
                case "stats":
                    App.Trace("ambient frames: " + (doc.RootElement.TryGetProperty("text", out var x) ? x.GetString() : ""));
                    break;
                case "settled":
                    _done?.TrySetResult(true);
                    break;
                case "error":
                    App.Trace("ambient stage: " + (doc.RootElement.TryGetProperty("message", out var m) ? m.GetString() : "error"));
                    _ready?.TrySetResult(false);
                    _done?.TrySetResult(false);
                    break;
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            App.Trace("ambient stage message: " + ex.Message);
        }
    }

    /// <summary>The URL of a JPEG copy of a photo for the page, made once (null if it can't be made).</summary>
    public Task<string?> PhotoUrlAsync(string path, uint maxSize)
    {
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToLowerInvariant() + "|" + maxSize)))[..24];
        lock (_photos)
        {
            if (!_photos.TryGetValue(key, out var task))
                _photos[key] = task = MakePhotoAsync(path, maxSize, key);
            return task;
        }
    }

    private static async Task<string?> MakePhotoAsync(string path, uint maxSize, string key)
    {
        try
        {
            var file = Path.Combine(s_photoFolder, key + ".jpg");
            if (!File.Exists(file))
            {
                var image = await ImageLoader.DecodePixelsAsync(path, maxSize);
                var bytes = await ImageEncoder.EncodeJpegAsync(image, (uint)image.Width, (uint)image.Height);
                await File.WriteAllBytesAsync(file, bytes);
            }
            return $"https://{PhotoHost}/{key}.jpg";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            App.Trace("ambient photo: " + ex.Message);
            return null;
        }
    }

    /// <summary>Builds a move in the page. True when the page shows the outgoing photo and is ready to move.</summary>
    public async Task<bool> PrepareAsync(string specJson, TimeSpan timeout)
    {
        if (!IsReady)
            return false;
        var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ready = ready;
        try
        {
            await web.CoreWebView2.ExecuteScriptAsync($"A.prepare({specJson})");
            using var cts = new CancellationTokenSource(timeout);
            using var _ = cts.Token.Register(() => ready.TrySetResult(false));
            return await ready.Task;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            App.Trace("ambient prepare: " + ex.Message);
            return false;
        }
        finally
        {
            _ready = null;
        }
    }

    /// <summary>Starts the prepared move; true when it ran to its end (false when stopped, timed out or failed).</summary>
    public async Task<bool> GoAsync(TimeSpan timeout)
    {
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _done = done;
        try
        {
            await web.CoreWebView2.ExecuteScriptAsync("A.go()");
            using var cts = new CancellationTokenSource(timeout);
            using var _ = cts.Token.Register(() => done.TrySetResult(false));
            return await done.Task;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            App.Trace("ambient go: " + ex.Message);
            return false;
        }
        finally
        {
            _done = null;
        }
    }

    /// <summary>Stops waiting for the move now (a key was pressed during it).</summary>
    public void Stop() => _done?.TrySetResult(false);

    /// <summary>The app shows the new photo itself now: the page dissolves away over it and empties.</summary>
    public async void Finish()
    {
        try
        {
            if (IsReady)
            {
                var shown = _shown;
                // The page's last picture is the same as the app's now, so it stays up while the app's photo is drawn
                // and then goes away at once (a dissolve let the half-drawn photo underneath flicker through).
                await Task.Delay(280);
                if (shown == _shown)
                {
                    // Empty the page first and give it a moment to paint empty, then take it away: a window hidden while it still
                    // holds the last picture shows that picture for a moment when it comes back for the next move.
                    await web.CoreWebView2.ExecuteScriptAsync("A.reset()");
                    await Task.Delay(80);
                    if (shown == _shown)
                        Hide();
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            App.Trace("ambient finish: " + ex.Message);
        }
    }

    /// <summary>Empties the page at once.</summary>
    public async void Clear()
    {
        try
        {
            if (IsReady)
                await web.CoreWebView2.ExecuteScriptAsync("A.reset()");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            App.Trace("ambient reset: " + ex.Message);
        }
    }

    /// <summary>Deletes the temporary copies of the photos.</summary>
    public void DeletePhotos()
    {
        lock (_photos)
            _photos.Clear();
        try
        {
            if (Directory.Exists(s_photoFolder))
                foreach (var file in Directory.EnumerateFiles(s_photoFolder, "*.jpg"))
                    File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Trace("ambient photos: " + ex.Message);
        }
    }
}
