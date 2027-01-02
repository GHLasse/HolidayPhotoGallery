using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Path = Microsoft.UI.Xaml.Shapes.Path;
using PhotoGallery.Core.Appearance;
using PhotoGallery.Core.Discover;
using Windows.Foundation;
using static PhotoGallery.Core.Localization.Strings;

namespace PhotoGallery.App.Controls;

/// <summary>
/// The people graph (DS-3), drawn natively: one round face per person, a line between people who appear together,
/// thicker for a stronger tie, laid out by Core's <see cref="ForceLayout"/> (a gravity network like Obsidian's or
/// vis.js). The layout is worked out off the UI thread before it is shown; here it only runs while a face is dragged
/// and its neighbours follow, then settles and stands still.
/// <para>
/// Drag the background to pan, the wheel zooms around the pointer (with <see cref="WheelZooms"/> off, only with
/// Ctrl, so a page around it still scrolls), drag a face to move it, point at a face to see the name and their
/// circle, click a face or a line for <see cref="PersonClicked"/> or <see cref="TieClicked"/>.
/// </para>
/// </summary>
public sealed class PeopleGraphView : Grid
{
    private const double MinZoom = 0.1, MaxZoom = 4, ClickSlop = 4, LineReach = 6, LabelWidth = 180;

    /// <summary>A face is never drawn smaller than this on screen (a smaller one is no longer a face).</summary>
    public const double MinFaceSize = 20;

    /// <summary>From this face size on screen, a person's name is written under the face.</summary>
    public const double NameFaceSize = 36;

    private const int LineSteps = 4; // links are drawn in this many strength steps, one path per step

    private readonly Canvas _world = new() { IsHitTestVisible = false };
    private readonly Canvas _areas = new() { IsHitTestVisible = false };
    private readonly Canvas _lines = new();
    private readonly Canvas _faces = new();
    private readonly Path _focus = new() { IsHitTestVisible = false, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
    private readonly Canvas _labels = new() { IsHitTestVisible = false };
    private readonly Border _tieTip;
    private readonly TextBlock _tieTipText = new() { TextWrapping = TextWrapping.NoWrap };
    private readonly CompositeTransform _transform = new();

    private PeopleGraphData _graph = PeopleGraphData.Empty;
    private ForceLayout? _layout;
    private Grid[] _nodes = [];
    private Ellipse[] _rings = [];
    private TextBlock[] _names = [];
    private PathFigure[] _figures = [];
    private QuadraticBezierSegment[] _segments = [];
    private double[] _share = [];
    private (int A, int B)[] _ends = [];
    private ScaleTransform[] _faceScale = [];
    private int[] _hubPeople = [];

    // Friend groups (the Constellation look): halos on a dark window, flat tinted areas ("islands") on a light one.
    private int[] _colourOf = [];
    private int[] _edgeColour = [];
    private readonly Dictionary<int, List<int>> _members = [];
    private readonly Dictionary<int, Ellipse[]> _glows = [];
    private readonly Dictionary<int, TextBlock> _groupNames = [];
    private readonly Dictionary<int, (double X, double Y, double R)> _groupAt = [];
    private readonly Dictionary<int, Path> _bucketPaths = [];
    private SolidColorBrush[] _ringBrushes = [];
    private double _curve, _typicalFace = 40;
    private const double GroupLabelWidth = 260;
    private const int LooseGroup = -2; // the block of people who are in no photo with anyone else
    private readonly List<int> _loose = [];
    private List<int>[] _neighbours = [];
    private Dictionary<string, int> _index = new(StringComparer.CurrentCultureIgnoreCase);

    private double _scale = 1;
    private bool _fitPending, _running, _userMoved;
    private int _hoverNode = -1, _hoverTie = -1, _pressedNode = -1;
    private HashSet<int>? _matches;
    private Point _pressedAt, _lastAt;
    private bool _pressed, _moved;
    private Pointer? _pointer;

    public PeopleGraphView()
    {
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent); // hit-tested everywhere
        _world.RenderTransform = _transform;
        _world.Children.Add(_areas);
        _world.Children.Add(_lines);
        _world.Children.Add(_focus);
        _world.Children.Add(_faces);
        _tieTip = new Border
        {
            Child = _tieTipText,
            Padding = new Thickness(8, 4, 8, 4),
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
        };
        Children.Add(_world);
        Children.Add(_labels);
        Children.Add(_tieTip);

        SizeChanged += (_, _) =>
        {
            Clip = new RectangleGeometry { Rect = new Rect(0, 0, ActualWidth, ActualHeight) };
            if ((_fitPending || !_userMoved) && ActualWidth > 0 && ActualHeight > 0)
                Fit(); // stays in step with the window until the person zooms or pans
        };
        Unloaded += (_, _) => StopLoop();
        ActualThemeChanged += (_, _) => Recolour();
        PointerPressed += OnPointerPressed;
        PointerMoved += OnPointerMoved;
        PointerReleased += OnPointerReleased;
        PointerCanceled += (_, _) => EndPress();
        PointerCaptureLost += (_, _) => EndPress();
        PointerExited += (_, _) =>
        {
            if (!_pressed)
                SetHover(-1, -1);
        };
        PointerWheelChanged += OnPointerWheelChanged;
        RightTapped += OnRightTapped;
        AutomationProperties.SetName(this, Tr("Who appears together"));
    }

    /// <summary>Whether the plain wheel zooms; off inside a scrolling page, where Ctrl + wheel zooms.</summary>
    public bool WheelZooms { get; set; } = true;

    /// <summary>Fills a face circle with the person's face.</summary>
    public Func<Ellipse, string, Task>? FillFace { get; set; }

    /// <summary>The menu for a person, on right-click.</summary>
    public Func<string, MenuFlyout?>? PersonMenu { get; set; }

    public event Action<string>? PersonClicked;

    /// <summary>A line was clicked: the tie and where, in this control's coordinates.</summary>
    public event Action<PeopleTie, Point>? TieClicked;

    /// <summary>The layout settled again after a face was dragged.</summary>
    public event Action? LayoutMoved;

    public PeopleGraphData Graph => _graph;

    /// <summary>Shows a graph laid out by <paramref name="layout"/> (one dot per person, in the graph's order).</summary>
    public void Show(PeopleGraphData graph, ForceLayout layout)
    {
        StopLoop();
        _graph = graph;
        _layout = layout;
        _faces.Children.Clear();
        _lines.Children.Clear();
        _areas.Children.Clear();
        _labels.Children.Clear();
        _glows.Clear();
        _groupNames.Clear();
        _groupAt.Clear();
        _members.Clear();
        _loose.Clear();
        _hoverNode = _hoverTie = _pressedNode = -1;
        _tieTip.Visibility = Visibility.Collapsed;

        var count = graph.People.Count;
        _index = new Dictionary<string, int>(StringComparer.CurrentCultureIgnoreCase);
        for (var i = 0; i < count; i++)
            _index[graph.People[i].Name] = i;

        // Links of a hub (someone in photos with nearly everyone) are not drawn: they would only make a starburst.
        // They still tell how many people the hub is in photos with.
        _neighbours = Enumerable.Range(0, count).Select(_ => new List<int>()).ToArray();
        _hubPeople = new int[count];
        var drawn = new List<(PeopleTie Tie, int A, int B)>();
        foreach (var tie in graph.Ties)
        {
            if (!_index.TryGetValue(tie.A, out var a) || !_index.TryGetValue(tie.B, out var b) || a >= layout.Count || b >= layout.Count)
                continue;
            if (layout.Excluded[a] || layout.Excluded[b])
            {
                _hubPeople[layout.Excluded[a] ? a : b]++;
                continue;
            }
            _neighbours[a].Add(b);
            _neighbours[b].Add(a);
            drawn.Add((tie, a, b));
        }
        _colourOf = GraphColours.ColourOf(layout.Groups);
        var strongest = drawn.Count == 0 ? 1 : drawn.Max(t => t.Tie.Strength);
        _edgeColour = drawn.Select(t => _colourOf[t.A] >= 0 && layout.Groups[t.A] == layout.Groups[t.B] ? _colourOf[t.A] : -1).ToArray();
        DrawnLinks = drawn.Count;
        _ends = drawn.Select(t => (t.A, t.B)).ToArray();
        _share = drawn.Select(t => Math.Sqrt(t.Tie.Strength / strongest)).ToArray();
        BuildLinks(drawn.Count);

        _nodes = new Grid[count];
        _faceScale = new ScaleTransform[count];
        _rings = new Ellipse[count];
        _names = new TextBlock[count];
        var ring = MainWindow.ThemeBrush("CardStrokeColorDefaultBrush");
        var placeholder = MainWindow.ThemeBrush("CardBackgroundFillColorSecondaryBrush");
        for (var i = 0; i < count; i++)
        {
            var person = graph.People[i];
            var size = layout.Radius[i] * 2;
            var face = new Ellipse { Width = size, Height = size, Fill = placeholder };
            _rings[i] = new Ellipse { Width = size, Height = size, Stroke = ring, StrokeThickness = 2 };
            _faceScale[i] = new ScaleTransform { CenterX = size / 2, CenterY = size / 2 };
            _nodes[i] = new Grid { Width = size, Height = size, Children = { face, _rings[i] }, RenderTransform = _faceScale[i] };
            AutomationProperties.SetName(_nodes[i], Tr("{0}, {1} photos", person.Name, person.Photos.ToString("N0")));
            _faces.Children.Add(_nodes[i]);
            _names[i] = new TextBlock
            {
                Text = layout.Excluded[i] ? Tr("{0}, with {1} people", person.Name, _hubPeople[i].ToString("N0")) : person.Name,
                Width = LabelWidth,
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                FontSize = 12,
                Visibility = Visibility.Collapsed,
            };
            _labels.Children.Add(_names[i]);
            if (FillFace is { } fill)
                _ = fill(face, person.Name);
        }

        _tieTip.Background = MainWindow.ThemeBrush("AcrylicInAppFillColorDefaultBrush") ?? MainWindow.ThemeBrush("SolidBackgroundFillColorBaseBrush");
        _tieTip.BorderBrush = MainWindow.ThemeBrush("SurfaceStrokeColorFlyoutBrush") ?? ring;
        BuildGroups(graph, layout);
        _userMoved = false;
        ApplyStyle();
        UpdatePositions();
        ApplyLook();
        Fit();
    }

    /// <summary>Takes the colours again, after the theme or palette changed; the layout stays.</summary>
    public void Recolour()
    {
        if (_layout is null)
            return;
        ApplyStyle();
        UpdatePositions();
        ApplyLook();
    }

    /// <summary>How many links are drawn (a hub's are not).</summary>
    public int DrawnLinks { get; private set; }

    // One path per colour and strength step holds all the links of that kind: about fifty elements for thousands of
    // links. Their look (colour, width, opacity) is set in ApplyStyle.
    private void BuildLinks(int count)
    {
        _bucketPaths.Clear();
        var geometries = new Dictionary<int, PathGeometry>();
        _figures = new PathFigure[count];
        _segments = new QuadraticBezierSegment[count];
        for (var k = 0; k < count; k++)
        {
            _segments[k] = new QuadraticBezierSegment();
            _figures[k] = new PathFigure { Segments = { _segments[k] }, IsClosed = false, IsFilled = false };
            var key = (_edgeColour[k] + 1) * LineSteps + LineStep(k);
            if (!geometries.TryGetValue(key, out var geometry))
            {
                geometry = new PathGeometry();
                geometries[key] = geometry;
                var path = new Path
                {
                    Data = geometry,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    IsHitTestVisible = false,
                };
                _bucketPaths[key] = path;
                _lines.Children.Add(path);
            }
            geometry.Figures.Add(_figures[k]);
        }
    }

    // The groups of two or more people: who is in them, a halo or area for each, and a label named after the two
    // people on the most photos.
    private void BuildGroups(PeopleGraphData graph, ForceLayout layout)
    {
        for (var i = 0; i < layout.Count; i++)
        {
            if (_colourOf[i] >= 0)
            {
                if (!_members.TryGetValue(layout.Groups[i], out var list))
                    _members[layout.Groups[i]] = list = [];
                list.Add(i);
            }
        }
        foreach (var (group, list) in _members.OrderBy(m => m.Key))
        {
            var rings = new Ellipse[5];
            for (var r = 0; r < rings.Length; r++)
            {
                rings[r] = new Ellipse { IsHitTestVisible = false };
                _areas.Children.Add(rings[r]);
            }
            _glows[group] = rings;
            if (list.Count < 3)
                continue;
            var byPhotos = list.OrderByDescending(i => graph.People[i].Photos).ThenBy(i => graph.People[i].Name, StringComparer.CurrentCultureIgnoreCase)
                               .Select(i => graph.People[i].Name).ToList();
            var label = new TextBlock
            {
                Text = Tr("{0}, {1} and {2} more", byPhotos[0], byPhotos[1], list.Count - 2),
                Width = GroupLabelWidth,
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                FontSize = 14,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            };
            _groupNames[group] = label;
            _labels.Children.Add(label);
        }
        for (var i = 0; i < layout.Count; i++)
        {
            if (layout.Loose[i])
                _loose.Add(i);
        }
        if (_loose.Count > 0)
        {
            var label = new TextBlock
            {
                Text = Tr("On their own"),
                Width = GroupLabelWidth,
                TextAlignment = TextAlignment.Center,
                FontSize = 14,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            };
            _groupNames[LooseGroup] = label;
            _labels.Children.Add(label);
        }
        var sizes = Enumerable.Range(0, layout.Count).Where(i => !layout.Excluded[i]).Select(i => layout.Radius[i] * 2).OrderBy(d => d).ToList();
        _typicalFace = sizes.Count == 0 ? 40 : sizes[sizes.Count / 2];
    }

    // Colours follow the app's accent hue, light for a dark window and darker for a light one. On a dark window the
    // groups glow and the links between members curve ("Constellation"); on a light one the groups are flat tinted
    // areas and the links straight ("islands").
    private void ApplyStyle()
    {
        if (_layout is null)
            return;
        var dark = ActualTheme == ElementTheme.Dark;
        _curve = dark ? 0.14 : 0;
        double baseHue = 210, saturation = GraphColours.Saturation;
        if (MainWindow.ThemeBrush("AccentFillColorDefaultBrush") is SolidColorBrush { Color: var accent })
        {
            baseHue = GraphColours.HueOf(accent.R, accent.G, accent.B);
            saturation = GraphColours.SaturationOf(accent.R, accent.G, accent.B);
        }
        var colours = Enumerable.Range(0, GraphColours.Palette).Select(i =>
        {
            var (r, g, b) = GraphColours.Group(i, baseHue, dark, saturation);
            return Windows.UI.Color.FromArgb(255, r, g, b);
        }).ToArray();
        // A palette with accents colours the groups with them instead, then with lighter or darker shades.
        if (MainWindow.CurrentShades is { Accents.Count: > 0 } shades)
        {
            Rgb[] accents = [.. shades.Accents, shades.Button, shades.Fill];
            for (var i = 0; i < colours.Length; i++)
            {
                var c = accents[i % accents.Length].Lighten(i < accents.Length ? 0 : dark ? 0.15 : -0.15);
                colours[i] = Windows.UI.Color.FromArgb(255, c.R, c.G, c.B);
            }
        }
        _ringBrushes = colours.Select(c => new SolidColorBrush(c)).ToArray();
        var grey = MainWindow.ThemeBrush("TextFillColorTertiaryBrush");

        foreach (var (key, path) in _bucketPaths)
        {
            var colour = key / LineSteps - 1;
            var share = (double)(key % LineSteps) / (LineSteps - 1);
            path.Stroke = colour < 0 ? grey : _ringBrushes[colour];
            path.StrokeThickness = 0.6 + 2.4 * share;
            path.Opacity = colour < 0 ? 0.08 + 0.4 * share : (dark ? 0.2 : 0.16) + 0.45 * share;
        }
        foreach (var (group, rings) in _glows)
        {
            var colour = colours[_colourOf[_members[group][0]]];
            for (var r = 0; r < rings.Length; r++)
            {
                if (dark)
                {
                    rings[r].Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(11, colour.R, colour.G, colour.B));
                    rings[r].Stroke = null;
                    rings[r].Visibility = Visibility.Visible;
                }
                else
                {
                    rings[r].Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(34, colour.R, colour.G, colour.B));
                    rings[r].Stroke = r == 0 ? new SolidColorBrush(Windows.UI.Color.FromArgb(120, colour.R, colour.G, colour.B)) : null;
                    rings[r].StrokeThickness = 1.2;
                    rings[r].Visibility = r == 0 ? Visibility.Visible : Visibility.Collapsed;
                }
            }
            if (_groupNames.TryGetValue(group, out var label))
                label.Foreground = new SolidColorBrush(colour);
        }
        if (_groupNames.TryGetValue(LooseGroup, out var loose))
            loose.Foreground = MainWindow.ThemeBrush("TextFillColorSecondaryBrush");
    }

    // Each group's middle and the radius around its members; the halo or area follows when faces are dragged.
    private void UpdateAreas()
    {
        if (_layout is null)
            return;
        var dark = _curve > 0;
        if (_loose.Count > 0)
        {
            double l = double.MaxValue, t = double.MaxValue, r = double.MinValue, b = double.MinValue;
            foreach (var i in _loose)
            {
                l = Math.Min(l, _layout.X[i] - _layout.Radius[i]);
                r = Math.Max(r, _layout.X[i] + _layout.Radius[i]);
                t = Math.Min(t, _layout.Y[i] - _layout.Radius[i]);
                b = Math.Max(b, _layout.Y[i] + _layout.Radius[i]);
            }
            _groupAt[LooseGroup] = ((l + r) / 2, (t + b) / 2, (b - t) / 2 + 8);
        }
        foreach (var (group, list) in _members)
        {
            double cx = 0, cy = 0;
            foreach (var i in list)
            {
                cx += _layout.X[i];
                cy += _layout.Y[i];
            }
            cx /= list.Count;
            cy /= list.Count;
            double reach = 0;
            foreach (var i in list)
                reach = Math.Max(reach, Math.Sqrt(Math.Pow(_layout.X[i] - cx, 2) + Math.Pow(_layout.Y[i] - cy, 2)) + _layout.Radius[i]);
            reach += 14;
            _groupAt[group] = (cx, cy, reach);
            var rings = _glows[group];
            for (var r = 0; r < rings.Length; r++)
            {
                var radius = dark ? (reach * 1.15 + 6) * (1 - r * 0.16) : reach;
                rings[r].Width = rings[r].Height = radius * 2;
                Canvas.SetLeft(rings[r], cx - radius);
                Canvas.SetTop(rings[r], cy - radius);
            }
        }
    }

    private int LineStep(int k) => (int)Math.Round(_share[k] * (LineSteps - 1));

    /// <summary>Where everyone is now, to start from next time.</summary>
    public Dictionary<string, (double X, double Y)> Positions()
    {
        var result = new Dictionary<string, (double X, double Y)>(StringComparer.CurrentCultureIgnoreCase);
        if (_layout is null)
            return result;
        for (var i = 0; i < _graph.People.Count && i < _layout.Count; i++)
            result[_graph.People[i].Name] = (_layout.X[i], _layout.Y[i]);
        return result;
    }

    /// <summary>Zooms so the whole graph fits.</summary>
    public void Fit()
    {
        if (_layout is null || _layout.Count == 0)
            return;
        if (ActualWidth <= 0 || ActualHeight <= 0)
        {
            _fitPending = true;
            return;
        }
        _fitPending = false;
        _userMoved = false;
        var (left, top, right, bottom) = _layout.Bounds();
        var areas = new List<(double X, double Y, double R)>();
        foreach (var at in _groupAt.Values)
        {
            areas.Add(at);
            left = Math.Min(left, at.X - at.R);
            right = Math.Max(right, at.X + at.R);
            top = Math.Min(top, at.Y - at.R);
            bottom = Math.Max(bottom, at.Y + at.R);
        }
        var margin = 0.04 * Math.Min(ActualWidth, ActualHeight);
        double l = left, t = top, r = right, b = bottom;
        var scale = 1.0;
        // The names of the groups and of the lowest faces are a fixed size on screen, so how much room they need in
        // the picture depends on the zoom: a few rounds settle it.
        for (var pass = 0; pass < 4; pass++)
        {
            (l, t, r, b) = (left, top, right, bottom + 24 / scale); // the name under the lowest face
            foreach (var (x, y, reach) in areas)
            {
                t = Math.Min(t, y - reach - 26 / scale); // the group's name above it
                l = Math.Min(l, x - 110 / scale);
                r = Math.Max(r, x + 110 / scale);
            }
            scale = Math.Clamp(Math.Min((ActualWidth - 2 * margin) / Math.Max(1, r - l), (ActualHeight - 2 * margin) / Math.Max(1, b - t)), MinZoom, 1.5);
        }
        _scale = scale;
        _transform.ScaleX = _transform.ScaleY = _scale;
        _transform.TranslateX = ActualWidth / 2 - (l + r) / 2 * _scale;
        _transform.TranslateY = ActualHeight / 2 - (t + b) / 2 * _scale;
        UpdateFaceSizes();
        UpdateLabels();
    }

    /// <summary>Picks out the people whose names match (the search box); everyone else fades. Empty: all.</summary>
    public void Highlight(string query)
    {
        query = query.Trim();
        _matches = query.Length == 0 ? null
            : Enumerable.Range(0, _graph.People.Count).Where(i => NameSearch.Matches(_graph.People[i].Name, query)).ToHashSet();
        ApplyLook();
    }

    /// <summary>Moves a person to the middle and picks them out; false if they are not in the graph.</summary>
    public bool FocusPerson(string name)
    {
        if (_layout is null || !_index.TryGetValue(name, out var i))
            return false;
        _userMoved = true;
        _transform.TranslateX = ActualWidth / 2 - _layout.X[i] * _scale;
        _transform.TranslateY = ActualHeight / 2 - _layout.Y[i] * _scale;
        SetHover(i, -1);
        UpdateLabels();
        return true;
    }

    // ---- Drawing ----

    private void UpdatePositions()
    {
        if (_layout is null)
            return;
        for (var i = 0; i < _nodes.Length; i++)
        {
            Canvas.SetLeft(_nodes[i], _layout.X[i] - _layout.Radius[i]);
            Canvas.SetTop(_nodes[i], _layout.Y[i] - _layout.Radius[i]);
        }
        for (var k = 0; k < _figures.Length; k++)
        {
            var (a, b) = _ends[k];
            _figures[k].StartPoint = new Point(_layout.X[a], _layout.Y[a]);
            _segments[k].Point1 = CurvePoint(a, b);
            _segments[k].Point2 = new Point(_layout.X[b], _layout.Y[b]);
        }
        UpdateAreas();
        if (_hoverNode >= 0 || _hoverTie >= 0)
            UpdateFocus();
        UpdateLabels();
    }

    // The control point of a link: its middle, pushed sideways a little on a dark window so the links curve.
    private Point CurvePoint(int a, int b)
    {
        var (ax, ay, bx, by) = (_layout!.X[a], _layout.Y[a], _layout.X[b], _layout.Y[b]);
        return new Point((ax + bx) / 2 - (by - ay) * _curve, (ay + by) / 2 + (bx - ax) * _curve);
    }

    // A face keeps at least MinFaceSize on screen however far out the graph is zoomed.
    private void UpdateFaceSizes()
    {
        if (_layout is null)
            return;
        for (var i = 0; i < _faceScale.Length; i++)
        {
            var factor = Math.Max(1, MinFaceSize / (_layout.Radius[i] * 2 * _scale));
            _faceScale[i].ScaleX = _faceScale[i].ScaleY = factor;
        }
    }

    // On screen, half the size of a face.
    private double ScreenRadius(int i) => Math.Max(MinFaceSize / 2, _layout!.Radius[i] * _scale);

    // Names stay the same size whatever the zoom: shown for the person pointed at and their circle, for search
    // matches, and for everyone once zoomed in far enough for them to fit.
    private void UpdateLabels()
    {
        if (_layout is null)
            return;
        for (var i = 0; i < _names.Length; i++)
        {
            var big = _layout.Radius[i] * 2 * _scale >= NameFaceSize;
            var shown = big || _nodes.Length <= 12 || _layout.Excluded[i] || i == _hoverNode
                        || (_hoverNode >= 0 && _neighbours[_hoverNode].Contains(i)) || _matches?.Contains(i) == true;
            if (_hoverNode >= 0 && !_layout.Excluded[_hoverNode] && i != _hoverNode && !_neighbours[_hoverNode].Contains(i) && !_layout.Excluded[i])
                shown = false;
            _names[i].Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
            if (!shown)
                continue;
            var (x, y) = ToScreen(_layout.X[i], _layout.Y[i]);
            Canvas.SetLeft(_names[i], x - LabelWidth / 2);
            Canvas.SetTop(_names[i], y + ScreenRadius(i) + 2);
        }
        // Group names stand in for the people's names while those are too small to read.
        var named = _typicalFace * _scale >= NameFaceSize;
        foreach (var (group, label) in _groupNames)
        {
            label.Visibility = (named && group != LooseGroup) || !_groupAt.ContainsKey(group) ? Visibility.Collapsed : Visibility.Visible;
            if (label.Visibility == Visibility.Collapsed)
                continue;
            var (cx, cy, reach) = _groupAt[group];
            var (x, y) = ToScreen(cx, cy - reach);
            Canvas.SetLeft(label, x - GroupLabelWidth / 2);
            Canvas.SetTop(label, y - 22);
        }
    }

    // Pointing at a person fades everyone outside their circle; pointing at a line picks out its two ends.
    private void ApplyLook()
    {
        var accent = MainWindow.ThemeBrush("AccentFillColorDefaultBrush");
        var ring = MainWindow.ThemeBrush("CardStrokeColorDefaultBrush");
        var hubHovered = _hoverNode >= 0 && _layout?.Excluded[_hoverNode] == true;
        HashSet<int>? lit = null;
        if (_hoverNode >= 0 && !hubHovered)
            lit = new HashSet<int>(_neighbours[_hoverNode]) { _hoverNode };
        else if (_hoverTie >= 0)
            lit = new HashSet<int> { _ends[_hoverTie].A, _ends[_hoverTie].B };
        else if (_matches is not null)
            lit = _matches;
        for (var i = 0; i < _nodes.Length; i++)
        {
            _nodes[i].Opacity = lit is null || lit.Contains(i) || _layout?.Excluded[i] == true ? 1 : 0.2;
            var picked = i == _hoverNode || (_matches?.Contains(i) == true && _hoverNode < 0);
            _rings[i].Stroke = picked ? accent : _colourOf[i] >= 0 && _colourOf[i] < _ringBrushes.Length ? _ringBrushes[_colourOf[i]] : ring;
            _rings[i].StrokeThickness = picked ? 3.5 : 2.5;
        }
        // Everything outside the focus fades; the links of the focus are drawn again on top, in the accent colour.
        _lines.Opacity = lit is null ? 1 : 0.3;
        _focus.Stroke = accent;
        _focus.StrokeThickness = 2;
        _focus.Opacity = 0.9;
        UpdateFocus();
        UpdateLabels();
    }

    private void UpdateFocus()
    {
        if (_layout is null)
            return;
        var geometry = new PathGeometry();
        for (var k = 0; k < _ends.Length; k++)
        {
            var (a, b) = _ends[k];
            var touching = k == _hoverTie || (_hoverNode >= 0 && (a == _hoverNode || b == _hoverNode));
            if (!touching)
                continue;
            var figure = new PathFigure { StartPoint = new Point(_layout.X[a], _layout.Y[a]), IsClosed = false, IsFilled = false };
            figure.Segments.Add(new QuadraticBezierSegment { Point1 = CurvePoint(a, b), Point2 = new Point(_layout.X[b], _layout.Y[b]) });
            geometry.Figures.Add(figure);
        }
        _focus.Data = geometry;
    }

    private void SetHover(int node, int tie)
    {
        if (node == _hoverNode && tie == _hoverTie)
            return;
        _hoverNode = node;
        _hoverTie = tie;
        ProtectedCursor = InputSystemCursor.Create(node >= 0 || tie >= 0 ? InputSystemCursorShape.Hand : InputSystemCursorShape.Arrow);
        ApplyLook();
    }

    private (double X, double Y) ToScreen(double x, double y) => (x * _scale + _transform.TranslateX, y * _scale + _transform.TranslateY);

    private (double X, double Y) ToWorld(Point at) => ((at.X - _transform.TranslateX) / _scale, (at.Y - _transform.TranslateY) / _scale);

    private int NodeAt(Point at)
    {
        if (_layout is null)
            return -1;
        var (x, y) = ToWorld(at);
        for (var i = _layout.Count - 1; i >= 0; i--) // the top-most face first
        {
            var reach = ScreenRadius(i) / _scale + 2 / _scale;
            var dx = x - _layout.X[i];
            var dy = y - _layout.Y[i];
            if (dx * dx + dy * dy <= reach * reach)
                return i;
        }
        return -1;
    }

    private int TieAt(Point at)
    {
        if (_layout is null || _ends.Length == 0)
            return -1;
        var (x, y) = ToWorld(at);
        // Each link is two straight pieces through the top of its curve, which follows the curve closely enough to point at.
        var lines = new (double, double, double, double)[_ends.Length * 2];
        for (var k = 0; k < _ends.Length; k++)
        {
            var (a, b) = _ends[k];
            var control = CurvePoint(a, b);
            var apexX = (_layout.X[a] + _layout.X[b] + 2 * control.X) / 4;
            var apexY = (_layout.Y[a] + _layout.Y[b] + 2 * control.Y) / 4;
            lines[2 * k] = (_layout.X[a], _layout.Y[a], apexX, apexY);
            lines[2 * k + 1] = (apexX, apexY, _layout.X[b], _layout.Y[b]);
        }
        var found = ForceLayout.LinkAt(x, y, lines, LineReach / _scale);
        return found < 0 ? -1 : found / 2;
    }

    private void ShowTieTip(int tie, Point at)
    {
        if (tie < 0 || FindTie(tie) is not { } found)
        {
            _tieTip.Visibility = Visibility.Collapsed;
            return;
        }
        _tieTipText.Text = TieText(found);
        _tieTip.Margin = new Thickness(Math.Max(0, at.X + 14), Math.Max(0, at.Y + 14), 0, 0);
        _tieTip.Visibility = Visibility.Visible;
    }

    /// <summary>"Anna and Ben: 12 photos together, near each other 3 times".</summary>
    public static string TieText(PeopleTie tie)
    {
        var together = tie.Together == 1 ? Tr("1 photo together") : Tr("{0} photos together", tie.Together.ToString("N0"));
        var nearby = tie.Nearby == 1 ? Tr("near each other once") : Tr("near each other {0} times", tie.Nearby.ToString("N0"));
        var what = tie.Together > 0 && tie.Nearby > 0 ? Tr("{0}, {1}", together, nearby)
                 : tie.Together > 0 ? together : nearby;
        return Tr("{0} and {1}: {2}", tie.A, tie.B, what);
    }

    private PeopleTie? FindTie(int k)
    {
        if (k < 0 || k >= _ends.Length)
            return null;
        var (a, b) = _ends[k];
        var nameA = _graph.People[a].Name;
        var nameB = _graph.People[b].Name;
        return _graph.Ties.FirstOrDefault(t => t.Joins(nameA) && t.Joins(nameB));
    }

    // ---- The live layout while a face is dragged ----

    private void StartLoop()
    {
        if (_running)
            return;
        _running = true;
        CompositionTarget.Rendering += OnRendering;
    }

    private void StopLoop()
    {
        if (!_running)
            return;
        _running = false;
        CompositionTarget.Rendering -= OnRendering;
    }

    private void OnRendering(object? sender, object e)
    {
        if (_layout is null)
        {
            StopLoop();
            return;
        }
        _layout.Step();
        UpdatePositions();
        if (_layout.IsSettled && _pressedNode < 0)
        {
            StopLoop();
            LayoutMoved?.Invoke();
        }
    }

    // ---- Pointer ----

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(this);
        if (!point.Properties.IsLeftButtonPressed)
            return;
        _pressed = true;
        _moved = false;
        _pressedAt = _lastAt = point.Position;
        _pressedNode = NodeAt(point.Position);
        _pointer = e.Pointer;
        CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        var at = e.GetCurrentPoint(this).Position;
        if (!_pressed)
        {
            var node = NodeAt(at);
            var tie = node >= 0 ? -1 : TieAt(at);
            SetHover(node, tie);
            ShowTieTip(tie, at);
            return;
        }
        if (!_moved && Math.Abs(at.X - _pressedAt.X) < ClickSlop && Math.Abs(at.Y - _pressedAt.Y) < ClickSlop)
            return;
        if (!_moved)
        {
            _moved = true;
            _tieTip.Visibility = Visibility.Collapsed;
            if (_pressedNode >= 0 && _layout is not null && !_layout.Excluded[_pressedNode])
            {
                SetHover(_pressedNode, -1);
                _layout.Fixed[_pressedNode] = true;
                _layout.AlphaTarget = ForceLayout.DragHeat;
                _layout.Reheat(ForceLayout.DragHeat);
                StartLoop();
            }
        }
        if (_pressedNode >= 0 && _layout is not null && !_layout.Excluded[_pressedNode])
        {
            (_layout.X[_pressedNode], _layout.Y[_pressedNode]) = ToWorld(at);
            if (!_running)
                UpdatePositions();
        }
        else
        {
            _userMoved = true;
            _transform.TranslateX += at.X - _lastAt.X;
            _transform.TranslateY += at.Y - _lastAt.Y;
            UpdateLabels();
        }
        _lastAt = at;
        e.Handled = true;
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_pressed)
            return;
        var at = e.GetCurrentPoint(this).Position;
        var node = _pressedNode;
        var clicked = !_moved;
        EndPress();
        e.Handled = true;
        if (!clicked)
            return;
        if (node >= 0)
            PersonClicked?.Invoke(_graph.People[node].Name);
        else if (FindTie(TieAt(at)) is { } tie)
            TieClicked?.Invoke(tie, at);
    }

    private void EndPress()
    {
        if (!_pressed)
            return;
        _pressed = false;
        if (_pointer is not null)
            ReleasePointerCapture(_pointer);
        _pointer = null;
        if (_pressedNode >= 0 && _layout is not null && _moved)
        {
            _layout.Fixed[_pressedNode] = false;
            _layout.AlphaTarget = 0; // cools down and stands still again
        }
        _pressedNode = -1;
    }

    private void OnPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        var ctrl = (e.KeyModifiers & Windows.System.VirtualKeyModifiers.Control) != 0;
        if (!WheelZooms && !ctrl)
            return; // the page around scrolls
        var point = e.GetCurrentPoint(this);
        var delta = point.Properties.MouseWheelDelta;
        if (delta == 0)
            return;
        ZoomAround(point.Position, Math.Pow(1.0015, delta));
        e.Handled = true;
    }

    /// <summary>Zooms in (factor above 1) or out around a point, e.g. the pointer, or the middle for the buttons.</summary>
    public void ZoomAround(Point at, double factor)
    {
        var scale = Math.Clamp(_scale * factor, MinZoom, MaxZoom);
        var (x, y) = ToWorld(at);
        _userMoved = true;
        _scale = scale;
        _transform.ScaleX = _transform.ScaleY = scale;
        _transform.TranslateX = at.X - x * scale;
        _transform.TranslateY = at.Y - y * scale;
        UpdateFaceSizes();
        UpdateLabels();
    }

    public void ZoomBy(double factor) => ZoomAround(new Point(ActualWidth / 2, ActualHeight / 2), factor);

    private void OnRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        var at = e.GetPosition(this);
        var node = NodeAt(at);
        if (node < 0 || PersonMenu?.Invoke(_graph.People[node].Name) is not { } menu)
            return;
        menu.ShowAt(this, new FlyoutShowOptions { Position = at });
        e.Handled = true;
    }
}
