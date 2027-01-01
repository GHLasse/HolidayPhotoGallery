using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PhotoGallery.App.Imaging;
using PhotoGallery.Core.Slideshow;
using Windows.UI;
using Shapes = Microsoft.UI.Xaml.Shapes;

namespace PhotoGallery.App.Controls;

// The washing line move (DS-2) drawn natively, like the light table: the two photo layers are the main prints, so
// nothing is swapped at the start and the end. Core's WashingLineTransition gives the camera, the swing and the layout;
// this puts the table behind, and above the layers a canvas (LineWorld) with the line, the pegs, the dates and the
// other prints, which the camera moves as a whole by scaling and shifting it. Everything is a composition animation.
public sealed partial class SlideshowPlayer
{
    /// <summary>Frames the move is cut into (the camera's glide would show corners with fewer).</summary>
    private const int LineSamples = 61;

    /// <summary>The small pictures of the prints beside the two photos, by path, with their width over height.</summary>
    private readonly Dictionary<string, Task<(ImageSource? Source, double Aspect)>> _lineThumbs = new(StringComparer.OrdinalIgnoreCase);

    private const uint LineThumbSize = 480;

    private Task<(ImageSource? Source, double Aspect)> LineThumb(string path)
    {
        if (!_lineThumbs.TryGetValue(path, out var task))
        {
            if (_lineThumbs.Count > 60)
                _lineThumbs.Clear();
            _lineThumbs[path] = task = LoadLineThumbAsync(path);
        }
        return task;
    }

    private static async Task<(ImageSource? Source, double Aspect)> LoadLineThumbAsync(string path)
    {
        try
        {
            var pixels = await ImageLoader.DecodePixelsAsync(path, LineThumbSize);
            return (await ImageLoader.ToImageSourceAsync(pixels), (double)pixels.Width / Math.Max(1, pixels.Height));
        }
        catch (Exception ex)
        {
            App.Trace($"slideshow washing line picture: {ex.Message}");
            return (null, 1.5);
        }
    }

    private async Task RunWashingLineAsync(WashingLineTransition line, Layer outgoing, Layer incoming, int version)
    {
        // As for the light table, everything is drawn once, almost invisibly, before the move starts.
        incoming.Root.Opacity = 0.01;
        var hasBorders = Prepare(outgoing, out var growOut) & Prepare(incoming, out var growIn);
        var pictures = new (ImageSource? Source, double Aspect)[line.Prints.Count];
        var wanted = Enumerable.Range(0, line.Prints.Count).Where(i => i != line.From && i != line.To && !line.Prints[i].IsVideo).ToList();
        var loading = Task.WhenAll(wanted.Select(i => LineThumb(line.Prints[i].Path)));
        await Task.WhenAny(loading, Task.Delay(TimeSpan.FromSeconds(2)));
        if (version != _version)
            return;
        foreach (var i in wanted)
        {
            var task = LineThumb(line.Prints[i].Path);
            if (task.IsCompletedSuccessfully)
                pictures[i] = task.Result;
        }
        var aspects = new double[line.Prints.Count];
        for (var i = 0; i < aspects.Length; i++)
            aspects[i] = pictures[i].Aspect > 0 ? pictures[i].Aspect : 1.5;
        aspects[line.From] = AspectOf(outgoing);
        aspects[line.To] = AspectOf(incoming);
        double width = Stage.ActualWidth, height = Stage.ActualHeight;
        if (width < 8 || height < 8)
        {
            RunTransition(new FadeTransition(SlideTransitions.FadeTime), outgoing, incoming, () => EndLine(outgoing, incoming));
            return;
        }
        line.Fit(aspects, width / height);

        var groups = BuildLine(line, pictures, height);
        var (centre, edge) = MainWindow.TableColours();
        TableBg.Background = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0.5, 0),
            EndPoint = new Windows.Foundation.Point(0.5, 1),
            GradientStops =
            {
                new GradientStop { Color = centre, Offset = 0 },
                new GradientStop { Color = edge, Offset = 1 },
            },
        };
        TableBg.Opacity = 0.01;
        LineWorld.Opacity = 0.01;
        PlaceWorld(line.Camera(0), width, height);
        await Task.Delay(300);
        if (version != _version)
            return;

        RunTransition(line, outgoing, incoming, () => EndLine(outgoing, incoming), LineSamples);
        if (_finishTransition is null)
            return; // the move ended at once (animations could not start)
        try
        {
            var compositor = Microsoft.UI.Xaml.Media.CompositionTarget.GetCompositorForCurrentThread();
            var d = line.Duration;
            var linear = compositor.CreateLinearEasingFunction();
            var ts = Enumerable.Range(0, LineSamples).Select(i => (double)i / (LineSamples - 1)).ToList();

            ScalarKeyFrameAnimation Scalar(string target, Func<double, double> value)
            {
                var a = compositor.CreateScalarKeyFrameAnimation();
                a.Target = target;
                a.Duration = d;
                foreach (var t in ts)
                    a.InsertKeyFrame((float)t, (float)value(t), linear);
                return a;
            }

            Vector3KeyFrameAnimation Vector(string target, Func<double, Vector3> value)
            {
                var a = compositor.CreateVector3KeyFrameAnimation();
                a.Target = target;
                a.Duration = d;
                foreach (var t in ts)
                    a.InsertKeyFrame((float)t, value(t), linear);
                return a;
            }

            // The table and the props come in and go out together.
            Start(TableBg, Scalar("Opacity", WashingLineTransition.Props));
            Start(LineWorld, Scalar("Opacity", WashingLineTransition.Props));
            // The camera moves the world: zoom, and the shift that puts the camera's spot in the screen's middle.
            Start(LineWorld, Vector("Scale", t =>
            {
                var z = (float)line.Camera(t).Zoom;
                return new Vector3(z, z, 1);
            }));
            Start(LineWorld, Vector("Translation", t =>
            {
                var c = line.Camera(t);
                return new Vector3((float)(width / 2 - c.Zoom * c.X * height), (float)(height / 2 - c.Zoom * c.Y * height), 0);
            }));
            // The prints sway about their top centre; the two layers swing about their own centre (Core moves them for it).
            foreach (var (index, group) in groups)
                Start(group, Scalar("Rotation", t => line.Angle(index, t) * 180 / Math.PI));
            Start(outgoing.Root, Scalar("Rotation", t => line.Angle(line.From, t) * 180 / Math.PI));
            Start(incoming.Root, Scalar("Rotation", t => line.Angle(line.To, t) * 180 / Math.PI));
            if (hasBorders)
            {
                // The white border grows with the props around the photo and shrinks behind it again at the end.
                Start(outgoing.Frame, Vector("Scale", t => Vector3.Lerp(Vector3.One, new Vector3(growOut, 1), (float)WashingLineTransition.Props(t))));
                Start(incoming.Frame, Vector("Scale", t => Vector3.Lerp(Vector3.One, new Vector3(growIn, 1), (float)WashingLineTransition.Props(t))));
            }
        }
        catch (Exception ex)
        {
            App.Trace($"slideshow washing line: {ex.Message}");
        }
    }

    /// <summary>The photo's width over height as it shows on its layer (after <see cref="Prepare"/> laid it out).</summary>
    private static double AspectOf(Layer layer) =>
        layer.Image.ActualWidth >= 8 && layer.Image.ActualHeight >= 8 ? layer.Image.ActualWidth / layer.Image.ActualHeight : 1.5;

    /// <summary>Puts the camera at a place before the move starts (and when it can't animate).</summary>
    private void PlaceWorld(WashingCamera camera, double width, double height)
    {
        LineWorld.CenterPoint = Vector3.Zero;
        LineWorld.Scale = new Vector3((float)camera.Zoom, (float)camera.Zoom, 1);
        LineWorld.Translation = new Vector3((float)(width / 2 - camera.Zoom * camera.X * height), (float)(height / 2 - camera.Zoom * camera.Y * height), 0);
    }

    /// <summary>
    /// Fills the world with the line, the pegs and dates of every print and the pictures of the ones that are not the two
    /// photo layers. World units are screen heights (a print's photo is one high), the line is at y = 0. Returns each
    /// print's group, which turns about the print's top centre.
    /// </summary>
    private List<(int Index, UIElement Group)> BuildLine(WashingLineTransition line, (ImageSource? Source, double Aspect)[] pictures, double height)
    {
        LineWorld.Children.Clear();
        var (accent, light) = MainWindow.LineColours();
        var culture = CultureOf(PhotoGallery.Core.Localization.Strings.Language);
        var u = height;
        var points = line.LinePoints();
        // The line first, so the prints and pegs hang on it: straight across each print, sagging between two.
        var figure = new PathFigure { StartPoint = new Windows.Foundation.Point(points[0].X * u, points[0].Y * u), IsClosed = false };
        for (var k = 1; k < points.Count; k++)
        {
            var from = points[k - 1];
            var to = points[k];
            if (k % 2 == 1)
            {
                figure.Segments.Add(new QuadraticBezierSegment
                {
                    Point1 = new Windows.Foundation.Point((from.X + to.X) / 2 * u, ((from.Y + to.Y) / 2 + 2 * WashingLineTransition.Sag) * u),
                    Point2 = new Windows.Foundation.Point(to.X * u, to.Y * u),
                });
            }
            else
                figure.Segments.Add(new LineSegment { Point = new Windows.Foundation.Point(to.X * u, to.Y * u) });
        }
        LineWorld.Children.Add(new Shapes.Path
        {
            Data = new PathGeometry { Figures = { figure } },
            Stroke = new SolidColorBrush(Color.FromArgb(190, 255, 255, 255)),
            StrokeThickness = Math.Max(2, u * 0.0035),
            StrokeLineJoin = PenLineJoin.Round,
            IsHitTestVisible = false,
        });

        var groups = new List<(int, UIElement)>();
        var card = new SolidColorBrush(Color.FromArgb(255, 0xFB, 0xFA, 0xF6));
        var pegBrush = new SolidColorBrush(accent);
        var bandBrush = new SolidColorBrush(Color.FromArgb(255, 0xD9, 0xDD, 0xE0));
        for (var i = 0; i < line.Prints.Count; i++)
        {
            var print = line.Layout[i];
            var main = i == line.From || i == line.To;
            var half = print.HalfWidth * u;
            // The group's origin is the print's top centre: that is what it turns about.
            var group = new Canvas { Width = 0, Height = 0, IsHitTestVisible = false };
            Canvas.SetLeft(group, print.X * u);
            Canvas.SetTop(group, 0);
            if (!main)
            {
                group.Children.Add(Placed(new Border { Width = 2 * half, Height = print.Height * u, Background = card }, -half, 0));
                if (pictures[i].Source is { } source)
                    group.Children.Add(Placed(new Image { Width = print.Aspect * u, Height = u, Stretch = Stretch.Fill, Source = source }, -print.Aspect * u / 2, print.Border * u));
                else
                    group.Children.Add(Placed(new Border { Width = print.Aspect * u, Height = u, Background = new SolidColorBrush(Color.FromArgb(255, 70, 70, 76)) }, -print.Aspect * u / 2, print.Border * u));
            }
            // Two pegs, a coloured body with a metal band, clipping the print to the line.
            var pegHeight = 0.11 * u;
            var pegWidth = pegHeight * 0.32;
            foreach (var side in new[] { -1, 1 })
            {
                var x = side * half * WashingLineTransition.PegPosition;
                group.Children.Add(Placed(new Border { Width = pegWidth, Height = pegHeight, Background = pegBrush, CornerRadius = new CornerRadius(pegWidth * 0.3) }, x - pegWidth / 2, -pegHeight * 0.4));
                group.Children.Add(Placed(new Border { Width = pegWidth * 1.24, Height = pegHeight * 0.09, Background = bandBrush }, x - pegWidth * 0.62, -pegHeight * 0.12));
            }
            if (line.Prints[i].Taken is { } taken)
            {
                var date = new TextBlock
                {
                    Text = line.PlaceOf(i) is { } place ? line.LabelOf(taken, culture) + "\n" + place : line.LabelOf(taken, culture),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Width = 2 * half,
                    TextAlignment = TextAlignment.Center,
                    FontFamily = new FontFamily("Ink Free, Segoe Print, Segoe UI"),
                    FontSize = 0.07 * u,
                    Foreground = new SolidColorBrush(light),
                    IsHitTestVisible = false,
                };
                group.Children.Add(Placed(date, -half, (print.Height + 0.02) * u));
            }
            group.CenterPoint = Vector3.Zero;
            LineWorld.Children.Add(group);
            groups.Add((i, group));
        }
        return groups;
    }

    private static T Placed<T>(T element, double left, double top) where T : UIElement
    {
        Canvas.SetLeft(element, left);
        Canvas.SetTop(element, top);
        element.IsHitTestVisible = false;
        return element;
    }

    private void EndLine(Layer outgoing, Layer incoming)
    {
        var elements = new List<UIElement> { TableBg, LineWorld, outgoing.Frame, incoming.Frame, outgoing.Root, incoming.Root };
        elements.AddRange(LineWorld.Children);
        foreach (var element in elements)
        {
            foreach (var running in _running.Where(r => ReferenceEquals(r.Element, element)).ToList())
            {
                try
                {
                    element.StopAnimation(running.Animation);
                }
                catch (Exception ex)
                {
                    App.Trace($"slideshow stop animation: {ex.Message}");
                }
                _running.Remove(running);
            }
        }
        TableBg.Opacity = 0;
        LineWorld.Opacity = 0;
        LineWorld.Children.Clear();
        foreach (var layer in new[] { outgoing, incoming })
        {
            layer.Frame.Visibility = Visibility.Collapsed;
            layer.Frame.Scale = Vector3.One;
            layer.Root.Rotation = 0;
        }
        if (!ReferenceEquals(outgoing, _front))
            ClearLayer(outgoing);
    }
}
