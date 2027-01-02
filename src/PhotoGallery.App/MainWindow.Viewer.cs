using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PhotoGallery.App.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using PhotoGallery.App.Imaging;
using PhotoGallery.App.ViewModels;
using PhotoGallery.Core.Viewing;
using Windows.Foundation;

namespace PhotoGallery.App;

/// <summary>
/// The viewer's motion and calm: the photo grows out of its tile when opened and the viewer fades away
/// when closed; the controls fade while the mouse rests; a filmstrip shows the photos around this one;
/// L dims the room (dark grey, then black).
/// </summary>
public sealed partial class MainWindow
{
    private static readonly TimeSpan ViewerIdle = TimeSpan.FromSeconds(2.5);

    private DispatcherQueueTimer? _viewerIdleTimer;
    private int _viewerLights;
    private bool _viewerClosing;
    private bool _syncingStrip;
    // The opening flight: the photo is shown once both the flight has landed and the photo is decoded.
    private int _flightVersion;
    private bool _flightDone = true, _viewerImageReady;

    // The viewer decodes at screen size; zoomed in, the photo is decoded again in more detail. Only the
    // picture changes: edits keep working on the screen-size pixels, and an edit being previewed is left alone.
    private async Task ShowSharperPhotoAsync()
    {
        if (_viewerIndex < 0 || _viewerIndex >= _viewerItems.Count || IsEditing)
            return;
        var version = _viewerLoadVersion;
        try
        {
            var pixels = await ImageLoader.DecodePixelsAsync(_viewerItems[_viewerIndex].Path, 6000);
            var source = await ImageLoader.ToImageSourceAsync(pixels);
            if (version == _viewerLoadVersion && !IsEditing)
                ViewerCanvas.Source = source;
            else
                ImageLoader.Release(source); // stepped on meanwhile
        }
        catch (Exception)
        {
            // The screen-size picture stays.
        }
    }

    private void SetUpViewerMotion()
    {
        foreach (var control in new UIElement[] { ViewerPreviousButton, ViewerNextButton })
            control.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(SlideMs) };
        ViewerCanvas.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(167) };
        ViewerCanvas.ZoomedIn += async (_, _) => await ShowSharperPhotoAsync();
        // handledEventsToo: the crop frame takes the pointer for itself while it is dragged.
        ViewerLayer.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, _) => ShowViewerControls()), true);
        _viewerIdleTimer = DispatcherQueue.CreateTimer();
        _viewerIdleTimer.Interval = ViewerIdle;
        _viewerIdleTimer.IsRepeating = false;
        _viewerIdleTimer.Tick += (_, _) =>
        {
            if (IsViewerOpen && !IsEditing)
                SetViewerControlsOpacity(0);
        };
    }

    private void ShowViewerControls()
    {
        SetViewerControlsOpacity(1);
        _viewerIdleTimer?.Stop();
        _viewerIdleTimer?.Start();
    }

    private void SetViewerControlsOpacity(double opacity)
    {
        ViewerTopBar.Opacity = ViewerPreviousButton.Opacity = ViewerNextButton.Opacity = opacity;
        ViewerStrip.Opacity = opacity;
    }

    /// <summary>
    /// The arrows beside the photo show only where there is a photo to go to: none back at the first photo of the
    /// folder or album, none on at the last (Lasse 2026-12-08: there it did nothing but confuse).
    /// </summary>
    private void UpdateViewerArrows()
    {
        var count = _viewerItems.Count;
        ViewerPreviousButton.Visibility = Filmstrip.ShowsPrevious(count, _viewerIndex) ? Visibility.Visible : Visibility.Collapsed;
        ViewerNextButton.Visibility = Filmstrip.ShowsNext(count, _viewerIndex) ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Where the tile's thumbnail is on screen, relative to the window's content.</summary>
    private Rect? TileImageBounds(PhotoItemViewModel item)
    {
        if (item.Thumbnail is null || PhotoGrid.ContainerFromItem(item) is not UIElement container)
            return null;
        var image = Descendants(container).OfType<Image>().FirstOrDefault(i => ReferenceEquals(i.Source, item.Thumbnail));
        if (image is null || image.ActualWidth < 1 || image.ActualHeight < 1)
            return null;
        return image.TransformToVisual(Root).TransformBounds(new Rect(0, 0, image.ActualWidth, image.ActualHeight));
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            yield return child;
            foreach (var descendant in Descendants(child))
                yield return descendant;
        }
    }

    /// <summary>Fades the viewer in, with the tile's thumbnail growing to where the photo will be.</summary>
    private void StartOpenMotion(PhotoItemViewModel item, Rect? tile)
    {
        try
        {
            StartOpenMotionCore(item, tile);
        }
        catch (Exception e)
        {
            // An animation WinUI refuses must never stop the photo from opening: it just shows, without the motion.
            App.Trace($"viewer open motion skipped: {e.Message}");
            ++_flightVersion;
            _flightDone = true;
            ViewerFlyer.Visibility = Visibility.Collapsed;
            ViewerFlyer.Source = null;
            ViewerLayer.Opacity = ViewerCanvas.Opacity = 1;
        }
    }

    private void StartOpenMotionCore(PhotoItemViewModel item, Rect? tile)
    {
        var version = ++_flightVersion;
        _viewerClosing = false;
        _viewerImageReady = false;
        ViewerLayer.IsHitTestVisible = true;
        ViewerFlyer.Visibility = Visibility.Collapsed;
        if (!s_animations)
        {
            _flightDone = true;
            ViewerLayer.Opacity = ViewerCanvas.Opacity = 1;
            return;
        }

        var storyboard = new Storyboard();
        AnimateDouble(storyboard, ViewerLayer, "Opacity", 0, 1, 167);
        ViewerLayer.UpdateLayout();
        if (tile is { } from && ViewerCanvas.ActualWidth > 0 && ViewerCanvas.ActualHeight > 0)
        {
            var origin = ViewerLayer.TransformToVisual(Root).TransformPoint(new Point(0, 0));
            from = new Rect(from.X - origin.X, from.Y - origin.Y, from.Width, from.Height);
            var canvas = ViewerCanvas.TransformToVisual(ViewerLayer).TransformBounds(
                new Rect(0, 0, ViewerCanvas.ActualWidth, ViewerCanvas.ActualHeight));
            var to = Fit(canvas, from.Width / from.Height);

            ViewerFlyer.Source = item.Thumbnail;
            ViewerFlyer.Margin = new Thickness(to.X, to.Y, 0, 0);
            ViewerFlyer.Width = to.Width;
            ViewerFlyer.Height = to.Height;
            ViewerFlyer.Opacity = 1;
            ViewerFlyer.Visibility = Visibility.Visible;
            var transform = new CompositeTransform();
            ViewerFlyer.RenderTransform = transform;
            var scale = from.Width / to.Width;
            AnimateDouble(storyboard, transform, "ScaleX", scale, 1, SlideMs);
            AnimateDouble(storyboard, transform, "ScaleY", scale, 1, SlideMs);
            AnimateDouble(storyboard, transform, "TranslateX", from.X - to.X, 0, SlideMs);
            AnimateDouble(storyboard, transform, "TranslateY", from.Y - to.Y, 0, SlideMs);
            ViewerCanvas.Opacity = 0;
            _flightDone = false;
            storyboard.Completed += (_, _) =>
            {
                if (version != _flightVersion)
                    return;
                _flightDone = true;
                RevealViewerImage();
            };
        }
        else
        {
            _flightDone = true;
            ViewerCanvas.Opacity = 1;
        }
        storyboard.Begin();
    }

    // The largest rectangle of this shape that fits in the area, centred, as the viewer shows a photo.
    private static Rect Fit(Rect area, double aspect)
    {
        var width = Math.Min(area.Width, area.Height * aspect);
        var height = width / aspect;
        return new Rect(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height);
    }

    /// <summary>Called when the photo is decoded (or failed): it takes over from the flying thumbnail.</summary>
    private void OnViewerImageReady()
    {
        _viewerImageReady = true;
        RevealViewerImage();
    }

    private void RevealViewerImage()
    {
        if (!_flightDone || !_viewerImageReady)
            return;
        ViewerCanvas.Opacity = 1; // its own opacity transition fades it in
        if (ViewerFlyer.Visibility != Visibility.Visible)
            return;
        var version = _flightVersion;
        try
        {
            var storyboard = new Storyboard();
            AnimateDouble(storyboard, ViewerFlyer, "Opacity", 1, 0, 167);
            storyboard.Completed += (_, _) =>
            {
                if (version != _flightVersion)
                    return;
                ViewerFlyer.Visibility = Visibility.Collapsed;
                ViewerFlyer.Source = null;
            };
            storyboard.Begin();
        }
        catch (Exception e)
        {
            App.Trace($"viewer reveal motion skipped: {e.Message}");
            ViewerFlyer.Visibility = Visibility.Collapsed;
            ViewerFlyer.Source = null;
        }
    }

    /// <summary>Fades the viewer out, then takes it away; it no longer takes keys or clicks meanwhile.</summary>
    private void StartCloseMotion()
    {
        var version = ++_flightVersion;
        _viewerIdleTimer?.Stop();
        DropPhotoGlide();
        ViewerFlyer.Visibility = Visibility.Collapsed;
        ViewerFlyer.Source = null;
        if (!s_animations)
        {
            ViewerLayer.Visibility = Visibility.Collapsed;
            ViewerCanvas.Source = null;
            return;
        }
        _viewerClosing = true;
        ViewerLayer.IsHitTestVisible = false;
        void Gone()
        {
            _viewerClosing = false;
            ViewerLayer.Visibility = Visibility.Collapsed;
            ViewerCanvas.Source = null; // kept while fading, so the photo goes with the viewer
            ViewerLayer.IsHitTestVisible = true;
        }
        try
        {
            var storyboard = new Storyboard();
            AnimateDouble(storyboard, ViewerLayer, "Opacity", 1, 0, 167);
            storyboard.Completed += (_, _) =>
            {
                if (version == _flightVersion)
                    Gone();
            };
            storyboard.Begin();
        }
        catch (Exception e)
        {
            App.Trace($"viewer close motion skipped: {e.Message}");
            ViewerLayer.Opacity = 1;
            Gone();
        }
    }

    // ---- Filmstrip ----

    // The tile marked as the one on show: a ring in the accent colour, the others fade back.
    private PhotoItemViewModel? _stripCurrent;

    // The stretch of photos the strip holds (Core Filmstrip): never the whole folder or library, which made the
    // strip so long that Windows stopped clipping it and its tiles drew over the Edit pane (Lasse 2026-12-02/08).
    private List<PhotoItemViewModel> _stripItems = [];
    private List<PhotoItemViewModel>? _stripSource;
    private int _stripStart;

    // Where the photo on show sits in the strip.
    private int StripIndex => _viewerIndex - _stripStart;

    private void SyncViewerStrip()
    {
        _syncingStrip = true;
        try
        {
            var count = _viewerItems.Count;
            var start = Filmstrip.Start(count, _viewerIndex, ReferenceEquals(_stripSource, _viewerItems) ? _stripStart : -1);
            var length = Filmstrip.Length(count, start);
            var same = ReferenceEquals(_stripSource, _viewerItems) && start == _stripStart && length == _stripItems.Count
                       && ReferenceEquals(ViewerStrip.ItemsSource, _stripItems)
                       && (length == 0 || (ReferenceEquals(_stripItems[0], _viewerItems[start])
                                           && ReferenceEquals(_stripItems[^1], _viewerItems[start + length - 1])
                                           && (StripIndex is < 0 || StripIndex >= length
                                               || ReferenceEquals(_stripItems[_viewerIndex - start], _viewerItems[_viewerIndex]))));
            if (!same)
            {
                _stripSource = _viewerItems;
                _stripStart = start;
                _stripItems = _viewerItems.GetRange(start, length);
                ViewerStrip.ItemsSource = _stripItems;
            }
            ViewerStrip.SelectedIndex = StripIndex;
            UpdateViewerArrows();
            if (_stripCurrent is { } previous && !ReferenceEquals(previous, ViewerItem))
                previous.IsViewerCurrent = false;
            _stripCurrent = ViewerItem;
            if (ViewerItem is { } item)
            {
                item.IsViewerCurrent = true;
                // A tile not built yet (far away) is brought in first; then the strip glides it to the middle. While
                // an arrow key is held it jumps there instead: glides that never finish fell behind the photo (15.6).
                if (ViewerStrip.ContainerFromItem(item) is null)
                    ViewerStrip.ScrollIntoView(item);
                var glide = ViewerPace.StripGlides(_viewerStepRapid, s_animations);
                DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => CenterStripOn(item, glide));
            }
        }
        finally
        {
            _syncingStrip = false;
        }
    }

    private ScrollViewer? _stripScroller;

    // Keeps the photo on show in the middle of the filmstrip, so the photos before and after it are both in view;
    // at the start and end of the folder the strip simply stops (the scroll viewer clamps the offset).
    private void CenterStripOn(PhotoItemViewModel item, bool glide = true)
    {
        if (!ReferenceEquals(ViewerItem, item))
            return;
        if (StripCentreOffset() is { } offset && _stripScroller is { } scroller && Math.Abs(offset - scroller.HorizontalOffset) > 0.5)
            scroller.ChangeView(offset, null, null, disableAnimation: !glide || !s_animations);
    }

    // Where the strip would scroll to have the photo on show in the middle (null: it can't tell yet).
    private double? StripCentreOffset()
    {
        _stripScroller ??= Descendants(ViewerStrip).OfType<ScrollViewer>().FirstOrDefault();
        if (ViewerItem is not { } item || _stripScroller is not { ViewportWidth: > 0 } scroller
            || ViewerStrip.ContainerFromItem(item) is not FrameworkElement { ActualWidth: > 0 } tile)
            return null;
        var left = tile.TransformToVisual(scroller).TransformPoint(new Point(0, 0)).X;
        var offset = scroller.HorizontalOffset + left + tile.ActualWidth / 2 - scroller.ViewportWidth / 2;
        return Math.Clamp(offset, 0, scroller.ScrollableWidth);
    }

    /// <summary>
    /// Puts the photo on show in the middle of the strip straight away, for a pane that slides beside the viewer
    /// (MainWindow.PhotoGlide.cs); returns how far the strip scrolls.
    /// </summary>
    private double CentreStripNow()
    {
        if (StripCentreOffset() is not { } offset || _stripScroller is not { } scroller)
            return 0;
        var shift = offset - scroller.HorizontalOffset;
        if (Math.Abs(shift) <= 0.5)
            return 0;
        scroller.ChangeView(offset, null, null, true);
        return shift;
    }

    // When the viewer opens or the window is resized, the photo on show goes back to the middle.
    private void ViewerStrip_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (ViewerItem is { } item)
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => CenterStripOn(item));
    }

    private void ViewerStrip_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingStrip || ViewerStrip.SelectedIndex < 0 || ViewerStrip.SelectedIndex == StripIndex)
            return;
        _ = GoToViewerPhotoAsync(_stripStart + ViewerStrip.SelectedIndex);
    }

    // ---- Details or map beside the viewer ----

    // The viewer has its own choice, made with the same switch above the pane: details (I), map (M) or folded.
    private SidePane _viewerPane = SidePane.Info;
    private bool _viewerFolded;

    // The whole-library map already fills the Map page, so there the viewer has no map beside it.
    private bool ViewerMapBeside => _viewerPane == SidePane.Map && _workspace != Workspace.Map;

    private void ToggleViewerDetails()
    {
        if (RightSide() == RightPane.Info)
        {
            _viewerFolded = true;
            ApplyChrome();
        }
        else
            _ = SetViewerPaneAsync(SidePane.Info);
    }

    private void ToggleViewerMap()
    {
        if (PaneUsable(SidePane.Map))
            _ = SetViewerPaneAsync(!_viewerFolded && _viewerPane == SidePane.Map ? SidePane.Info : SidePane.Map);
    }

    private async Task SetViewerPaneAsync(SidePane pane)
    {
        _viewerPane = pane;
        _viewerFolded = false;
        ApplyChrome();
        UpdateEditPane();
        await StartViewerMapAsync();
    }

    // The map loads the first time it is shown; then it shows the photo being looked at.
    private async Task StartViewerMapAsync()
    {
        if (!IsViewerOpen || _viewerFolded || !ViewerMapBeside)
            return;
        await MapView.StartAsync();
        RefreshMap(fit: true);
    }

    /// <summary>
    /// With the viewer open the info pane or the map stays at the right, full height, and the viewer takes the rest;
    /// otherwise the viewer covers the whole window.
    /// </summary>
    private void PlaceInfoBesideViewer(bool beside)
    {
        Grid.SetColumnSpan(ViewerLayer, beside ? 3 : 5);
        foreach (var pane in new FrameworkElement[] { InfoSplitter, InfoPane, EditPane, MapSplitter, MapView, SidePaneHeader, SideRail })
        {
            Grid.SetRow(pane, beside ? 1 : 3);
            Grid.SetRowSpan(pane, beside ? 3 : 1);
        }
        // No colour of its own: it shows the window's, like the normal pane. A looked-up brush came out
        // light in dark mode (white text on a light pane). Transparent rather than none, so the mouse wheel
        // still scrolls the Info pane over the gaps between its controls.
        InfoPane.Background = null;
        EditPane.Background = null;
        WheelChain.KeepHitTestable(InfoPane);
    }

    /// <summary>
    /// Nothing in the viewer may draw past its own edges onto the pane beside it: the photo and the strip's tiles glide
    /// on the GPU from where they were before the pane came, so the viewer is cut off at its edges. (The filmstrip over
    /// the Edit pane's Save and Undo, Lasse 2026-12-02/08, was something else: a strip of the whole library, too long
    /// for Windows to clip at all; see Core Filmstrip.)
    /// </summary>
    private void ViewerLayer_SizeChanged(object sender, SizeChangedEventArgs e) => ClipViewerLayer();

    private void ClipViewerLayer()
    {
        // While the photo glides beside a pane that slides in or out it may reach past the viewer's new edge: cut off
        // there it jumped instead of sliding (Lasse 2026-12-11). The pane slides over it; the clip comes back after.
        if (Environment.TickCount64 < _viewerClipHeldUntil)
        {
            ViewerLayer.Clip = null;
            return;
        }
        ViewerLayer.Clip = new RectangleGeometry
        {
            Rect = new Windows.Foundation.Rect(0, 0, Math.Max(0, ViewerLayer.ActualWidth), Math.Max(0, ViewerLayer.ActualHeight)),
        };
    }

    private long _viewerClipHeldUntil;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _viewerClipTimer;

    /// <summary>No clip on the viewer while the photo, bars and filmstrip glide (MorphFollowers); back once they're done.</summary>
    private void HoldViewerClip()
    {
        var ms = MorphMs + 100;
        _viewerClipHeldUntil = Environment.TickCount64 + ms;
        ViewerLayer.Clip = null;
        if (_viewerClipTimer is null)
        {
            _viewerClipTimer = DispatcherQueue.CreateTimer();
            _viewerClipTimer.IsRepeating = false;
            _viewerClipTimer.Tick += (_, _) => ClipViewerLayer();
        }
        _viewerClipTimer.Stop();
        _viewerClipTimer.Interval = TimeSpan.FromMilliseconds(ms + 20);
        _viewerClipTimer.Start();
    }

    // ---- Lights out ----

    private void CycleViewerLights()
    {
        _viewerLights = (_viewerLights + 1) % 3;
        ViewerLayer.Background = _viewerLights switch
        {
            1 => new SolidColorBrush(ColorHelper.FromArgb(255, 0x1A, 0x1A, 0x1A)),
            2 => new SolidColorBrush(Colors.Black),
            _ => ThemeBrush("SolidBackgroundFillColorBaseBrush"),
        };
        // Light text on the dark room, whatever the app's theme.
        ViewerLayer.RequestedTheme = _viewerLights == 0 ? ElementTheme.Default : ElementTheme.Dark;
    }
}
