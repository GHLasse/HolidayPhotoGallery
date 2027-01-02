using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using PhotoGallery.App.Imaging;
using PhotoGallery.Core.Editing;
using PhotoGallery.Core.Slideshow;
using Windows.UI;
using Shapes = Microsoft.UI.Xaml.Shapes;

namespace PhotoGallery.App.Controls;

// The face to face move (DS-2) drawn natively, like the light table and the washing line: the two photo layers are the
// photos themselves, each cut to a circle by a composition clip (the first shrinks to the ring around its face, the
// second grows from a face into the whole photo), the dark window colour is the table layer's background, and the
// other faces, the rings and the accent line are drawn above in FaceWorld, their links below the two photos in LinkWorld,
// both moved by the camera as a whole. Core's FaceToFaceTransition says where everything is at every moment.
public sealed partial class SlideshowPlayer
{
    private const int FaceSamples = 61;

    /// <summary>Square face pictures cut from the photos of the people around the two faces, by photo and box.</summary>
    private readonly Dictionary<string, Task<ImageSource?>> _faceCrops = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The ring and line shapes live in a shape visual this far to the top left, so nothing lies outside its size.</summary>
    private const float ShapeOrigin = 10000;

    private Task<ImageSource?> FaceCrop(FacePerson person)
    {
        var key = $"{person.Path}|{person.Box}";
        if (!_faceCrops.TryGetValue(key, out var task))
        {
            if (_faceCrops.Count > 24)
                _faceCrops.Clear(); // an endless show would keep every face it ever met
            _faceCrops[key] = task = CutFaceAsync(person);
        }
        return task;
    }

    private static async Task<ImageSource?> CutFaceAsync(FacePerson person)
    {
        try
        {
            var image = await ImageLoader.DecodePixelsAsync(person.Path, 1280);
            var box = person.Box;
            var size = Math.Max(box.Width * image.Width, box.Height * image.Height) * 1.6;
            var side = (int)Math.Clamp(size, 8, Math.Min(image.Width, image.Height));
            var x = (int)Math.Clamp(box.CenterX * image.Width - side / 2.0, 0, image.Width - side);
            var y = (int)Math.Clamp(box.CenterY * image.Height - side / 2.0, 0, image.Height - side);
            var crop = new DecodedImage(ImageMath.Crop(image.Pixels, image.Width, image.Height, new PixelRect(x, y, side, side)), side, side);
            return await ImageLoader.ToImageSourceAsync(crop);
        }
        catch (Exception ex)
        {
            App.Trace($"slideshow face to face picture: {ex.Message}");
            return null;
        }
    }

    private async Task RunFaceToFaceAsync(FaceToFaceTransition move, Layer outgoing, Layer incoming, int version)
    {
        // Everything is drawn once, almost invisibly, before the move starts, as for the light table.
        incoming.Root.Opacity = 0.01;
        outgoing.Image.UpdateLayout();
        incoming.Image.UpdateLayout();
        double width = Stage.ActualWidth, height = Stage.ActualHeight;
        if (width < 8 || height < 8)
        {
            RunTransition(new FadeTransition(SlideTransitions.FadeTime), outgoing, incoming, () => EndFaces(outgoing, incoming));
            return;
        }
        move.Fit(AspectOf(outgoing), AspectOf(incoming), width / height);
        var loading = Task.WhenAll(move.Others.Select(FaceCrop));
        await Task.WhenAny(loading, Task.Delay(TimeSpan.FromSeconds(2)));
        if (version != _version)
            return;
        var pictures = move.Others.Select(o => FaceCrop(o) is { IsCompletedSuccessfully: true } done ? done.Result : null).ToList();

        var background = MainWindow.FaceBackground();
        TableBg.Background = new SolidColorBrush(background);
        TableBg.Opacity = 0.01;
        var accent = MainWindow.FaceAccent();
        var nodes = BuildFaces(move, pictures, height);
        var nameViews = BuildFaceNames(move, height);
        FaceWorld.Opacity = 1;
        LinkWorld.Opacity = 1;
        PlaceFaceWorld(move.Camera(0), width, height);
        await Task.Delay(300);
        if (version != _version)
            return;

        RunTransition(move, outgoing, incoming, () => EndFaces(outgoing, incoming), FaceSamples);
        if (_finishTransition is null)
            return; // the move ended at once (animations could not start)
        try
        {
            var compositor = Microsoft.UI.Xaml.Media.CompositionTarget.GetCompositorForCurrentThread();
            var d = move.Duration;
            var linear = compositor.CreateLinearEasingFunction();
            var ts = Enumerable.Range(0, FaceSamples).Select(i => (double)i / (FaceSamples - 1)).ToList();

            ScalarKeyFrameAnimation Scalar(Func<double, double> value)
            {
                var a = compositor.CreateScalarKeyFrameAnimation();
                a.Duration = d;
                foreach (var t in ts)
                    a.InsertKeyFrame((float)t, (float)value(t), linear);
                return a;
            }

            Vector2KeyFrameAnimation Vector2s(Func<double, Vector2> value)
            {
                var a = compositor.CreateVector2KeyFrameAnimation();
                a.Duration = d;
                foreach (var t in ts)
                    a.InsertKeyFrame((float)t, value(t), linear);
                return a;
            }

            Vector3KeyFrameAnimation Vector3s(string target, Func<double, Vector3> value)
            {
                var a = compositor.CreateVector3KeyFrameAnimation();
                a.Target = target;
                a.Duration = d;
                foreach (var t in ts)
                    a.InsertKeyFrame((float)t, value(t), linear);
                return a;
            }

            ScalarKeyFrameAnimation Facade(string target, Func<double, double> value)
            {
                var a = Scalar(value);
                a.Target = target;
                return a;
            }

            // Both photos are cut to circles: the first to its ring, the second from a face to the whole photo. The cut is
            // a fixed round clip moved to the face and grown by the clip's own scale (animating the geometry's radius
            // is not reliably picked up by a clip). Each part has its own guard, so one failing leaves the others.
            var cutA = CutClip(outgoing, compositor, move.FaceAPosition, width, height);
            AnimateCut(cutA, compositor, ts, d, linear, t => move.CutRadiusA(t) * height / ClipUnit);
            var cutB = CutClip(incoming, compositor, move.FaceBOnLayer, width, height);
            AnimateCut(cutB, compositor, ts, d, linear, t => move.CutRadiusB(t) / move.ScaleB * height / ClipUnit);
            App.Trace($"slideshow face to face: clips {(cutA is null ? "A missing" : "A set")}, {(cutB is null ? "B missing" : "B set")}");

            // The dark background of the floating faces, and the camera moving everything.
            Start(TableBg, Facade("Opacity", FaceToFaceTransition.Background));
            Start(FaceWorld, Vector3s("Scale", t =>
            {
                var z = (float)move.Camera(t).Zoom;
                return new Vector3(z, z, 1);
            }));
            Start(LinkWorld, Vector3s("Scale", t =>
            {
                var z = (float)move.Camera(t).Zoom;
                return new Vector3(z, z, 1);
            }));
            Start(FaceWorld, Vector3s("Translation", t =>
            {
                var c = move.Camera(t);
                return new Vector3((float)(width / 2 - c.Zoom * c.X * height), (float)(height / 2 - c.Zoom * c.Y * height), 0);
            }));
            Start(LinkWorld, Vector3s("Translation", t =>
            {
                var c = move.Camera(t);
                return new Vector3((float)(width / 2 - c.Zoom * c.X * height), (float)(height / 2 - c.Zoom * c.Y * height), 0);
            }));
            // The other faces and the links between them pop in and leave again.
            foreach (var (group, other) in nodes.Faces)
            {
                Start(group, Facade("Opacity", t => FaceToFaceTransition.Appear(other, t) * FaceToFaceTransition.Gone(t)));
                Start(group, Vector3s("Scale", t =>
                {
                    var s = (float)(0.6 + 0.4 * FaceToFaceTransition.Appear(other, t));
                    return new Vector3(s, s, 1);
                }));
            }
            foreach (var (line, a, b) in nodes.Links)
                Start(line, Facade("Opacity", t => 0.55 * FaceToFaceTransition.Gone(t) * Math.Min(Presence(move, a, t), Presence(move, b, t))));

            if (nameViews.A is { } nameA)
                Start(nameA, Facade("Opacity", FaceToFaceTransition.NameAAlpha));
            if (nameViews.B is { } nameB)
                Start(nameB, Facade("Opacity", FaceToFaceTransition.NameBAlpha));

            try
            {
                DrawRingsAndLine(move, compositor, accent, ts, d, linear, height);
            }
            catch (Exception ex)
            {
                App.Trace($"slideshow face to face rings: {ex.Message}");
            }
        }
        catch (Exception ex)
        {
            App.Trace($"slideshow face to face: {ex.Message}");
        }
    }

    /// <summary>How much of a node is there: the two main faces always, the others as they pop in.</summary>
    private static double Presence(FaceToFaceTransition move, int node, double t) => node < 2 ? 1 : FaceToFaceTransition.Appear(node - 2, t);

    /// <summary>Radius of the clip's own circle in pixels; the clip's scale makes it as big as the cut should be.</summary>
    private const float ClipUnit = 1000;

    /// <summary>A circular clip on the layer's visual, at a point of the layer (in screen heights); it starts big enough to show everything.</summary>
    private static CompositionClip? CutClip(Layer layer, Compositor compositor, (double X, double Y) centre, double width, double height)
    {
        try
        {
            // The photo's own visual, not the layer root's: the root's Scale and Translation are used through XAML's facade,
            // and an element can't have both the facade and its visual in use. The image never has the facade used.
            var visual = ElementCompositionPreview.GetElementVisual(layer.Image);
            var ellipse = compositor.CreateEllipseGeometry();
            ellipse.Center = Vector2.Zero;
            ellipse.Radius = new Vector2(ClipUnit);
            var clip = compositor.CreateGeometricClip(ellipse);
            // The clip lies on the photo itself, which sits in the middle of the layer: its origin is where the photo starts.
            var originX = (width - layer.Image.ActualWidth) / 2;
            var originY = (height - layer.Image.ActualHeight) / 2;
            clip.Offset = new Vector2((float)(centre.X * height - originX), (float)(centre.Y * height - originY));
            clip.Scale = new Vector2(100);
            visual.Clip = clip;
            return visual.Clip is null ? null : clip;
        }
        catch (Exception ex)
        {
            App.Trace($"slideshow face to face clip: {ex.Message}");
            return null;
        }
    }

    private static void AnimateCut(CompositionClip? clip, Compositor compositor, List<double> ts, TimeSpan duration,
                                   CompositionEasingFunction linear, Func<double, double> scale)
    {
        if (clip is null)
            return;
        try
        {
            var a = compositor.CreateVector2KeyFrameAnimation();
            a.Duration = duration;
            foreach (var t in ts)
                a.InsertKeyFrame((float)t, new Vector2((float)Math.Max(0.001, scale(t))), linear);
            clip.StartAnimation("Scale", a);
        }
        catch (Exception ex)
        {
            App.Trace($"slideshow face to face clip animation: {ex.Message}");
        }
    }

    private void PlaceFaceWorld((double Zoom, double X, double Y) camera, double width, double height)
    {
        foreach (var world in new[] { FaceWorld, LinkWorld })
        {
            world.CenterPoint = Vector3.Zero;
            world.Scale = new Vector3((float)camera.Zoom, (float)camera.Zoom, 1);
            world.Translation = new Vector3((float)(width / 2 - camera.Zoom * camera.X * height), (float)(height / 2 - camera.Zoom * camera.Y * height), 0);
        }
    }

    private (List<(UIElement Group, int Other)> Faces, List<(UIElement Line, int A, int B)> Links) BuildFaces(
        FaceToFaceTransition move, List<ImageSource?> pictures, double height)
    {
        FaceWorld.Children.Clear();
        var u = height;
        var white = new SolidColorBrush(Color.FromArgb(255, 255, 255, 255));
        // Where each node lies: the two main faces, then the others.
        var places = new List<(double X, double Y)> { move.FaceAPosition, move.FaceBPosition };
        for (var i = 0; i < move.Others.Count; i++)
        {
            var p = move.OtherPlace(i);
            places.Add((p.X, p.Y));
        }
        var links = new List<(UIElement, int, int)>();
        foreach (var (a, b) in move.Links)
        {
            var line = new Shapes.Line
            {
                X1 = places[a].X * u,
                Y1 = places[a].Y * u,
                X2 = places[b].X * u,
                Y2 = places[b].Y * u,
                Stroke = white,
                StrokeThickness = 2.5,
                Opacity = 0,
                IsHitTestVisible = false,
            };
            LinkWorld.Children.Add(line);
            links.Add((line, a, b));
        }
        var faces = new List<(UIElement, int)>();
        for (var i = 0; i < move.Others.Count; i++)
        {
            var p = move.OtherPlace(i);
            var radius = p.Radius * u;
            var group = new Canvas { Width = 0, Height = 0, Opacity = 0, IsHitTestVisible = false };
            Canvas.SetLeft(group, p.X * u);
            Canvas.SetTop(group, p.Y * u);
            group.CenterPoint = Vector3.Zero;
            var rim = new Shapes.Ellipse { Width = 2 * radius + 5, Height = 2 * radius + 5, Fill = new SolidColorBrush(Color.FromArgb(217, 255, 255, 255)), IsHitTestVisible = false };
            Canvas.SetLeft(rim, -radius - 2.5);
            Canvas.SetTop(rim, -radius - 2.5);
            var disc = new Shapes.Ellipse { Width = 2 * radius, Height = 2 * radius, IsHitTestVisible = false };
            disc.Fill = pictures[i] is { } source
                ? new ImageBrush { ImageSource = source, Stretch = Stretch.UniformToFill }
                : new SolidColorBrush(Color.FromArgb(255, 90, 96, 110));
            Canvas.SetLeft(disc, -radius);
            Canvas.SetTop(disc, -radius);
            group.Children.Add(rim);
            group.Children.Add(disc);
            FaceWorld.Children.Add(group);
            faces.Add((group, i));
        }
        return (faces, links);
    }

    /// <summary>The names of the two main faces as dark pills under their rings (invisible until the move fades them in), or null where a face gets no name.</summary>
    private (UIElement? A, UIElement? B) BuildFaceNames(FaceToFaceTransition move, double height)
    {
        UIElement? Pill(string? name, bool second)
        {
            if (string.IsNullOrWhiteSpace(name))
                return null;
            var size = Math.Max(10, move.NameFontSize * height);
            var text = new TextBlock
            {
                Text = name,
                FontSize = size,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                FontFamily = new FontFamily("Segoe UI Variable Text"),
                Foreground = new SolidColorBrush(Color.FromArgb(255, 255, 255, 255)),
                TextWrapping = TextWrapping.NoWrap,
                IsHitTestVisible = false,
            };
            var pill = new Border
            {
                Child = text,
                Background = new SolidColorBrush(Color.FromArgb(150, 0, 0, 0)),
                CornerRadius = new CornerRadius(size * 0.6),
                Padding = new Thickness(size * 0.55, size * 0.15, size * 0.55, size * 0.2),
                Opacity = 0,
                IsHitTestVisible = false,
            };
            pill.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            var anchor = move.NameAnchor(second);
            Canvas.SetLeft(pill, anchor.X * height - pill.DesiredSize.Width / 2);
            Canvas.SetTop(pill, anchor.Y * height);
            FaceWorld.Children.Add(pill);
            return pill;
        }
        return (Pill(move.NameA, false), Pill(move.NameB, true));
    }

    /// <summary>
    /// The rings round the first and second face and the accent line from one to the other, as composition shapes
    /// (their "trim" draws them), in a visual that sits on FaceWorld and so is moved by the camera too.
    /// </summary>
    private void DrawRingsAndLine(FaceToFaceTransition move, Compositor compositor, Color accent, List<double> ts, TimeSpan duration,
                                  CompositionEasingFunction linear, double height)
    {
        var root = compositor.CreateContainerVisual();
        float P(double v) => (float)(v * height) + ShapeOrigin;
        ShapeVisual NewShapes()
        {
            var visual = compositor.CreateShapeVisual();
            visual.Size = new Vector2(2 * ShapeOrigin);
            visual.Offset = new Vector3(-ShapeOrigin, -ShapeOrigin, 0);
            visual.Opacity = 0;
            root.Children.InsertAtTop(visual);
            return visual;
        }
        ScalarKeyFrameAnimation Scalar(Func<double, double> value)
        {
            var a = compositor.CreateScalarKeyFrameAnimation();
            a.Duration = duration;
            foreach (var t in ts)
                a.InsertKeyFrame((float)t, (float)value(t), linear);
            return a;
        }
        CompositionSpriteShape Ring(ShapeVisual into, (double X, double Y) centre, float radius, Color colour, float thickness, out CompositionEllipseGeometry geometry)
        {
            geometry = compositor.CreateEllipseGeometry();
            geometry.Center = new Vector2(P(centre.X), P(centre.Y));
            geometry.Radius = new Vector2(radius);
            geometry.TrimStart = 0;
            geometry.TrimEnd = 0;
            geometry.TrimOffset = 0.75f; // starts at the top
            var shape = compositor.CreateSpriteShape(geometry);
            shape.StrokeBrush = compositor.CreateColorBrush(colour);
            shape.StrokeThickness = thickness;
            shape.StrokeStartCap = CompositionStrokeCap.Round;
            shape.StrokeEndCap = CompositionStrokeCap.Round;
            into.Shapes.Add(shape);
            return shape;
        }
        var ringR = (float)(move.RingRadius * height);
        var px = (float)(height / 900.0); // line widths follow the screen's size

        // The first face's ring, drawn round it in the first moments, and it goes with the cut photo.
        var visA = NewShapes();
        Ring(visA, move.FaceAPosition, ringR + 7 * px, Color.FromArgb(230, 255, 255, 255), 1.6f * px, out var whiteA);
        Ring(visA, move.FaceAPosition, ringR, accent, 4.5f * px, out var accentA);
        visA.StartAnimation("Opacity", Scalar(FaceToFaceTransition.PhotoAAlpha));
        whiteA.StartAnimation("TrimEnd", Scalar(FaceToFaceTransition.RingA));
        accentA.StartAnimation("TrimEnd", Scalar(FaceToFaceTransition.RingA));

        // The second face: a plain ring while it opens, lit in the accent colour once the line has reached it.
        var visB = NewShapes();
        Ring(visB, move.FaceBPosition, ringR, Color.FromArgb(217, 255, 255, 255), 2.5f * px, out var plainB);
        Ring(visB, move.FaceBPosition, ringR, accent, 4.5f * px, out var litB);
        plainB.TrimEnd = 1;
        visB.StartAnimation("Opacity", Scalar(t => FaceToFaceTransition.ShowB(t) * FaceToFaceTransition.RingBAlpha(t)));
        var radiusB = compositor.CreateVector2KeyFrameAnimation();
        radiusB.Duration = duration;
        foreach (var t in ts)
        {
            var r = (float)(move.CutRadiusB(t) * height);
            radiusB.InsertKeyFrame((float)t, new Vector2(r), linear);
        }
        plainB.StartAnimation("Radius", radiusB);
        litB.StartAnimation("Radius", radiusB);
        litB.StartAnimation("TrimEnd", Scalar(FaceToFaceTransition.RingBLit));

        // The accent line shoots from the first face to the second, a bright head at its tip.
        var visL = NewShapes();
        var a = move.FaceAPosition;
        var b = move.FaceBPosition;
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        var len = Math.Sqrt(dx * dx + dy * dy);
        var gap = (move.RingRadius * height + 7 * px) / height;
        var s0 = (X: a.X + dx / len * gap, Y: a.Y + dy / len * gap);
        var s1 = (X: b.X - dx / len * gap, Y: b.Y - dy / len * gap);
        var lineGeometry = compositor.CreateLineGeometry();
        lineGeometry.Start = new Vector2(P(s0.X), P(s0.Y));
        lineGeometry.End = new Vector2(P(s0.X), P(s0.Y));
        var lineShape = compositor.CreateSpriteShape(lineGeometry);
        lineShape.StrokeBrush = compositor.CreateColorBrush(accent);
        lineShape.StrokeThickness = 4 * px;
        lineShape.StrokeStartCap = CompositionStrokeCap.Round;
        lineShape.StrokeEndCap = CompositionStrokeCap.Round;
        visL.Shapes.Add(lineShape);
        var head = compositor.CreateEllipseGeometry();
        head.Center = new Vector2(P(s0.X), P(s0.Y));
        head.Radius = Vector2.Zero;
        var headShape = compositor.CreateSpriteShape(head);
        headShape.FillBrush = compositor.CreateColorBrush(Color.FromArgb(255, 255, 255, 255));
        visL.Shapes.Add(headShape);
        visL.StartAnimation("Opacity", Scalar(FaceToFaceTransition.LineAlpha));
        var tip = compositor.CreateVector2KeyFrameAnimation();
        tip.Duration = duration;
        var headCentre = compositor.CreateVector2KeyFrameAnimation();
        headCentre.Duration = duration;
        var headRadius = compositor.CreateVector2KeyFrameAnimation();
        headRadius.Duration = duration;
        foreach (var t in ts)
        {
            var p = FaceToFaceTransition.LineProgress(t);
            var e = new Vector2(P(s0.X + (s1.X - s0.X) * p), P(s0.Y + (s1.Y - s0.Y) * p));
            tip.InsertKeyFrame((float)t, e, linear);
            headCentre.InsertKeyFrame((float)t, e, linear);
            headRadius.InsertKeyFrame((float)t, new Vector2(p > 0 && p < 1 ? 6 * px : 0), linear);
        }
        lineGeometry.StartAnimation("End", tip);
        head.StartAnimation("Center", headCentre);
        head.StartAnimation("Radius", headRadius);

        ElementCompositionPreview.SetElementChildVisual(FaceWorld, root);
    }

    private void EndFaces(Layer outgoing, Layer incoming)
    {
        var elements = new List<UIElement> { TableBg, FaceWorld, LinkWorld, outgoing.Root, incoming.Root };
        elements.AddRange(FaceWorld.Children);
        elements.AddRange(LinkWorld.Children);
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
        FaceWorld.Opacity = 0;
        FaceWorld.Children.Clear();
        LinkWorld.Opacity = 0;
        LinkWorld.Children.Clear();
        try
        {
            ElementCompositionPreview.SetElementChildVisual(FaceWorld, null);
            ElementCompositionPreview.GetElementVisual(outgoing.Image).Clip = null;
            ElementCompositionPreview.GetElementVisual(incoming.Image).Clip = null;
        }
        catch (Exception ex)
        {
            App.Trace($"slideshow face to face end: {ex.Message}");
        }
        if (!ReferenceEquals(outgoing, _front))
            ClearLayer(outgoing);
    }
}
