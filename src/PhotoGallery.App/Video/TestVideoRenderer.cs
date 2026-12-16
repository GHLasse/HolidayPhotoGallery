using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Text;
using PhotoGallery.Core.Video;
using Windows.Foundation;
using Windows.UI;

namespace PhotoGallery.App.Video;

/// <summary>
/// Draws the frames of the test video (Ctrl+K "Save test video"): a fade, a light table and the globe flight. Each part
/// is a different kind of frame source, the same ones the real slideshow export will use: Win2D drawing for the simple
/// and native moves, and a picture taken from the off-screen WebView2 for the moves made in web pages.
/// </summary>
public sealed class TestVideoRenderer
{
    private readonly VideoFormat _format;
    private readonly Func<double, Task<CanvasBitmap?>> _globeFrame;

    /// <param name="globeFrame">The picture of the travel page at a time from 0 to 1, or null when it cannot be had.</param>
    public TestVideoRenderer(VideoFormat format, Func<double, Task<CanvasBitmap?>> globeFrame)
    {
        _format = format;
        _globeFrame = globeFrame;
    }

    public async Task RenderAsync(int frame, TimeSpan time, CanvasRenderTarget target)
    {
        var (part, p) = TestVideoTimeline.At(time);
        CanvasBitmap? globe = null;
        if (part == TestVideoPart.Globe)
            globe = await _globeFrame(p);
        try
        {
            using var ds = target.CreateDrawingSession();
            ds.Clear(Color.FromArgb(255, 0, 0, 0));
            switch (part)
            {
                case TestVideoPart.Fade: DrawFade(ds, p); break;
                case TestVideoPart.LightTable: DrawLightTable(ds, p); break;
                default: DrawGlobe(ds, globe, p); break;
            }
        }
        finally
        {
            globe?.Dispose();
        }
    }

    private float W => _format.Width;
    private float H => _format.Height;

    private static float Smooth(double a, double b, double x)
    {
        var t = Math.Clamp((x - a) / (b - a), 0, 1);
        return (float)(t * t * (3 - 2 * t));
    }

    private void DrawFade(CanvasDrawingSession ds, double p)
    {
        using var brush = new Microsoft.Graphics.Canvas.Brushes.CanvasLinearGradientBrush(ds, Color.FromArgb(255, 14, 70, 82), Color.FromArgb(255, 9, 28, 44))
        { StartPoint = new Vector2(0, 0), EndPoint = new Vector2(W, H) };
        ds.FillRectangle(0, 0, W, H, brush);
        var alpha = Smooth(0, 0.3, p) * (1 - Smooth(0.7, 1, p));
        using var format = new CanvasTextFormat { FontSize = H / 12, FontFamily = "Segoe UI Variable Display", HorizontalAlignment = CanvasHorizontalAlignment.Center, VerticalAlignment = CanvasVerticalAlignment.Center };
        ds.DrawText("Holiday Photo Gallery", new Rect(0, 0, W, H), Color.FromArgb((byte)(255 * alpha), 255, 255, 255), format);
    }

    private void DrawLightTable(CanvasDrawingSession ds, double p)
    {
        ds.Clear(Color.FromArgb(255, 238, 240, 236));
        var rise = Smooth(0, 0.12, p);   // up from the dark of the fade
        (float X, float Y, float Angle, Color Top, Color Bottom)[] photos =
        [
            (0.30f, 0.45f, -6, Color.FromArgb(255, 245, 160, 90), Color.FromArgb(255, 60, 140, 160)),
            (0.52f, 0.55f, 4, Color.FromArgb(255, 120, 190, 220), Color.FromArgb(255, 40, 90, 120)),
            (0.72f, 0.42f, -3, Color.FromArgb(255, 250, 215, 120), Color.FromArgb(255, 200, 100, 80)),
        ];
        var size = H * 0.42f;
        for (var i = 0; i < photos.Length; i++)
        {
            var (x, y, angle, top, bottom) = photos[i];
            var e = Smooth(0.08 + i * 0.12, 0.45 + i * 0.12, p);   // each photo slides in after the one before
            var centre = new Vector2(W * x, H * y + (1 - e) * H * 0.7f);
            var saved = ds.Transform;
            ds.Transform = Matrix3x2.CreateRotation((angle + (1 - e) * 12) * MathF.PI / 180f, centre);
            var frame = new Rect(centre.X - size * 0.75, centre.Y - size * 0.6, size * 1.5, size * 1.2);
            ds.FillRoundedRectangle(new Rect(frame.X + 6, frame.Y + 10, frame.Width, frame.Height), 6, 6, Color.FromArgb((byte)(60 * e), 0, 0, 0));
            ds.FillRoundedRectangle(frame, 6, 6, Color.FromArgb(255, 255, 255, 255));
            var inner = new Rect(frame.X + size * 0.05, frame.Y + size * 0.05, frame.Width - size * 0.1, frame.Height - size * 0.1);
            using var brush = new Microsoft.Graphics.Canvas.Brushes.CanvasLinearGradientBrush(ds, top, bottom)
            { StartPoint = new Vector2((float)inner.X, (float)inner.Y), EndPoint = new Vector2((float)inner.X, (float)(inner.Y + inner.Height)) };
            ds.FillRectangle(inner, brush);
            ds.Transform = saved;
        }
        if (rise < 1)
            ds.FillRectangle(0, 0, W, H, Color.FromArgb((byte)(255 * (1 - rise)), 9, 28, 44));
    }

    private void DrawGlobe(CanvasDrawingSession ds, CanvasBitmap? globe, double p)
    {
        ds.Clear(Color.FromArgb(255, 5, 10, 24));
        if (globe is not null)
        {
            // The picture is scaled to cover the frame (the page is 16:9 as the video is).
            var s = Math.Max(W / globe.SizeInPixels.Width, H / globe.SizeInPixels.Height);
            var w = (float)(globe.SizeInPixels.Width * s);
            var h = (float)(globe.SizeInPixels.Height * s);
            ds.DrawImage(globe, new Rect((W - w) / 2, (H - h) / 2, w, h));
        }
        var fadeIn = Smooth(0, 0.04, p);
        if (fadeIn < 1)
            ds.FillRectangle(0, 0, W, H, Color.FromArgb((byte)(255 * (1 - fadeIn)), 9, 28, 44));
    }
}
