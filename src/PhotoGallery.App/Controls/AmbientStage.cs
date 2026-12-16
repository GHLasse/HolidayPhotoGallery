using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using PhotoGallery.App.Imaging;
using PhotoGallery.Core.Library;

namespace PhotoGallery.App.Controls;

/// <summary>
/// Draws the ambient slideshow moves that are web pages (DS-2: the page turn, the globe flight and the map trip) in a
/// WebView2 in front of the slideshow's two picture layers. Once loaded, the WebView2 stays up for the whole show, its page
/// transparent and empty between moves ("parked"): showing and collapsing it for each move made it hand a stale, empty or
/// half-drawn picture to the screen for a frame or more at the start and end of a move (Lasse 2026-12-16), because a
/// collapsed WebView2 drops its picture and has to resize and draw again from nothing when it comes back.
/// A move is a handshake: the page is told which photos to use, draws the first moment at 1 % first (so every picture is
/// decoded and on the GPU), then covers the app's photo with exactly the same picture and only then says "ready". At the end
/// it says "settled" on the new photo; the app draws that photo under the page, waits until the compositor has drawn it,
/// and only then lets the page dissolve away. Photos reach the page as JPEG copies in a temporary folder (deleted again when
/// the show ends); nothing goes to the network. Every step is written to activity.log ("stage ..." lines, ms since the move began).
/// </summary>
internal sealed class AmbientStage(WebView2 web, string assetFolder = "ambient", string page = "ambient.html")
{
    private const string PhotoHost = "ambient-photos.photogallery.local";

    private readonly string _pageHost = assetFolder + ".photogallery.local";
    private readonly string _name = page.Split('?')[0];

    private static readonly string s_photoFolder = Path.Combine(LibrarySettings.DefaultDataFolder, "slideshow-cache");

    private readonly Dictionary<string, Task<string?>> _photos = new(StringComparer.OrdinalIgnoreCase);
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    private TaskCompletionSource<bool>? _ready, _done;
    private Task? _init;
    private long _moveStart;

    // Counts the moves: a hand-over still waiting when the next move begins must not empty the page under it.
    private int _move;

    /// <summary>Writes one step of the stage to activity.log, with the time since the move began.</summary>
    public void Mark(string what) => App.Trace($"stage {_name}: {what} (+{_clock.ElapsedMilliseconds - _moveStart} ms)");

    /// <summary>A new move begins now (the times in the log count from here).</summary>
    public void BeginMove()
    {
        _move++;
        _moveStart = _clock.ElapsedMilliseconds;
    }

    /// <summary>
    /// Loads the page if needed and parks it, empty and transparent, over the pictures for the show. From now on it is
    /// not collapsed again until the show ends, so nothing has to be drawn from nothing at the start of a move.
    /// </summary>
    public async Task StartAsync()
    {
        await InitAsync();
        if (!IsReady)
        {
            Hide();
            return;
        }
        await ResetAsync();
        web.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
        App.Trace($"stage {_name}: parked for the show ({Size()})");
    }

    /// <summary>Makes sure the page is up in front of the pictures for a move (it normally is: parked since the show began).</summary>
    public async Task ShowAsync()
    {
        if (web.Visibility == Microsoft.UI.Xaml.Visibility.Visible)
            return;
        Mark("was not parked, shown now");
        web.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
        await RenderedFramesAsync(4);
        await Task.Delay(80);
    }

    /// <summary>Takes the page away (when the show ends, or when the page could not be used).</summary>
    public void Hide()
    {
        _move++;
        // A WebView2 ignores Translation and Opacity, so it can only be taken away whole.
        web.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
    }

    private string Size()
    {
        var scale = web.XamlRoot?.RasterizationScale ?? 1;
        return $"{web.ActualWidth * scale:0}x{web.ActualHeight * scale:0} px at {scale:0.##}x";
    }

    /// <summary>Waits until the compositor has drawn this many more frames of the window (so a change made before is on screen).</summary>
    private static Task RenderedFramesAsync(int frames)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var left = frames;
        void OnRendering(object? sender, object e)
        {
            if (--left > 0)
                return;
            Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= OnRendering;
            done.TrySetResult();
        }
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += OnRendering;
        return Task.WhenAny(done.Task, Task.Delay(500)).ContinueWith(_ =>
        {
            // Rendering is only raised while something animates: don't wait for ever when nothing does.
            if (!done.Task.IsCompleted)
                Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= OnRendering;
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>Whether the page is loaded and can be used.</summary>
    public bool IsReady { get; private set; }

    public Task InitAsync() => _init ??= InitCoreAsync();

    private async Task InitCoreAsync()
    {
        try
        {
            Directory.CreateDirectory(s_photoFolder);
            // Its own browser data (and so its own browser): the page must not colour-manage the photos for the screen, as the
            // app's own pictures are not either, or the page's copy of a photo looks a little different from the app's and the
            // change between them shows at the start and end of every move on a screen with a colour profile.
            var environment = await CoreWebView2Environment.CreateWithOptionsAsync(null, Path.Combine(LibrarySettings.DefaultDataFolder, "WebView2-slideshow"),
                                                                                  new CoreWebView2EnvironmentOptions { AdditionalBrowserArguments = "--force-color-profile=srgb" });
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
            // It loaded while 1 pixel big (a collapsed WebView2 does not load its page); now it takes the whole stage once,
            // long before the first move, and stays there (transparent) for the show: StartAsync.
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
                case "trace":
                    Mark("page " + (doc.RootElement.TryGetProperty("text", out var tx) ? tx.GetString() : ""));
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

    /// <summary>
    /// Builds a move in the page. True when the page covers the app's photo with exactly the same picture (all of the
    /// move's pictures decoded and drawn once) and is ready to move.
    /// </summary>
    public async Task<bool> PrepareAsync(string specJson, TimeSpan timeout)
    {
        if (!IsReady)
            return false;
        var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ready = ready;
        try
        {
            Mark($"prepare ({Size()})");
            await web.CoreWebView2.ExecuteScriptAsync($"A.prepare({specJson})");
            using var cts = new CancellationTokenSource(timeout);
            using var _ = cts.Token.Register(() => ready.TrySetResult(false));
            var ok = await ready.Task;
            Mark(ok ? "ready: the page covers the photo" : "not ready (timed out or failed)");
            return ok;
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
            Mark("go");
            await web.CoreWebView2.ExecuteScriptAsync("A.go()");
            using var cts = new CancellationTokenSource(timeout);
            using var _ = cts.Token.Register(() => done.TrySetResult(false));
            var ok = await done.Task;
            Mark(ok ? "settled on the new photo" : "stopped or timed out");
            return ok;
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

    /// <summary>
    /// The app shows the new photo itself now, under the page: once the compositor has drawn it, the page dissolves away
    /// over it (the two pictures are the same, so nothing seems to change) and stays parked, empty and transparent.
    /// </summary>
    public async void Finish()
    {
        try
        {
            if (!IsReady)
                return;
            var move = _move;
            Mark("hand-over: the app's new photo is under the page");
            await RenderedFramesAsync(3);
            await Task.Delay(50);
            if (move != _move)
                return;
            Mark("page dissolves away");
            await web.CoreWebView2.ExecuteScriptAsync("A.finish ? A.finish() : A.reset()");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            App.Trace("ambient finish: " + ex.Message);
        }
    }

    /// <summary>Empties the page at once (it stays where it is).</summary>
    public async void Clear() => await ResetAsync();

    private async Task ResetAsync()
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
