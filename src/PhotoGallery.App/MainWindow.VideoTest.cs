using System.Diagnostics;
using Microsoft.Graphics.Canvas;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using PhotoGallery.App.Video;
using PhotoGallery.App.ViewModels;
using PhotoGallery.Core.Library;
using PhotoGallery.Core.Video;
using Windows.Storage.Streams;
using static PhotoGallery.Core.Localization.Strings;

namespace PhotoGallery.App;

/// <summary>
/// "Save slideshow as video", the proof (PR 1): Ctrl+K "Save test video" makes a 20 second MP4 that fades a card, slides
/// photos onto a light table (Win2D) and flies the plane over the globe (the travel page in a WebView2, one picture
/// taken per frame). It shows that every kind of frame source of the real slideshow can end up in one video file.
/// </summary>
public sealed partial class MainWindow
{
    private bool _savingTestVideo;

    private async void SaveTestVideo(bool withGlobe = true)
    {
        if (_savingTestVideo)
            return;
        _savingTestVideo = true;
        var format = VideoFormat.Hd;
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Holiday Photo Gallery", "Test video.mp4");
        using var cancel = new CancellationTokenSource();
        var web = new WebView2 { Width = 960, Height = 540, DefaultBackgroundColor = Microsoft.UI.Colors.Black };
        var progressBar = new ProgressBar { Minimum = 0, Maximum = 1, Value = 0, Margin = new Thickness(0, 12, 0, 4) };
        var progressText = new TextBlock { Text = Tr("Getting ready…") };
        var stopwatch = Stopwatch.StartNew();
        try
        {
            var ready = new TaskCompletionSource();
            CoreWebView2? core = null;
            if (withGlobe)
            {
                var environment = await CoreWebView2Environment.CreateWithOptionsAsync(null, Path.Combine(LibrarySettings.DefaultDataFolder, "WebView2"),
                                                                                      new CoreWebView2EnvironmentOptions());
                await web.EnsureCoreWebView2Async(environment);
                core = web.CoreWebView2;
                core.SetVirtualHostNameToFolderMapping(TravelPageHost, Path.Combine(AppContext.BaseDirectory, "Assets", "travel"), CoreWebView2HostResourceAccessKind.Allow);
                core.Settings.AreDevToolsEnabled = false;
                core.Settings.IsStatusBarEnabled = false;
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.IsZoomControlEnabled = false;
                core.WebMessageReceived += (_, args) =>
                {
                    if (args.WebMessageAsJson.Contains("\"ready\"", StringComparison.Ordinal))
                        ready.TrySetResult();
                };
                web.Source = new Uri($"https://{TravelPageHost}/travel.html?bare=1&autoplay=0&lang={Uri.EscapeDataString(PhotoGallery.Core.Localization.Strings.Language)}&theme={Uri.EscapeDataString(System.Text.Json.JsonSerializer.Serialize(TravelTheme()))}");

            }
            else
                web.Visibility = Visibility.Collapsed;

            var panel = new StackPanel();
            panel.Children.Add(web);
            panel.Children.Add(progressBar);
            panel.Children.Add(progressText);
            var dialog = new ContentDialog
            {
                XamlRoot = Root.XamlRoot,
                Title = Tr("Saving the test video"),
                Content = panel,
                CloseButtonText = Tr("Cancel"),
                DefaultButton = ContentDialogButton.Close,
            };
            var dialogTask = dialog.ShowThemedAsync();   // stays open while the video is made; Cancel closes it and stops the work
            _ = dialogTask.AsTask().ContinueWith(_ => { try { cancel.Cancel(); } catch (ObjectDisposedException) { } }, TaskScheduler.Default);

            if (withGlobe)
                await Task.WhenAny(ready.Task, Task.Delay(TimeSpan.FromSeconds(20)));
            App.Trace($"save test video: start, globe {withGlobe}");
            var device = CanvasDevice.GetSharedDevice();

            // The encoder asks for frames on its own thread, but a WebView2 may only be used on the UI thread.
            Task<CanvasBitmap?> GlobeFrame(double t)
            {
                var done = new TaskCompletionSource<CanvasBitmap?>();
                if (!DispatcherQueue.TryEnqueue(async () =>
                    {
                        try { done.SetResult(await GlobeFrameOnUiThread(t)); }
                        catch (Exception ex) { done.SetException(ex); }
                    }))
                    done.SetException(new InvalidOperationException("The window is closing."));
                return done.Task;
            }

            async Task<CanvasBitmap?> GlobeFrameOnUiThread(double t)
            {
                if (core is null)
                    return null;
                if (t < 0.0001)
                    App.Trace("save test video: first globe picture");
                // The page draws the picture for t; two animation frames later it is on screen and can be taken.
                var expression = $"window.travel.setTime({t.ToString("0.#####", System.Globalization.CultureInfo.InvariantCulture)}); new Promise(r => requestAnimationFrame(() => requestAnimationFrame(r)))";
                await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", System.Text.Json.JsonSerializer.Serialize(new { expression, awaitPromise = true }));
                using var stream = new InMemoryRandomAccessStream();
                await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream);
                stream.Seek(0);
                return await CanvasBitmap.LoadAsync(device, stream);
            }

            var renderer = new TestVideoRenderer(format, GlobeFrame);
            // The sound: the first built-in song, to prove that songs can be decoded and mixed into the video.
            AudioMix? audio = null;
            var source = ViewModel.MusicSource;
            if (source.Tracks.FirstOrDefault(t => !t.Pending && source.PathOf(t) is not null) is { } song)
            {
                var songPath = source.PathOf(song)!;
                audio = new AudioMix([new MixTrack(() => PcmDecoder.Decode(songPath), TimeSpan.Zero, TestVideoTimeline.Length, 0.8, TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(2))],
                                     TestVideoTimeline.Length);
            }
            App.Trace($"save test video: sound {(audio is null ? "none (no built-in song found)" : "from a built-in song")}");
            var encoder = new VideoEncoder(format, TestVideoTimeline.Length, renderer.RenderAsync, audio);
            var progress = new Progress<int>(frame =>
            {
                if (frame % 60 == 0)
                    App.Trace($"save test video: frame {frame} of {encoder.FrameCount}");
                progressBar.Value = frame / (double)encoder.FrameCount;
                progressText.Text = Tr("{0}: {1} of {2}", Tr("Video frames made"), frame, encoder.FrameCount);
            });
            await encoder.SaveAsync(path, progress, cancel.Token);
            App.Trace("save test video: done");
            dialog.Hide();

            var seconds = (int)Math.Round(stopwatch.Elapsed.TotalSeconds);
            ViewModel.Offer(Tr("The test video is saved ({0} s to make).", seconds), (NoticeAction[])
            [
                new NoticeAction(Tr("Play"), () => { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); return Task.CompletedTask; }),
                new NoticeAction(Tr("Show in File Explorer"), () => { Process.Start("explorer.exe", $"/select,\"{path}\""); return Task.CompletedTask; }),
            ]);
        }
        catch (Exception ex) when (ex is OperationCanceledException || cancel.IsCancellationRequested)
        {
            ViewModel.Inform(Tr("Saving the test video was cancelled."));
        }
        catch (Exception ex)
        {
            App.Trace("save test video: " + ex);
            ViewModel.Warn(Tr("The video could not be saved: {0}", ex.Message));
        }
        finally
        {
            web.Close();
            _savingTestVideo = false;
        }
    }
}
