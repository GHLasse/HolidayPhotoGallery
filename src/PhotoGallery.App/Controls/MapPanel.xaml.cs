using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using PhotoGallery.App.Imaging;
using PhotoGallery.App.ViewModels;
using PhotoGallery.Core.Library;
using PhotoGallery.Core.Metadata;
using static PhotoGallery.Core.Localization.Strings;

namespace PhotoGallery.App.Controls;

/// <summary>
/// An OpenStreetMap map (Leaflet in WebView2, from Assets\map.html) that shows where the photos were
/// taken. Clicking the map or finding a place sets a pin, and nothing is written until the user assigns
/// the pin to the selected photos, as in Geosetter.
/// </summary>
public sealed partial class MapPanel : UserControl
{
    // Served from the app folder under this made-up https address, so OpenStreetMap sees a proper
    // referrer (it refuses map tiles to pages without one).
    private const string HostName = "map.holidayphotogallery.example";

    private readonly List<string> _pending = [];
    private Task? _starting;
    private bool _ready;
    private GeoPosition? _pin;
    private IReadOnlyList<PhotoItemViewModel> _selection = [];

    public MapPanel()
    {
        InitializeComponent();
        EstimateItem.Icon = new PathIcon { Data = AppIcons.Geometry(AppIcons.EstimatePlace) };
        AssignIcon.Data = AppIcons.Geometry(AppIcons.AssignPlace);
        RemoveItem.Icon = new PathIcon { Data = AppIcons.Geometry(AppIcons.RemovePlace) };
        // A new palette or light/dark re-reads the theme brushes; the map's controls follow.
        ActualThemeChanged += (_, _) => SendStyle();
    }

    /// <summary>Gives the map page the app's accent colour for its pin, switch and focused search box.</summary>
    private void SendStyle()
    {
        if (!_ready || AccentProbe.Background is not Microsoft.UI.Xaml.Media.SolidColorBrush accent)
            return;
        static string Hex(Windows.UI.Color c) => $"#{c.R:x2}{c.G:x2}{c.B:x2}";
        var onAccent = (AccentProbe.BorderBrush as Microsoft.UI.Xaml.Media.SolidColorBrush)?.Color ?? Microsoft.UI.Colors.White;
        Web.CoreWebView2.PostWebMessageAsJson(new JsonObject
        {
            ["type"] = "style",
            ["accent"] = Hex(accent.Color),
            ["onAccent"] = Hex(onAccent),
            ["dark"] = ActualTheme == ElementTheme.Dark,
        }.ToJsonString());
    }

    /// <summary>Raised when the user assigns the pin to the selected photos.</summary>
    public event Func<IReadOnlyList<PhotoItemViewModel>, GeoPosition, Task>? AssignRequested;

    /// <summary>Raised when the user assigns the estimated positions, each photo its own (G-3).</summary>
    public event Func<IReadOnlyList<(PhotoItemViewModel Item, GeoPosition Position)>, Task>? AssignEachRequested;

    /// <summary>Estimates where the photos were taken from the geotagged photos before and after them; null: no guess.</summary>
    public Func<IReadOnlyList<PhotoItemViewModel>, Task<IReadOnlyList<(PhotoItemViewModel Item, LocationGuess? Guess)>>>? Estimator { get; set; }

    // The estimate shown for the selection (one or more photos), until the user sets a pin of their own.
    private List<(PhotoItemViewModel Item, GeoPosition Position)>? _estimates;
    private bool _pinIsEstimate;
    private int _estimateRun;

    /// <summary>Raised when the user turns the direction arrow of the one selected photo (G-5): degrees clockwise from north.</summary>
    public event Func<PhotoItemViewModel, double, Task>? DirectionRequested;

    /// <summary>Raised when the user removes the location from the selected photos.</summary>
    public event Func<IReadOnlyList<PhotoItemViewModel>, Task>? RemoveRequested;

    /// <summary>Raised when a photo's marker is clicked; true means Ctrl was held to add it to the selection.</summary>
    public event Action<string, bool>? PhotoClicked;

    /// <summary>Loads the map the first time it is shown; WebView2 is only started when needed.</summary>
    public Task StartAsync() => _starting ??= StartCoreAsync();

    private async Task StartCoreAsync()
    {
        try
        {
            // Keep the browser's data with the app's other data, not next to the .exe, where it would
            // lock the app folder.
            var dataFolder = Path.Combine(LibrarySettings.DefaultDataFolder, "WebView2");
            var environment = await CoreWebView2Environment.CreateWithOptionsAsync(null, dataFolder, new CoreWebView2EnvironmentOptions());
            await Web.EnsureCoreWebView2Async(environment);
            Web.CoreWebView2.SetVirtualHostNameToFolderMapping(
                HostName, Path.Combine(AppContext.BaseDirectory, "Assets"), CoreWebView2HostResourceAccessKind.Allow);
            Web.CoreWebView2.Settings.AreDevToolsEnabled = false;
            Web.CoreWebView2.Settings.IsStatusBarEnabled = false;
            // The browser's own right-click menu ("Save image", "Download image" of a map tile…) only in the search box,
            // for cut, copy and paste; elsewhere the map is the app's (Lasse 2026-11-07).
            Web.CoreWebView2.ContextMenuRequested += (_, e) => e.Handled = !e.ContextMenuTarget.IsEditable;
            Web.WebMessageReceived += Web_WebMessageReceived;
            // The map’s labels follow the app’s language (see map.html). Strings.Language in full: a bare "Language"
            // here is the control’s own XAML language, which is Windows’ language.
            // The satellite view is sharp with the app's Esri key and falls back to Sentinel-2 cloudless without it.
            var esri = MainViewModel.SatelliteKey is { } key ? "&esri=" + Uri.EscapeDataString(key) : "";
            Web.Source = new Uri($"https://{HostName}/map.html?lang={Uri.EscapeDataString(PhotoGallery.Core.Localization.Strings.Language)}{esri}");
        }
        catch (Exception ex)
        {
            PinText.Text = Tr("The map could not start: {0} It needs the Microsoft Edge WebView2 Runtime, which Windows 11 includes.", ex.Message);
        }
    }

    /// <summary>Shows a marker for every photo in the list that has a GPS position.</summary>
    public void ShowPhotos(IEnumerable<PhotoItemViewModel> photos) => ShowPhotos(photos.Select(p => p.Photo), fitAll: false);

    /// <summary>Shows a marker for every photo with a GPS position; <paramref name="fitAll"/> zooms out to show them all.</summary>
    public void ShowPhotos(IEnumerable<IndexedPhoto> photos, bool fitAll)
    {
        var list = new JsonArray();
        foreach (var photo in photos)
        {
            if (photo.Location is { } at)
                list.Add(new JsonObject { ["path"] = photo.Path, ["name"] = Path.GetFileName(photo.Path), ["lat"] = at.Latitude, ["lon"] = at.Longitude });
        }
        // The same markers again (a filter that changed nothing on the map) aren't redrawn: with tens of
        // thousands of photos that takes the map a moment.
        var markers = list.ToJsonString();
        if (markers == _shownMarkers && !fitAll)
            return;
        _shownMarkers = markers;
        Post(new JsonObject { ["type"] = "photos", ["photos"] = list, ["fitAll"] = fitAll });
    }

    private string? _shownMarkers;

    /// <summary>Highlights the selected photos, and with <paramref name="fit"/> moves the map to them.</summary>
    public void ShowSelection(IReadOnlyList<PhotoItemViewModel> selection, bool fit)
    {
        _selection = selection;
        var paths = new JsonArray();
        foreach (var photo in selection)
            paths.Add(photo.Path);
        Post(new JsonObject { ["type"] = "selection", ["paths"] = paths, ["fit"] = fit });

        // With one photo selected, its own position becomes the pin, ready to be dragged.
        if (selection is [{ Photo.Location: { } own }])
        {
            SetPin(own, tellMap: true);
            _pinIsEstimate = false;
        }
        ShowDirection();
        // Photos without GPS and no pin of the user's: suggest where they were (G-3).
        if (CanPlacePhotos && selection.Count > 0 && selection.All(p => p.Photo.Location is null) && (_pin is null || _pinIsEstimate))
            _ = EstimateAsync(auto: true);
        else
            ClearEstimates();
        UpdateButtons();
    }

    // The direction arrow (G-5) of the one selected photo with a position; none for several photos or a video.
    private void ShowDirection()
    {
        if (_selection is [{ Photo.Location: { } at, IsVideo: false } one])
            Post(new JsonObject { ["type"] = "direction", ["lat"] = at.Latitude, ["lon"] = at.Longitude, ["deg"] = one.Photo.Direction });
        else
            Post(new JsonObject { ["type"] = "direction", ["lat"] = null });
    }

    /// <summary>
    /// Draws thin lines under the photo dots (G-4): recorded GPS tracks, one line each, or with <paramref name="isRoute"/>
    /// the geotagged photos joined in time order. No lines take them away; <paramref name="fit"/> zooms to them.
    /// A <paramref name="label"/> marks the line as the leg an estimate lies on: drawn stronger, with that legend.
    /// </summary>
    public void ShowTrack(IReadOnlyList<IReadOnlyList<GeoPosition>> lines, bool isRoute, bool fit = false, string? label = null)
    {
        var all = new JsonArray();
        // A long Timeline export can have tens of thousands of points in a day; every few is plenty for a line.
        var step = Math.Max(1, lines.Sum(l => l.Count) / 5000);
        foreach (var line in lines)
        {
            var points = new JsonArray();
            for (var i = 0; i < line.Count; i += step)
                points.Add(new JsonArray(Math.Round(line[i].Latitude, 6), Math.Round(line[i].Longitude, 6)));
            if (line.Count > 0 && (line.Count - 1) % step != 0)
                points.Add(new JsonArray(Math.Round(line[^1].Latitude, 6), Math.Round(line[^1].Longitude, 6)));
            if (points.Count >= 2)
                all.Add(points);
        }
        Post(new JsonObject { ["type"] = "track", ["lines"] = all, ["route"] = isRoute, ["fit"] = fit, ["label"] = label });
    }

    /// <summary>Tracks in the Map options menu below the map: whether tracks are drawn.</summary>
    public bool TracksOn { get; private set; } = true;

    /// <summary>Raised when Tracks in the Map options menu is turned on or off.</summary>
    public event Action? TracksToggled;

    // The Map options menu: the page keeps the choices (and remembers them) and tells back what it shows.
    private void MapMode_Click(object sender, RoutedEventArgs e)
    {
        _satellite = ReferenceEquals(sender, SatelliteButton);
        ShowMode();
        Post(new JsonObject { ["type"] = "layers", ["mode"] = _satellite ? "satellite" : "map" });
    }

    private bool _satellite;

    private void ModeButton_SizeChanged(object sender, SizeChangedEventArgs e) => ShowMode();

    /// <summary>Slides the pill's thumb under Map or Satellite, as the Details | Map | Edit switch does.</summary>
    private void ShowMode()
    {
        var on = _satellite ? SatelliteButton : StreetMapButton;
        ModeThumb.Width = on.ActualWidth;
        ModeThumb.Translation = new System.Numerics.Vector3(_satellite ? (float)StreetMapButton.ActualWidth : 0, 0, 0);
        // Two texts each, faded: the one on the accent thumb and the plain one keep their theme colours.
        StreetMapTextOn.Opacity = SatelliteTextOff.Opacity = _satellite ? 0 : 1;
        StreetMapTextOff.Opacity = SatelliteTextOn.Opacity = _satellite ? 1 : 0;
    }

    private void MapLayer_Click(object sender, RoutedEventArgs e) =>
        Post(new JsonObject { ["type"] = "layers", ["labels"] = LabelsItem.IsChecked, ["tracks"] = TracksItem.IsChecked });

    private void ShowLayers(JsonNode message)
    {
        _satellite = message["mode"]?.GetValue<string>() == "satellite";
        ShowMode();
        LabelsItem.IsChecked = message["labels"]?.GetValue<bool>() != false;
        // Without the vector map (no WebGL, or offline) the plain map has its names baked in.
        LabelsItem.IsEnabled = message["canLabel"]?.GetValue<bool>() == true;
        var on = message["tracks"]?.GetValue<bool>() != false;
        TracksItem.IsChecked = on;
        if (on != TracksOn)
        {
            TracksOn = on;
            TracksToggled?.Invoke();
        }
    }

    /// <summary>Raised when the picture or Open in a photo's bubble on the whole-library map is clicked.</summary>
    public event Action<string>? PhotoOpened;

    /// <summary>Raised by "Show in library" in a photo's bubble.</summary>
    public event Action<string>? PhotoShown;

    // The picture shown above a clicked dot: Windows' thumbnail, sent to the map as a small JPEG.
    private async Task SendPreviewAsync(string path)
    {
        try
        {
            var jpeg = await ImageLoader.LoadShellThumbnailJpegAsync(path, 256);
            if (jpeg is not null)
                Post(new JsonObject { ["type"] = "preview", ["path"] = path, ["src"] = "data:image/jpeg;base64," + Convert.ToBase64String(jpeg) });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Runtime.InteropServices.COMException)
        {
            // Without a picture the bubble keeps the name.
        }
    }

    /// <summary>The places found for a search (<see cref="FindPlace"/>), best first; the map went to the first.</summary>
    public event Action<string, IReadOnlyList<string>>? PlacesFound;

    /// <summary>Looks the place up on OpenStreetMap and goes there; <see cref="PlacesFound"/> tells what was found.</summary>
    public void FindPlace(string query) => Post(new JsonObject { ["type"] = "find", ["q"] = query });

    /// <summary>Goes to another of the places the last search found.</summary>
    public void GoToPlace(int index) => Post(new JsonObject { ["type"] = "goto", ["index"] = index });

    private void SetPin(GeoPosition? position, bool tellMap)
    {
        _pin = position;
        if (tellMap)
        {
            Post(position is { } p
                ? new JsonObject { ["type"] = "pin", ["lat"] = p.Latitude, ["lon"] = p.Longitude }
                : new JsonObject { ["type"] = "pin", ["lat"] = null, ["lon"] = null });
        }
        PinText.Text = position is { } at
            ? Tr("Pin: {0:0.00000}, {1:0.00000}", at.Latitude, at.Longitude)
            : Tr("Click the map or search for a place to set a pin.");
        UpdateButtons();
    }

    /// <summary>Whether the pin and the Assign and Remove buttons are offered; not while browsing the whole map.</summary>
    public bool CanPlacePhotos
    {
        get => AssignRow.Visibility == Visibility.Visible;
        set
        {
            AssignRow.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            PlaceTopControls();
            SendInsets(animate: IsLoaded);
            Post(new JsonObject { ["type"] = "placing", ["on"] = value });
            if (!value)
                SetPin(null, tellMap: false);
        }
    }

    private static readonly bool s_animations = new Windows.UI.ViewManagement.UISettings().AnimationsEnabled;
    // One length and one curve for every part of a move (the map's edge, the app's controls, the page's controls), easing in
    // and out, so nothing races ahead or lands with a jolt (Lasse 2026-11-07: "smooth all the way").
    public const int MorphMs = 300;

    // The clip lives on the inner grid's visual: taking the control's own visual would stop the window sliding it
    // with Translation (WinUI forbids TranslationTransition on an element whose visual is in use).
    private Microsoft.UI.Composition.InsetClip? _clip;
    private double _leftInset, _clipTop;

    /// <summary>
    /// Hides the map's left and top edges from (<paramref name="fromLeft"/>, <paramref name="fromTop"/>) pixels and slides
    /// them to (<paramref name="toLeft"/>, <paramref name="toTop"/>), then calls <paramref name="done"/>. The page's own
    /// controls (zoom, search, legend) ride along with the edges; the app's controls are placed for the end.
    /// </summary>
    public void ClipInsets(float fromLeft, float fromTop, float toLeft, float toTop, Action done)
    {
        var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(Surface);
        var compositor = visual.Compositor;
        _clip = compositor.CreateInsetClip(fromLeft, fromTop, 0, 0);
        visual.Clip = _clip;
        if (fromLeft > 0 || fromTop > 0)
        {
            _leftInset = fromLeft;
            _clipTop = fromTop;
            SendInsets();
        }
        _leftInset = toLeft;
        _clipTop = toTop;
        PlaceTopControls();
        SendInsets(animate: true);
        var easing = compositor.CreateCubicBezierEasingFunction(new(0.4f, 0f), new(0.2f, 1f));
        Microsoft.UI.Composition.ScalarKeyFrameAnimation Slide(float from, float to)
        {
            var slide = compositor.CreateScalarKeyFrameAnimation();
            slide.InsertKeyFrame(0f, from);
            slide.InsertKeyFrame(1f, to, easing);
            slide.Duration = TimeSpan.FromMilliseconds(MorphMs);
            return slide;
        }
        var batch = compositor.CreateScopedBatch(Microsoft.UI.Composition.CompositionBatchTypes.Animation);
        _clip.StartAnimation(nameof(_clip.LeftInset), Slide(fromLeft, toLeft));
        _clip.StartAnimation(nameof(_clip.TopInset), Slide(fromTop, toTop));
        batch.End();
        var mine = _clip;
        batch.Completed += (_, _) =>
        {
            if (_clip == mine) // not replaced or cleared by a newer move
                done();
        };
    }

    /// <summary>Shows the whole map again after <see cref="ClipInsets"/>.</summary>
    public void ClearClip()
    {
        if (_clip is null)
            return;
        _clip = null;
        Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(Surface).Clip = null;
        _leftInset = 0;
        _clipTop = 0;
        PlaceTopControls();
        SendInsets();
    }

    /// <summary>The next time the map changes size, the page keeps what is in its bottom right corner where it is.</summary>
    public void AnchorNextResize() => Post(new JsonObject { ["type"] = "anchor" });

    /// <summary>
    /// A move between the side pane and the Map page has ended: if it left a selected photo out of sight, the map
    /// brings the selection back into view (Lasse 2026-11-08); otherwise it stays where it is.
    /// </summary>
    public void Settle() => Post(new JsonObject { ["type"] = "settle" });

    /// <summary>Where the app's floating controls are on screen now (null: hidden), for <see cref="MorphControlsFrom"/>.</summary>
    public (Windows.Foundation.Point? Top, Windows.Foundation.Point? Assign) CaptureControls()
    {
        static Windows.Foundation.Point? At(FrameworkElement e) =>
            e.Visibility == Visibility.Visible && e.ActualWidth > 0 ? e.TransformToVisual(null).TransformPoint(default) : null;
        return (At(TopControls), At(AssignRow));
    }

    /// <summary>
    /// Like PowerPoint's Morph (Lasse 2026-11-07): the controls glide from where they were (laid out anew by the caller)
    /// to where they are now; the Assign bar, if it just appeared, rises from the map's bottom edge.
    /// </summary>
    public void MorphControlsFrom((Windows.Foundation.Point? Top, Windows.Foundation.Point? Assign) was)
    {
        var now = CaptureControls();
        if (was.Top is { } t0 && now.Top is { } t1)
            Morph(TopControls, (float)(t0.X - t1.X), (float)(t0.Y - t1.Y));
        if (was.Assign is { } a0 && now.Assign is { } a1)
            Morph(AssignRow, (float)(a0.X - a1.X), (float)(a0.Y - a1.Y));
        else if (was.Assign is null && now.Assign is not null)
            Morph(AssignRow, 0, (float)AssignRow.ActualHeight + 20);
    }

    private static void Morph(UIElement element, float dx, float dy)
    {
        if (!s_animations || (Math.Abs(dx) < 1 && Math.Abs(dy) < 1))
            return;
        element.TranslationTransition = null;
        element.Translation = new System.Numerics.Vector3(dx, dy, 0);
        element.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            element.TranslationTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(MorphMs) };
            element.Translation = System.Numerics.Vector3.Zero;
        });
    }

    private double _topInset;

    /// <summary>How much of the map's top the side pane's switch covers: the map's own controls start below it (and glide there).</summary>
    public double TopInset
    {
        get => _topInset;
        set
        {
            if (_topInset == value)
                return;
            _topInset = value;
            PlaceTopControls();
            SendInsets(animate: IsLoaded);
        }
    }

    // Over the whole library the page has no search box of its own (the app's is used), so the pill moves up.
    // While the map's top edge is clipped away (growing or shrinking) the controls sit below where that edge ends up.
    private void PlaceTopControls() =>
        TopControls.Margin = new Thickness(0, _topInset + _clipTop + (CanPlacePhotos ? 56 : 10), 10, 0);

    private void AssignRow_SizeChanged(object sender, SizeChangedEventArgs e) => SendInsets();

    /// <summary>Tells the page how much of the map's top and bottom the floating controls cover, to keep its own clear of them.</summary>
    private void SendInsets(bool animate = false) =>
        Post(new JsonObject
        {
            ["type"] = "insets",
            ["top"] = Math.Round(_topInset + _clipTop),
            ["left"] = Math.Round(_leftInset),
            ["bottom"] = AssignRow.Visibility == Visibility.Visible ? Math.Round(AssignRow.ActualHeight + 10) : 0,
            ["animate"] = animate && s_animations,
        });

    /// <summary>
    /// Right-click on the pin: the same actions as the bar below, in the app's own menu at the pointer.
    /// </summary>
    private void ShowPinMenu(double x, double y)
    {
        if (!CanPlacePhotos)
            return;
        var menu = new MenuFlyout();
        var assign = new MenuFlyoutItem
        {
            Text = AssignText.Text,
            Icon = new PathIcon { Data = AppIcons.Geometry(AppIcons.AssignPlace) },
            IsEnabled = AssignButton.IsEnabled,
        };
        assign.Click += Assign_Click;
        var estimate = new MenuFlyoutItem
        {
            Text = Tr("Estimate from photos before and after"),
            Icon = new PathIcon { Data = AppIcons.Geometry(AppIcons.EstimatePlace) },
            IsEnabled = EstimateItem.IsEnabled,
        };
        estimate.Click += Estimate_Click;
        var remove = new MenuFlyoutItem
        {
            Text = Tr("Remove location"),
            Icon = new PathIcon { Data = AppIcons.Geometry(AppIcons.RemovePlace) },
            IsEnabled = RemoveItem.IsEnabled,
        };
        remove.Click += Remove_Click;
        menu.Items.Add(assign);
        menu.Items.Add(estimate);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(remove);
        menu.ShowAt(Web, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = new Windows.Foundation.Point(x, y) });
    }

    private void UpdateButtons()
    {
        var count = _selection.Count;
        AssignButton.IsEnabled = _pin is not null && count > 0;
        AssignText.Text = count switch
        {
            0 => Tr("Assign to selected"),
            1 => Tr("Assign to 1 photo"),
            _ => Tr("Assign to {0:N0} photos", count),
        };
        if (_estimates is { Count: > 0 } each && _pin is null)
        {
            AssignButton.IsEnabled = true;
            AssignText.Text = Tr("Assign estimates to {0:N0} photos", each.Count);
        }
        EstimateItem.IsEnabled = _selection.Any(p => p.Photo.Location is null && p.Photo.DateTaken is not null) && Estimator is not null;
        RemoveItem.IsEnabled = _selection.Any(p => p.Photo.Location is not null);
    }

    private void Post(JsonObject message)
    {
        var json = message.ToJsonString();
        if (_ready)
            Web.CoreWebView2.PostWebMessageAsJson(json);
        else
        {
            // Only the latest message of each kind matters until the page is ready.
            var type = message["type"]!.GetValue<string>();
            _pending.RemoveAll(m => JsonNode.Parse(m)!["type"]!.GetValue<string>() == type);
            _pending.Add(json);
        }
    }

    private void Web_WebMessageReceived(WebView2 sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        JsonNode? message;
        try
        {
            message = JsonNode.Parse(args.WebMessageAsJson);
        }
        catch (JsonException)
        {
            return;
        }

        switch (message?["type"]?.GetValue<string>())
        {
            case "ready":
                _ready = true;
                Web.CoreWebView2.PostWebMessageAsJson(new JsonObject
                {
                    ["type"] = "texts",
                    ["open"] = Tr("Open"),
                    ["show"] = Tr("Show in library"),
                    ["of"] = Tr("{0} of {1}"),
                    ["find"] = Tr("Find"),
                    ["placeholder"] = Tr("Find a place, e.g. Tortuguero"),
                    ["searching"] = Tr("Searching…"),
                    ["notFound"] = Tr("No place found for “{0}”."),
                    ["searchFailed"] = Tr("The place search did not work. Check the internet connection."),
                    ["offline"] = Tr("The map needs an internet connection."),
                    ["drag"] = Tr("Drag to move. Assign it to the selected photos with the button below the map."),
                    ["trackLine"] = Tr("GPS track"),
                    ["routeLine"] = Tr("Your geotagged photos in the order taken"),
                    ["zoomIn"] = Tr("Zoom in"),
                    ["zoomOut"] = Tr("Zoom out"),
                    ["showSelected"] = Tr("Show the selected photos"),
                    ["showAll"] = Tr("Show all photos"),
                    ["direction"] = Tr("Which way the camera looked. Drag to turn it."),
                    ["setDirection"] = Tr("Drag to set which way the camera looked."),
                }.ToJsonString());
                SendStyle();
                foreach (var json in _pending)
                    Web.CoreWebView2.PostWebMessageAsJson(json);
                _pending.Clear();
                break;
            case "pin":
                var position = new GeoPosition(message["lat"]!.GetValue<double>(), message["lon"]!.GetValue<double>());
                // A pin of the user's own replaces the estimate.
                ClearEstimates();
                SetPin(position.IsValid ? position : Wrapped(position), tellMap: false);
                break;
            case "layers":
                ShowLayers(message);
                break;
            case "pinmenu":
                ShowPinMenu(message["x"]?.GetValue<double>() ?? 0, message["y"]?.GetValue<double>() ?? 0);
                break;
            case "select":
                var path = message["path"]!.GetValue<string>();
                PhotoClicked?.Invoke(path, message["add"]?.GetValue<bool>() == true);
                if (!CanPlacePhotos)
                    _ = SendPreviewAsync(path);
                break;
            case "open":
                if (message["path"]?.GetValue<string>() is { } open)
                    PhotoOpened?.Invoke(open);
                break;
            case "show":
                if (message["path"]?.GetValue<string>() is { } shown)
                    PhotoShown?.Invoke(shown);
                break;
            case "direction":
                if (_selection is [var turned] && message["deg"]?.GetValue<double>() is { } degrees && DirectionRequested is { } turn)
                    _ = turn(turned, degrees);
                break;
            case "places":
                PlacesFound?.Invoke(message["q"]?.GetValue<string>() ?? "",
                    message["names"]?.AsArray().Select(n => n?.GetValue<string>() ?? "").ToList() ?? []);
                break;
        }
    }

    // Leaflet lets the world repeat sideways, so a click can be at e.g. longitude 200; bring it back into range.
    private static GeoPosition Wrapped(GeoPosition p) =>
        new(Math.Clamp(p.Latitude, -90, 90), ((p.Longitude + 180) % 360 + 360) % 360 - 180);

    private async void Assign_Click(object sender, RoutedEventArgs e)
    {
        if (_estimates is { Count: > 0 } each && _pin is null && AssignEachRequested is { } assignEach)
        {
            ClearEstimates();
            await assignEach(each);
            return;
        }
        ClearEstimates();
        if (_pin is { } pin && _selection.Count > 0 && AssignRequested is { } handler)
            await handler(_selection, pin);
    }

    private void Estimate_Click(object sender, RoutedEventArgs e) => _ = EstimateAsync(auto: false);

    /// <summary>
    /// Suggests where the selected photos without GPS were taken: one photo gets the pin there, ready to drag and
    /// assign; several get a red dot each, assigned together, each to its own position.
    /// </summary>
    private async Task EstimateAsync(bool auto)
    {
        var run = ++_estimateRun;
        var photos = _selection.Where(p => p.Photo.Location is null).ToList();
        if (Estimator is null || photos.Count == 0)
            return;
        IReadOnlyList<(PhotoItemViewModel Item, LocationGuess? Guess)> guesses;
        try
        {
            guesses = await Estimator(photos);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            return;
        }
        if (run != _estimateRun)
            return; // the selection changed meanwhile
        var found = guesses.Where(g => g.Guess is not null).Select(g => (g.Item, g.Guess!)).ToList();
        if (found.Count == 0)
        {
            ClearEstimates();
            if (_pinIsEstimate)
                SetPin(null, tellMap: true);
            _pinIsEstimate = false;
            if (!auto || _pin is null)
                PinText.Text = photos.All(p => p.Photo.DateTaken is null)
                    ? Tr("No estimate: the photos have no date taken.")
                    : Tr("No estimate: there is no geotagged photo taken before and after. Click the map to set a pin.");
            return;
        }

        _estimates = found.Select(f => (f.Item, f.Item2.Position)).ToList();
        PostEstimates();
        if (found.Count == 1 && _selection.Count == 1)
        {
            SetPin(found[0].Item2.Position, tellMap: true);
            _pinIsEstimate = true;
        }
        else if (_pinIsEstimate || !auto)
        {
            SetPin(null, tellMap: true);
            _pinIsEstimate = true;
        }
        var rough = found.Where(f => f.Item2.Track is null).Select(f => f.Item2.Gap).DefaultIfEmpty().Max();
        var fromTrack = found.Count(f => f.Item2.Track is not null);
        var text = found.Count == 1 && _selection.Count == 1
            ? fromTrack == 1
                ? Tr("Placed from the GPS track {0}. Drag the pin to correct it, then assign it.", found[0].Item2.Track)
                : Tr("Estimated from the photos before and after. Drag the pin to correct it, then assign it.")
            : fromTrack == found.Count
                ? Tr("Placed {0} of {1} photos from the GPS tracks (red dots).", found.Count, _selection.Count)
                : fromTrack > 0
                    ? Tr("Placed {0} of {1} photos (red dots): {2} from the GPS tracks, the others from the photos before and after.", found.Count, _selection.Count, fromTrack)
                    : Tr("Estimated {0} of {1} photos from the photos before and after (red dots).", found.Count, _selection.Count);
        if (rough > LocationEstimate.RoughAfter)
            text += " " + Tr("The photos around them are {0:N0} hours apart, so it may be rough.", rough.TotalHours);
        PinText.Text = text;
        UpdateButtons();
    }

    private void PostEstimates()
    {
        var points = new JsonArray();
        foreach (var (item, at) in _estimates ?? [])
            points.Add(new JsonObject { ["lat"] = at.Latitude, ["lon"] = at.Longitude, ["name"] = item.FileName });
        Post(new JsonObject { ["type"] = "estimates", ["points"] = points });
    }

    private void ClearEstimates()
    {
        _estimateRun++;
        if (_estimates is null)
            return;
        _estimates = null;
        _pinIsEstimate = false;
        PostEstimates();
        UpdateButtons();
    }

    private async void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (_selection.Count > 0 && RemoveRequested is { } handler)
            await handler(_selection);
    }
}
