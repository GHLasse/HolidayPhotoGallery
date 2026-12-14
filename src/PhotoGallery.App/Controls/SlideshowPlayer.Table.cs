using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using PhotoGallery.Core.Slideshow;

namespace PhotoGallery.App.Controls;

// The light table move (DS-2) drawn natively: the two photo layers themselves are the prints, so nothing is swapped in
// or out at the start and the end (a web page covering the XAML flashed empty frames there). The Core frames move the
// prints; this adds the table behind them, the white print border and a slight tilt, all as composition animations.
public sealed partial class SlideshowPlayer
{
    private const double PrintBorder = 0.055;

    private async Task RunTableAsync(ISlideTransition transition, Layer outgoing, Layer incoming, int version)
    {
        // Everything the move draws is drawn once, almost invisibly, before it starts: the new photo, the table and the
        // print borders, so nothing has to be uploaded to the GPU or built while the move runs (a first frame that
        // takes half a second makes the move seem to start late and jump).
        incoming.Root.Opacity = 0.01;
        var hasBorders = Prepare(outgoing, out var growOut) & Prepare(incoming, out var growIn);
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
        await Task.Delay(300);
        if (version != _version)
            return;

        RunTransition(transition, outgoing, incoming, () => EndTable(outgoing, incoming));
        if (_finishTransition is null)
            return; // the move ended at once (animations could not start)
        try
        {
            var compositor = Microsoft.UI.Xaml.Media.CompositionTarget.GetCompositorForCurrentThread();
            var d = transition.Duration;
            var linear = compositor.CreateLinearEasingFunction();
            var ease1 = compositor.CreateCubicBezierEasingFunction(new Vector2(.45f, 0), new Vector2(.25f, 1));
            var ease3 = compositor.CreateCubicBezierEasingFunction(new Vector2(.2f, .75f), new Vector2(.12f, 1));

            var table = compositor.CreateScalarKeyFrameAnimation();
            table.Target = "Opacity";
            table.Duration = d;
            table.InsertKeyFrame(0f, 0f, linear);
            table.InsertKeyFrame(.18f, 1f, linear);
            table.InsertKeyFrame(.72f, 1f, linear);
            table.InsertKeyFrame(.99f, 0f, linear);
            table.InsertKeyFrame(1f, 0f, linear);
            Start(TableBg, table);

            // A slight roll: the outgoing print leans one way as it lifts, the incoming one the other way and straightens.
            var rollOut = compositor.CreateScalarKeyFrameAnimation();
            rollOut.Target = "Rotation";
            rollOut.Duration = d;
            rollOut.InsertKeyFrame(0f, 0f, ease1);
            rollOut.InsertKeyFrame(.32f, -4f, ease1);
            rollOut.InsertKeyFrame(.62f, -7f, linear);
            rollOut.InsertKeyFrame(1f, -7f, linear);
            Start(outgoing.Root, rollOut);
            var rollIn = compositor.CreateScalarKeyFrameAnimation();
            rollIn.Target = "Rotation";
            rollIn.Duration = d;
            rollIn.InsertKeyFrame(0f, 6f, linear);
            rollIn.InsertKeyFrame(.32f, 6f, ease1);
            rollIn.InsertKeyFrame(.62f, 3f, ease3);
            rollIn.InsertKeyFrame(1f, 0f, linear);
            Start(incoming.Root, rollIn);

            if (hasBorders)
            {
                var borderOut = compositor.CreateVector3KeyFrameAnimation();
                borderOut.Target = "Scale";
                borderOut.Duration = d;
                borderOut.InsertKeyFrame(0f, Vector3.One, ease1);
                borderOut.InsertKeyFrame(.32f, new Vector3(growOut, 1), linear);
                borderOut.InsertKeyFrame(1f, new Vector3(growOut, 1), linear);
                Start(outgoing.Frame, borderOut);
                var borderIn = compositor.CreateVector3KeyFrameAnimation();
                borderIn.Target = "Scale";
                borderIn.Duration = d;
                borderIn.InsertKeyFrame(0f, new Vector3(growIn, 1), linear);
                borderIn.InsertKeyFrame(.62f, new Vector3(growIn, 1), ease3);
                borderIn.InsertKeyFrame(1f, Vector3.One, linear);
                Start(incoming.Frame, borderIn);
            }
        }
        catch (Exception ex)
        {
            App.Trace($"slideshow light table: {ex.Message}");
        }
    }

    // The print border is a white rectangle as big as the shown photo, behind it: scaled up by the border width it
    // frames the photo evenly on every side, and at scale 1 it is hidden behind the photo itself.
    private static bool Prepare(Layer layer, out Vector2 grow)
    {
        grow = Vector2.One;
        layer.Frame.Visibility = Visibility.Collapsed;
        layer.Image.UpdateLayout();
        double w = layer.Image.ActualWidth, h = layer.Image.ActualHeight;
        if (w < 8 || h < 8)
            return false;
        var border = PrintBorder * Math.Min(w, h);
        layer.Frame.Width = w;
        layer.Frame.Height = h;
        layer.Frame.CenterPoint = new Vector3((float)w / 2, (float)h / 2, 0);
        layer.Frame.Scale = Vector3.One;
        layer.Frame.Visibility = Visibility.Visible;
        grow = new Vector2((float)((w + 2 * border) / w), (float)((h + 2 * border) / h));
        return true;
    }

    private void EndTable(Layer outgoing, Layer incoming)
    {
        foreach (UIElement element in new UIElement[] { TableBg, outgoing.Frame, incoming.Frame })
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
