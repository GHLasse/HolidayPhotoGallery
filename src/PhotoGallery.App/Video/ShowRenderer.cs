using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Text;
using PhotoGallery.Core.Slideshow;
using PhotoGallery.Core.Video;
using Windows.Foundation;
using Windows.UI;

namespace PhotoGallery.App.Video;

/// <summary>
/// Draws the frames of a video made from a recorded show (<see cref="ShowScript"/>) with Win2D: the slide on show, the
/// slide going out during a move, the opening title card and the fade to black at the end. This step draws the simple
/// moves (fade, cut, opening and closing fades) exactly as the player does, from the same <see cref="ISlideTransition"/>
/// frames; any other move (light table, washing line, trip, …) is shown as a plain fade until its own drawing is built
/// (steps 4 and 5).
/// </summary>
public sealed class ShowRenderer(ShowTimeline timeline, SlideImages images, VideoFormat format, Func<(Color Centre, Color Edge)>? tableColours = null) : IDisposable
{
    /// <summary>What a move without a drawing of its own is shown as.</summary>
    public static readonly ISlideTransition Fallback = new FadeTransition(SlideTransitions.FadeTime);

    private static readonly HashSet<string> Native = ["fade", "cut", "fade-in", "fade-out", "light-table"];

    private readonly Dictionary<string, SlideImage?> _covers = [];

    private float W => format.Width;
    private float H => format.Height;

    public async Task RenderAsync(int frame, TimeSpan time, CanvasRenderTarget target)
    {
        var moment = timeline.At(time);
        var current = await images.GetAsync(moment.Step.Slide);
        SlideImage? outgoing = null;
        TransitionFrame frames;
        var local = moment.Local;
        if (Native.Contains(moment.Step.Transition.Key))
            frames = moment.Step.Transition.At(moment.MoveT);
        else
        {
            var t = Fallback.Duration <= TimeSpan.Zero ? 1 : Math.Clamp(local / Fallback.Duration, 0, 1);
            frames = Fallback.At(t);
            moment = moment with { MoveT = t };
        }
        var inMove = moment.Previous is not null && moment.MoveT < 1;
        if (inMove)
            outgoing = await images.GetAsync(moment.Previous!.Slide);

        SlideImage? cover = null;
        if (moment.TitleT is not null && timeline.Script.Title?.CoverPath is { } coverPath)
        {
            if (!_covers.TryGetValue(coverPath, out cover))
            {
                cover = await images.GetAsync(new Slide(coverPath, false));
                _covers[coverPath] = cover;
            }
        }

        using var ds = target.CreateDrawingSession();
        ds.Clear(Color.FromArgb(255, 0, 0, 0));
        if (inMove && moment.Step.Transition is LightTableTransition)
        {
            DrawLightTable(ds, moment.MoveT, frames, outgoing, current);
            outgoing = null;
            current = null;
        }
        if (outgoing is not null)
            DrawLayer(ds, outgoing, frames.Outgoing);
        if (current is not null)
            DrawLayer(ds, current, frames.Incoming);
        if (moment.TitleT is { } titleT && timeline.Script.Title is { } card)
            DrawTitle(ds, card, cover, titleT);
        // The end of the show fades to black, like the player's closing fade.
        var left = (timeline.Length - time).TotalSeconds;
        if (left < 1)
            ds.FillRectangle(0, 0, W, H, Color.FromArgb((byte)Math.Clamp(255 * (1 - left), 0, 255), 0, 0, 0));
    }

    private const float PrintBorder = 0.055f;

    /// <summary>The light table as the player draws it: a table behind two white-bordered prints that roll a little as they move.</summary>
    private void DrawLightTable(CanvasDrawingSession ds, double t, TransitionFrame frames, SlideImage? outgoing, SlideImage? incoming)
    {
        var (centre, edge) = tableColours?.Invoke() ?? (Color.FromArgb(255, 30, 70, 70), Color.FromArgb(255, 10, 30, 30));
        var tableAlpha = (float)(t < .18 ? t / .18 : t < .72 ? 1 : t < .99 ? 1 - (t - .72) / .27 : 0);
        if (tableAlpha > 0.002f)
        {
            using var table = new CanvasLinearGradientBrush(ds, [new CanvasGradientStop { Position = 0, Color = centre }, new CanvasGradientStop { Position = 1, Color = edge }])
            { StartPoint = new Vector2(W / 2, 0), EndPoint = new Vector2(W / 2, H), Opacity = tableAlpha };
            ds.FillRectangle(0, 0, W, H, table);
        }
        // Keyframes of the player's roll and border growth, eased smoothly between them.
        var rollOut = Key(t, (0, 0), (.32, -4), (.62, -7), (1, -7));
        var rollIn = Key(t, (0, 6), (.32, 6), (.62, 3), (1, 0));
        var growOut = Key(t, (0, 0), (.32, 1), (1, 1));
        var growIn = Key(t, (0, 1), (.62, 1), (1, 0));
        if (outgoing is not null)
            DrawLayer(ds, outgoing, frames.Outgoing, (float)rollOut, (float)growOut);
        if (incoming is not null)
            DrawLayer(ds, incoming, frames.Incoming, (float)rollIn, (float)growIn);
    }

    /// <summary>A value between keyframes (time, value), smooth in each stretch.</summary>
    private static double Key(double t, params (double At, double Value)[] keys)
    {
        for (var i = 1; i < keys.Length; i++)
        {
            if (t <= keys[i].At)
            {
                var local = (t - keys[i - 1].At) / Math.Max(1e-9, keys[i].At - keys[i - 1].At);
                return keys[i - 1].Value + (keys[i].Value - keys[i - 1].Value) * Smooth(0, 1, local);
            }
        }
        return keys[^1].Value;
    }

    private void DrawLayer(CanvasDrawingSession ds, SlideImage image, LayerFrame frame, float roll = 0, float border = 0)
    {
        if (frame.Opacity <= 0.002)
            return;
        var stored = image.Bitmap.SizeInPixels;
        var fit = Math.Min(W / image.Width, H / image.Height);
        // As the player moves a layer: scaled and rolled about the screen centre, then shifted.
        var place = Matrix3x2.CreateScale((float)frame.Scale, new Vector2(W / 2, H / 2))
                  * Matrix3x2.CreateRotation(roll * MathF.PI / 180, new Vector2(W / 2, H / 2))
                  * Matrix3x2.CreateTranslation((float)frame.OffsetX * W, (float)frame.OffsetY * H);
        if (border > 0.002f)
        {
            // The white print border: the photo's own size grown by the border width on every side (none at 0).
            var w = image.Width * fit;
            var h = image.Height * fit;
            var b = PrintBorder * Math.Min(w, h) * border;
            ds.Transform = place;
            ds.FillRectangle(W / 2 - w / 2 - b, H / 2 - h / 2 - b, w + 2 * b, h + 2 * b, Color.FromArgb((byte)Math.Clamp(255 * (frame.Opacity), 0, 255), 255, 255, 255));
        }
        ds.Transform = Matrix3x2.CreateTranslation(-stored.Width / 2f, -stored.Height / 2f)
                     * image.Upright
                     * Matrix3x2.CreateScale(fit)
                     * Matrix3x2.CreateTranslation(W / 2, H / 2)
                     * place;
        ds.DrawImage(image.Bitmap, new Rect(0, 0, stored.Width, stored.Height), new Rect(0, 0, stored.Width, stored.Height),
                     (float)Math.Clamp(frame.Opacity, 0, 1), CanvasImageInterpolation.HighQualityCubic);
        ds.Transform = Matrix3x2.Identity;
    }

    private void DrawTitle(CanvasDrawingSession ds, TitleCard card, SlideImage? cover, double t)
    {
        // As the player's card: the cover behind a dark gradient, the name and dates in the middle, the song at the bottom right.
        var alpha = (float)(1 - Smooth(0.9, 1, t)); // there from the first moment, gone as the photo takes over
        if (alpha <= 0.002f)
            return;
        var scale = H / 1080f;
        using var layer = ds.CreateLayer(alpha); // the whole card fades out over the picture under it
        ds.FillRectangle(0, 0, W, H, Color.FromArgb(255, 0, 0, 0));
        if (cover is not null)
        {
            var stored = cover.Bitmap.SizeInPixels;
            var fill = Math.Max(W / cover.Width, H / cover.Height); // UniformToFill
            ds.Transform = Matrix3x2.CreateTranslation(-stored.Width / 2f, -stored.Height / 2f) * cover.Upright
                         * Matrix3x2.CreateScale(fill) * Matrix3x2.CreateTranslation(W / 2, H / 2);
            ds.DrawImage(cover.Bitmap, new Rect(0, 0, stored.Width, stored.Height), new Rect(0, 0, stored.Width, stored.Height), 1f, CanvasImageInterpolation.HighQualityCubic);
            ds.Transform = Matrix3x2.Identity;
        }
        using (var gradient = new Microsoft.Graphics.Canvas.Brushes.CanvasLinearGradientBrush(ds,
            [new CanvasGradientStop { Position = 0, Color = Color.FromArgb(0x99, 0, 0, 0) },
             new CanvasGradientStop { Position = 0.5f, Color = Color.FromArgb(0x55, 0, 0, 0) },
             new CanvasGradientStop { Position = 1, Color = Color.FromArgb(0xCC, 0, 0, 0) }]) { StartPoint = new Vector2(W / 2, 0), EndPoint = new Vector2(W / 2, H) })
            ds.FillRectangle(0, 0, W, H, gradient);
        using var titleFormat = new CanvasTextFormat { FontSize = 56 * scale, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontFamily = "Segoe UI Variable Display", HorizontalAlignment = CanvasHorizontalAlignment.Center, VerticalAlignment = CanvasVerticalAlignment.Bottom, WordWrapping = CanvasWordWrapping.Wrap };
        using var datesFormat = new CanvasTextFormat { FontSize = 26 * scale, FontFamily = "Segoe UI Variable Display", HorizontalAlignment = CanvasHorizontalAlignment.Center, VerticalAlignment = CanvasVerticalAlignment.Top };
        var margin = 64 * scale;
        ds.DrawText(card.Title, new Rect(margin, 0, W - 2 * margin, H / 2 - 8 * scale), Color.FromArgb(255, 255, 255, 255), titleFormat);
        if (card.Dates is { } dates)
            ds.DrawText(dates, new Rect(margin, H / 2 + 8 * scale, W - 2 * margin, H / 4), Color.FromArgb(0xE6, 255, 255, 255), datesFormat);
        if (card.Song is { } song)
        {
            using var songFormat = new CanvasTextFormat { FontSize = 18 * scale, FontFamily = "Segoe UI Variable Text", HorizontalAlignment = CanvasHorizontalAlignment.Right, VerticalAlignment = CanvasVerticalAlignment.Bottom };
            ds.DrawText("♪ " + song, new Rect(margin, 0, W - 2 * margin + 16 * scale, H - 48 * scale), Color.FromArgb(0xCC, 255, 255, 255), songFormat);
        }
    }

    private static double Smooth(double a, double b, double x)
    {
        var t = Math.Clamp((x - a) / (b - a), 0, 1);
        return t * t * (3 - 2 * t);
    }

    public void Dispose() => _covers.Clear();
}
