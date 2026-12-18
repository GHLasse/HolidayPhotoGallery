using System.Globalization;
using System.Text.Json;
using Microsoft.Graphics.Canvas;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PhotoGallery.App.Controls;
using PhotoGallery.Core.Metadata;
using PhotoGallery.Core.Slideshow;
using PhotoGallery.Core.Video;
using static PhotoGallery.Core.Localization.Strings;

namespace PhotoGallery.App.Video;

/// <summary>
/// The moves that are web pages in the player (the page turn, the flight over the globe, the trip over the map), for a
/// saved video: each page is built off screen as in the player, then shown moment by moment (<c>A.seek</c>) and taken as
/// a picture, which the renderer draws as the whole frame. A WebView2 may only be used on the UI thread, so every
/// picture is asked for there, from the encoder's own thread.
/// </summary>
public sealed class PageMoves(DispatcherQueue queue, Panel host, ShowScript script, VideoFormat format, CultureInfo culture,
                              Func<Slide, Slide, Task<IReadOnlyList<GeoPosition>>>? tripPath) : IDisposable
{
    private const uint PhotoSize = 2560, NeighbourSize = 640;

    private readonly Dictionary<string, AmbientStage?> _stages = [];
    private readonly List<WebView2> _views = [];
    private readonly HashSet<int> _failed = [];
    private int _prepared = -1;
    private AmbientStage? _active;
    private bool _disposed;

    /// <summary>How many moves could not be built and came out as a plain fade.</summary>
    public int FailedMoves => _failed.Count;

    /// <summary>The picture of the move that starts at a step, at a moment from 0 to 1 (null: it can't be drawn).</summary>
    public Task<CanvasBitmap?> FrameAsync(int index, double t)
    {
        var done = new TaskCompletionSource<CanvasBitmap?>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!queue.TryEnqueue(async () =>
            {
                try
                {
                    done.SetResult(await FrameOnUiThreadAsync(index, t));
                }
                catch (Exception ex)
                {
                    App.Trace($"page move {index}: {ex.Message}");
                    done.SetResult(null);
                }
            }))
            done.SetResult(null);
        return done.Task;
    }

    private async Task<CanvasBitmap?> FrameOnUiThreadAsync(int index, double t)
    {
        if (_disposed || _failed.Contains(index))
            return null;
        if (_prepared != index)
        {
            _prepared = index;
            _active = null;
            _active = await PrepareAsync(index);
            if (_active is null)
            {
                _failed.Add(index);
                App.Trace($"save video: the page move at slide {index + 1} could not be built (shown as a plain fade)");
                return null;
            }
        }
        return _active is null ? null : await _active.CaptureAsync(t, CanvasDevice.GetSharedDevice());
    }

    /// <summary>The index <see cref="FrameAsync"/> takes for the flight from home that opens a show.</summary>
    public const int DepartureIndex = -1;

    private async Task<AmbientStage?> PrepareAsync(int index)
    {
        var move = index == DepartureIndex ? script.Departure?.Move : script.Steps[index].Transition;
        if (move is null)
            return null;
        var kind = move is TravelTransition ? "travel" : move is TripTransition ? "trip" : "ambient";
        var stage = await StageAsync(kind);
        if (stage is null)
            return null;
        var spec = await BuildSpecAsync(stage, index, move);
        if (spec is null)
            return null;
        return await stage.PrepareAsync(spec, TimeSpan.FromSeconds(25)) ? stage : null;
    }

    private async Task<AmbientStage?> StageAsync(string kind)
    {
        if (_stages.TryGetValue(kind, out var known))
            return known;
        var web = new WebView2 { Width = 1, Height = 1, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false, IsTabStop = false };
        // In the window's stretching row and column: in the first row (sized to its content) the page, as big as the video,
        // pushed the title bar to the middle of the window and the library to the bottom (Lasse 2026-12-16).
        if (host is Grid grid)
        {
            Grid.SetRow(web, Math.Max(0, grid.RowDefinitions.Count - 1));
            Grid.SetColumn(web, Math.Min(2, Math.Max(0, grid.ColumnDefinitions.Count - 1)));
        }
        host.Children.Add(web);
        _views.Add(web);
        var stage = kind switch
        {
            "travel" => new AmbientStage(web, "travel", $"travel.html?mode=slide&lang={Uri.EscapeDataString(Language)}"),
            "trip" => new AmbientStage(web, "travel", "trip.html"),
            _ => new AmbientStage(web),
        };
        await stage.StartAsync();
        if (!stage.IsReady)
        {
            _stages[kind] = null;
            return null;
        }
        // The pages are taken at the size of the video (at most Full HD, which the renderer scales up for 4K).
        var scale = host.XamlRoot?.RasterizationScale ?? 1;
        var shrink = Math.Min(1.0, 1920.0 / format.Width);
        stage.SizeTo(format.Width * shrink / scale, format.Height * shrink / scale);
        _stages[kind] = stage;
        return stage;
    }

    private async Task<string?> BuildSpecAsync(AmbientStage stage, int index, ISlideTransition move)
    {
        var slides = script.Steps.Select(step => step.Slide).ToList();
        if (index == DepartureIndex && move is TravelTransition home)
        {
            // The flight from home: no photo to leave, the first photo grows out of its pin.
            var first = await stage.PhotoUrlAsync(slides[0].Path, PhotoSize);
            if (first is null)
                return null;
            return JsonSerializer.Serialize(new
            {
                seconds = home.NaturalDuration.TotalSeconds,
                from = new { lat = home.From.Latitude, lon = home.From.Longitude, name = home.From.Name ?? "" },
                to = new { lat = home.To.Latitude, lon = home.To.Longitude, name = home.To.Name ?? "" },
                theme = MainWindow.TravelTheme(),
                photos = new object?[] { null, new { url = first } },
            });
        }
        var from = slides[index - 1];
        var to = slides[index];
        if (move is TravelTransition or TripTransition)
        {
            var files = await Task.WhenAll(new[] { from, to }.Select(p => stage.PhotoUrlAsync(p.Path, PhotoSize)));
            if (files[0] is null || files[1] is null)
                return null;
            if (move is TravelTransition travel)
                return JsonSerializer.Serialize(new
                {
                    seconds = travel.Duration.TotalSeconds,
                    from = new { lat = travel.From.Latitude, lon = travel.From.Longitude, name = travel.From.Name ?? "" },
                    to = new { lat = travel.To.Latitude, lon = travel.To.Longitude, name = travel.To.Name ?? "" },
                    theme = MainWindow.TravelTheme(),
                    photos = files.Select(url => new { url }),
                });
            var trip = (TripTransition)move;
            IReadOnlyList<GeoPosition> path = [];
            try
            {
                path = tripPath is { } findPath ? await findPath(from, to) : [];
            }
            catch (Exception ex)
            {
                App.Trace($"trip path: {ex.Message}");
            }
            return JsonSerializer.Serialize(new
            {
                seconds = trip.Duration.TotalSeconds,
                vehicle = trip.Vehicle == TripVehicle.Boat ? "boat" : "car",
                path = path.Select(p => new[] { p.Latitude, p.Longitude }),
                from = new { lat = trip.From.Latitude, lon = trip.From.Longitude, name = trip.From.Name ?? "" },
                to = new { lat = trip.To.Latitude, lon = trip.To.Longitude, name = trip.To.Name ?? "" },
                theme = MainWindow.TravelTheme(),
                photos = files.Select(url => new { url }),
            });
        }
        // The page turn: the two photos and seven more on each side, as the player gives it.
        var photos = new List<Slide> { from, to };
        for (var k = 0; k < 7; k++)
            photos.Add(NearPhoto(slides, index - 2 - k, to));
        for (var k = 0; k < 7; k++)
            photos.Add(NearPhoto(slides, index + 1 + k, to));
        var urls = await Task.WhenAll(photos.Select((p, i) => stage.PhotoUrlAsync(p.Path, i < 2 ? PhotoSize : NeighbourSize)));
        if (urls[0] is null || urls[1] is null)
            return null;
        var list = photos.Select((p, i) => new { url = urls[i] ?? urls[1], date = p.Taken?.ToString("d MMMM", culture) ?? "" });
        return JsonSerializer.Serialize(new { kind = "flight", theme = MainWindow.AmbientTheme(), photos = list });
    }

    private static Slide NearPhoto(IReadOnlyList<Slide> slides, int index, Slide fallback)
    {
        for (var step = 0; step < slides.Count; step++)
        {
            var slide = slides[((index + step) % slides.Count + slides.Count) % slides.Count];
            if (!slide.IsVideo)
                return slide;
        }
        return fallback;
    }

    /// <summary>Takes the pages away again (the video is finished or stopped).</summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        queue.TryEnqueue(() =>
        {
            foreach (var view in _views)
            {
                try
                {
                    host.Children.Remove(view);
                    view.Close();
                }
                catch (Exception ex)
                {
                    App.Trace("page moves: " + ex.Message);
                }
            }
            _views.Clear();
        });
    }
}
