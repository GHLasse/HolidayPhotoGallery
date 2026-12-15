using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PhotoGallery.Core.Slideshow;
using Windows.UI;
using Shapes = Microsoft.UI.Xaml.Shapes;

namespace PhotoGallery.App.Controls;

// The photo pile move (DS-2) drawn natively in perspective, like the light table and the washing line: the two photo
// layers are the top print (the photo moved from) and the print pulled out (the next photo), so nothing is swapped at
// the start and the end. Every print is a flat element whose TransformMatrix, a full 4×4 with the perspective in it,
// comes from Core's PhotoPileTransition.PrintToScreen. The compositor has no matrix key frames, so each element's matrix
// rows are Vector4 key frame animations in a property set, put together by an expression. The other prints lie in
// PileWorld, under the photo layers and in pile order; until PhotoPileTransition.SwapTime a copy of the next photo lies
// in its place there (under the prints above it), and the photo layer takes over once it has slid out.
public sealed partial class SlideshowPlayer
{
    /// <summary>Frames the move is cut into (the print sliding out is quick).</summary>
    private const int PileSamples = 91;

    // The property sets that drive the matrices, with the element each one moves. They are kept until the move ends and
    // then set to the identity, so a matrix expression the compositor keeps running after StopAnimation (Lasse
    // 2026-12-15: the photo moved from stayed tilted in the top left on every other slide after a pile) leaves the
    // element as it was.
    private readonly List<(UIElement Element, CompositionPropertySet Set, ExpressionAnimation Expression)> _pileMatrices = [];

    // The matrix's rows, without the third (always 0, 0, 1, 0: the prints are flat).
    private const string MatrixExpression =
        "Matrix4x4(p.R1.X, p.R1.Y, p.R1.Z, p.R1.W, p.R2.X, p.R2.Y, p.R2.Z, p.R2.W, 0, 0, 1, 0, p.R4.X, p.R4.Y, p.R4.Z, p.R4.W)";

    /// <summary>Plays the move's photo layers by opacity only: their perspective comes from the matrices.</summary>
    private sealed class PileLayers(PhotoPileTransition pile) : ISlideTransition
    {
        public string Key => pile.Key;

        public TimeSpan Duration => pile.Duration;

        public TransitionFrame At(double t)
        {
            var frame = pile.At(t);
            return new TransitionFrame(new LayerFrame(frame.Outgoing.Opacity), new LayerFrame(frame.Incoming.Opacity));
        }
    }

    private async Task RunPhotoPileAsync(PhotoPileTransition pile, Layer outgoing, Layer incoming, int version)
    {
        // As for the light table, everything is drawn once, almost invisibly, before the move starts.
        incoming.Root.Opacity = 0.01;
        var hasBorders = Prepare(outgoing, out var growOut) & Prepare(incoming, out var growIn);
        var pictures = new (ImageSource? Source, double Aspect)[pile.Count];
        var wanted = Enumerable.Range(1, pile.Count - 1).Where(m => m != pile.Picked && pile.Prints[m] is { IsVideo: false }).ToList();
        var loading = Task.WhenAll(wanted.Select(m => LineThumb(pile.Prints[m]!.Path)));
        await Task.WhenAny(loading, Task.Delay(TimeSpan.FromSeconds(2)));
        if (version != _version)
            return;
        foreach (var m in wanted)
        {
            var task = LineThumb(pile.Prints[m]!.Path);
            if (task.IsCompletedSuccessfully)
                pictures[m] = task.Result;
        }
        var aspects = new double[pile.Count];
        for (var m = 0; m < aspects.Length; m++)
            aspects[m] = pictures[m].Aspect > 0 ? pictures[m].Aspect : 1.5;
        aspects[0] = AspectOf(outgoing);
        aspects[pile.Picked] = AspectOf(incoming);
        double width = Stage.ActualWidth, height = Stage.ActualHeight;
        if (width < 8 || height < 8)
        {
            RunTransition(new FadeTransition(SlideTransitions.FadeTime), outgoing, incoming, () => EndPile(outgoing, incoming));
            return;
        }
        pile.Fit(aspects, width / height);

        var (copyShade, prints, shadow) = BuildPile(pile, pictures, incoming.Image.Source, height);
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
        PileWorld.Opacity = 0.01;
        // The photo layers take their place in the pile's perspective (at the start the top one is exactly where it rests).
        foreach (var layer in new[] { outgoing, incoming })
        {
            layer.Root.CenterPoint = Vector3.Zero;
            layer.Root.Rotation = 0;
        }
        var layerFit = LayerToPrint(pile, 0, width, height);
        var incomingFit = LayerToPrint(pile, pile.Picked, width, height);
        outgoing.Root.TransformMatrix = layerFit * ToPixels(pile.PrintToScreen(0, 0), height);
        incoming.Root.TransformMatrix = incomingFit * ToPixels(pile.PrintToScreen(pile.Picked, 0), height);
        foreach (var (m, element, fit) in prints)
            element.TransformMatrix = fit * ToPixels(pile.PrintToScreen(m, 0), height);
        shadow.Element.TransformMatrix = shadow.Fit * ToPixels(pile.ShadowToScreen(0), height);
        await Task.Delay(300);
        if (version != _version)
            return;

        RunTransition(new PileLayers(pile), outgoing, incoming, () => EndPile(outgoing, incoming), PileSamples);
        if (_finishTransition is null)
            return; // the move ended at once (animations could not start)
        try
        {
            var compositor = Microsoft.UI.Xaml.Media.CompositionTarget.GetCompositorForCurrentThread();
            var d = pile.Duration;
            var linear = compositor.CreateLinearEasingFunction();
            var ts = Enumerable.Range(0, PileSamples).Select(i => (double)i / (PileSamples - 1)).ToList();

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

            void Matrix(UIElement element, Func<double, Matrix4x4> value)
            {
                var set = compositor.CreatePropertySet();
                var first = value(0);
                set.InsertVector4("R1", new Vector4(first.M11, first.M12, first.M13, first.M14));
                set.InsertVector4("R2", new Vector4(first.M21, first.M22, first.M23, first.M24));
                set.InsertVector4("R4", new Vector4(first.M41, first.M42, first.M43, first.M44));
                var rows = ts.Select(value).ToList();
                foreach (var (name, row) in new (string, Func<Matrix4x4, Vector4>)[]
                {
                    ("R1", m => new Vector4(m.M11, m.M12, m.M13, m.M14)),
                    ("R2", m => new Vector4(m.M21, m.M22, m.M23, m.M24)),
                    ("R4", m => new Vector4(m.M41, m.M42, m.M43, m.M44)),
                })
                {
                    var a = compositor.CreateVector4KeyFrameAnimation();
                    a.Duration = d;
                    for (var i = 0; i < ts.Count; i++)
                        a.InsertKeyFrame((float)ts[i], row(rows[i]), linear);
                    set.StartAnimation(name, a);
                }
                var expression = compositor.CreateExpressionAnimation(MatrixExpression);
                expression.SetReferenceParameter("p", set);
                expression.Target = "TransformMatrix";
                _pileMatrices.Add((element, set, expression));
                Start(element, expression);
            }

            // The table, the pile and its shadow come in and go out together.
            Start(TableBg, Scalar("Opacity", PhotoPileTransition.Props));
            PileWorld.Opacity = 1;
            Start(shadow.Element, Scalar("Opacity", PhotoPileTransition.Props));
            Matrix(shadow.Element, t => shadow.Fit * ToPixels(pile.ShadowToScreen(t), height));
            foreach (var (m, element, fit) in prints)
            {
                // The copy of the next photo goes a moment after its layer has come in over it (no gap between the two).
                Func<double, double> opacity = m == pile.Picked
                    ? t => t <= PhotoPileTransition.SwapTime + 0.01 ? PhotoPileTransition.Props(t) : 0
                    : PhotoPileTransition.Props;
                Start(element, Scalar("Opacity", opacity));
                Matrix(element, t => fit * ToPixels(pile.PrintToScreen(m, t), height));
            }
            Start(copyShade, Scalar("Opacity", t => 1 - pile.Shade(pile.Picked, t)));
            Matrix(outgoing.Root, t => layerFit * ToPixels(pile.PrintToScreen(0, t), height));
            Matrix(incoming.Root, t => incomingFit * ToPixels(pile.PrintToScreen(pile.Picked, t), height));
            if (hasBorders)
            {
                // The white border grows with the props around the photo and shrinks behind it again at the end.
                Start(outgoing.Frame, Vector("Scale", t => Vector3.Lerp(Vector3.One, new Vector3(growOut, 1), (float)PhotoPileTransition.Props(t))));
                Start(incoming.Frame, Vector("Scale", t => Vector3.Lerp(Vector3.One, new Vector3(growIn, 1), (float)PhotoPileTransition.Props(t))));
            }
        }
        catch (Exception ex)
        {
            App.Trace($"slideshow photo pile: {ex.Message}");
        }
    }

    /// <summary>From a photo layer's pixels (the photo fitted in the middle of the stage) to its print's photo coordinates.</summary>
    private static Matrix4x4 LayerToPrint(PhotoPileTransition pile, int m, double width, double height)
    {
        var photoHeight = pile.FitHeight(m) * height;
        return Matrix4x4.CreateTranslation((float)(-width / 2), (float)(-height / 2), 0) * Matrix4x4.CreateScale((float)(1 / photoHeight), (float)(1 / photoHeight), 1);
    }

    /// <summary>From an element's pixels to world-sized units around its centre (one unit is <paramref name="unit"/> pixels).</summary>
    private static Matrix4x4 ElementToUnits(double elementWidth, double elementHeight, double unit) =>
        Matrix4x4.CreateTranslation((float)(-elementWidth / 2), (float)(-elementHeight / 2), 0) * Matrix4x4.CreateScale((float)(1 / unit), (float)(1 / unit), 1);

    /// <summary>Core's screen coordinates (screen heights) to the stage's pixels.</summary>
    private static Matrix4x4 ToPixels(Matrix4x4 toScreen, double height) =>
        toScreen * Matrix4x4.CreateScale((float)height, (float)height, 1);

    /// <summary>
    /// Fills the pile: the shadow first, then the prints from the bottom up (a print is a white card with its picture, and
    /// a dark veil for how deep it lies), the copy of the next photo among them. Each print is laid out as big as the
    /// screen would show it at rest; its matrix does the rest.
    /// </summary>
    private (UIElement CopyShade, List<(int M, UIElement Element, Matrix4x4 Fit)> Prints, (UIElement Element, Matrix4x4 Fit) Shadow) BuildPile(
        PhotoPileTransition pile, (ImageSource? Source, double Aspect)[] pictures, ImageSource? next, double height)
    {
        PileWorld.Children.Clear();
        var u = height;
        double shadowWidth = PhotoPileTransition.ShadowWidth * u, shadowHeight = PhotoPileTransition.ShadowHeight * u;
        var shadowElement = new Shapes.Ellipse
        {
            Width = shadowWidth,
            Height = shadowHeight,
            IsHitTestVisible = false,
            Fill = new RadialGradientBrush
            {
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(140, 0, 0, 0), Offset = 0 },
                    new GradientStop { Color = Color.FromArgb(0, 0, 0, 0), Offset = 1 },
                },
            },
        };
        PileWorld.Children.Add(Placed(shadowElement, 0, 0));
        var shadow = ((UIElement)shadowElement, ElementToUnits(shadowWidth, shadowHeight, u));

        var card = new SolidColorBrush(Color.FromArgb(255, 0xFB, 0xFA, 0xF6));
        var blank = new SolidColorBrush(Color.FromArgb(255, 70, 70, 76));
        var prints = new List<(int, UIElement, Matrix4x4)>();
        UIElement copyShade = null!;
        for (var m = pile.Count - 1; m >= 1; m--)
        {
            var aspect = pile.Aspect(m);
            var border = pile.Border(m);
            double w = (aspect + 2 * border) * u, h = (1 + 2 * border) * u;
            var group = new Grid { Width = w, Height = h, IsHitTestVisible = false };
            group.Children.Add(new Border { Background = card });
            var source = m == pile.Picked ? next : pictures[m].Source;
            var margin = new Thickness(border * u);
            if (source is not null)
                group.Children.Add(new Image { Source = source, Stretch = Stretch.Fill, Margin = margin });
            else
                group.Children.Add(new Border { Background = blank, Margin = margin });
            var veil = new Border { Background = new SolidColorBrush(Color.FromArgb(255, 0, 0, 0)), Opacity = 1 - pile.Shade(m, 0) };
            group.Children.Add(veil);
            PileWorld.Children.Add(Placed(group, 0, 0));
            prints.Add((m, group, ElementToUnits(w, h, u)));
            if (m == pile.Picked)
                copyShade = veil;
        }
        return (copyShade, prints, shadow);
    }

    private void EndPile(Layer outgoing, Layer incoming)
    {
        var elements = new List<UIElement> { TableBg, PileWorld, outgoing.Frame, incoming.Frame, outgoing.Root, incoming.Root };
        foreach (var child in PileWorld.Children)
        {
            elements.Add(child);
            if (child is Panel panel)
                elements.AddRange(panel.Children);
        }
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
        ResetPileMatrices();
        TableBg.Opacity = 0;
        PileWorld.Opacity = 0;
        PileWorld.Children.Clear();
        var centre = new Vector3((float)Stage.ActualWidth / 2, (float)Stage.ActualHeight / 2, 0);
        foreach (var layer in new[] { outgoing, incoming })
        {
            layer.Frame.Visibility = Visibility.Collapsed;
            layer.Frame.Scale = Vector3.One;
            layer.Root.TransformMatrix = Matrix4x4.Identity;
            layer.Root.CenterPoint = centre;
        }
        if (!ReferenceEquals(outgoing, _front))
            ClearLayer(outgoing);
        App.Trace("slideshow photo pile: ended, layers flat again");
    }

    /// <summary>
    /// Ends every matrix the pile started: the key frames stop, the rows become the identity's (so the expression, if
    /// the compositor still evaluates it, gives the identity), the element's animation is stopped and its matrix set
    /// back to the identity.
    /// </summary>
    private void ResetPileMatrices()
    {
        foreach (var (element, set, expression) in _pileMatrices)
        {
            try
            {
                foreach (var name in new[] { "R1", "R2", "R4" })
                    set.StopAnimation(name);
                set.InsertVector4("R1", new Vector4(1, 0, 0, 0));
                set.InsertVector4("R2", new Vector4(0, 1, 0, 0));
                set.InsertVector4("R4", new Vector4(0, 0, 0, 1));
                element.StopAnimation(expression);
                element.TransformMatrix = Matrix4x4.Identity;
            }
            catch (Exception ex)
            {
                App.Trace($"slideshow photo pile reset: {ex.Message}");
            }
        }
        _pileMatrices.Clear();
    }
}
