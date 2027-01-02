using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using PhotoGallery.Core.Slideshow;
using PhotoGallery.Core.Video;
using Windows.Foundation;
using Windows.UI;

namespace PhotoGallery.App.Video;

/// <summary>The colours and language the drawn moves take from the app: the palette's table and line colours, and the dates' language.</summary>
public sealed record MoveStyle(Func<(Color Centre, Color Edge)> TableColours, Func<(Color Accent, Color Light)> LineColours, System.Globalization.CultureInfo Culture, Func<(Color Background, Color Accent)> FaceColours);

/// <summary>
/// Draws the frames of a video made from a recorded show (<see cref="ShowScript"/>) with Win2D: the slide on show, the
/// slide going out during a move, the opening title card and the fade to black at the end. This step draws the simple
/// moves (fade, cut, opening and closing fades) exactly as the player does, from the same <see cref="ISlideTransition"/>
/// frames; any other move (light table, washing line, trip, …) is shown as a plain fade until its own drawing is built
/// (steps 4 and 5).
/// </summary>
public sealed class ShowRenderer(ShowTimeline timeline, SlideImages images, VideoFormat format, MoveStyle? style = null, SlideImages? thumbs = null, Func<int, double, Task<CanvasBitmap?>>? pages = null) : IDisposable
{
    /// <summary>What a move without a drawing of its own is shown as.</summary>
    public static readonly ISlideTransition Fallback = new FadeTransition(SlideTransitions.FadeTime);

    /// <summary>Whether a move is drawn as the player draws it (else the video shows a plain fade for it).</summary>
    public static bool IsDrawn(string key, bool withPages = false) => Native.Contains(key) || (withPages && PageKeys.Contains(key));

    /// <summary>The moves that are web pages in the player: taken as pictures from <see cref="PageMoves"/>.</summary>
    public static readonly IReadOnlySet<string> PageKeys = new HashSet<string> { "travel", "trip-car", "trip-boat", "page-turn" };

    private int _lastStill = -1;

    /// <summary>Frames that were the same as the one before (a photo standing still) and were not drawn again.</summary>
    public int StillFrames { get; private set; }

    /// <summary>Whether a frame at <paramref name="time"/> looks exactly like the frame drawn before it (a photo at rest, nothing moving on it).</summary>
    public bool SameAsLast(TimeSpan time)
    {
        var moment = timeline.At(time);
        var same = _lastStill >= 0 && StillKey(moment) == _lastStill && IsStill(moment, time);
        if (same)
            StillFrames++;
        return same;
    }

    private bool IsStill(ShowMoment moment, TimeSpan time) =>
        moment.TitleT is null && moment.Flight is null && !moment.Step.Slide.IsVideo && (moment.Previous is null || moment.MoveT >= 1) && (timeline.Length - time).TotalSeconds >= 1
        && (moment.Step.Names is null || moment.Local.TotalSeconds < moment.Step.Names.RestAt)
        && CaptionPhase(moment) % 2 == 0; // a caption only changes the picture while it fades

    private static int CaptionPhase(ShowMoment moment) =>
        moment.Step.Caption is { } caption ? CaptionTiming.Phase(moment.Local.TotalSeconds - caption.RestAt, caption.HoldAtRest) : 0;

    /// <summary>The slide and the part of its caption's time: the same for frames that look the same.</summary>
    private static int StillKey(ShowMoment moment) => moment.Index * 8 + CaptionPhase(moment);

    private static readonly HashSet<string> Native = ["fade", "cut", "fade-in", "fade-out", "light-table", "washing-line", "face-to-face", "photo-pile"];

    private readonly Dictionary<string, SlideImage?> _covers = [];

    private float W => format.Width;
    private float H => format.Height;

    /// <summary>A photo, or the frame of a video clip at a moment (the clip's still if its frame can't be had).</summary>
    private async Task<SlideImage?> SlideAsync(Slide slide, double seconds, int slot)
        => slide.IsVideo ? await images.VideoFrameAsync(slide, seconds, slot) ?? await images.GetAsync(slide) : await images.GetAsync(slide);

    public async Task RenderAsync(int frame, TimeSpan time, CanvasRenderTarget target)
    {
        var moment = timeline.At(time);
        var still = IsStill(moment, time) ? StillKey(moment) : -1;
        _lastStill = -1;
        if (moment.Previous is not null && moment.Step.Transition is WashingLineTransition lineMove)
            await FitLineAsync(lineMove);
        if (moment.Previous is not null && moment.Step.Transition is FaceToFaceTransition faceMove)
            await FitFacesAsync(faceMove, moment);
        if (moment.Previous is not null && moment.Step.Transition is PhotoPileTransition pileMove)
            await FitPileAsync(pileMove, moment);
        var current = await SlideAsync(moment.Step.Slide, moment.Local.TotalSeconds, 0);
        SlideImage? outgoing = null;
        TransitionFrame frames;
        var local = moment.Local;
        if (Native.Contains(moment.Step.Transition.Key) || (pages is not null && PageKeys.Contains(moment.Step.Transition.Key)))
            frames = moment.Step.Transition.At(moment.MoveT);
        else
        {
            var t = Fallback.Duration <= TimeSpan.Zero ? 1 : Math.Clamp(local / Fallback.Duration, 0, 1);
            frames = Fallback.At(t);
            moment = moment with { MoveT = t };
        }
        var inMove = moment.Previous is not null && moment.MoveT < 1;
        if (inMove)
            outgoing = await SlideAsync(moment.Previous!.Slide, moment.Previous.Hold.TotalSeconds + moment.Local.TotalSeconds, 1);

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
        if (inMove && moment.Step.Transition is WashingLineTransition washing)
        {
            await DrawWashingLineAsync(ds, washing, moment.MoveT, frames, outgoing, current);
            outgoing = null;
            current = null;
        }
        if (inMove && moment.Step.Transition is FaceToFaceTransition faces)
        {
            await DrawFacesAsync(ds, faces, moment.MoveT, frames, outgoing, current);
            outgoing = null;
            current = null;
        }
        if (inMove && moment.Step.Transition is PhotoPileTransition pile)
        {
            await DrawPileAsync(ds, pile, moment.MoveT, outgoing, current);
            outgoing = null;
            current = null;
        }
        if (inMove && pages is not null && PageKeys.Contains(moment.Step.Transition.Key))
        {
            // The page of the move (page turn, flight, trip) as a whole picture; if it can't be had, the photos show as the move's frames give them.
            using var page = await pages(moment.Index, moment.MoveT);
            if (page is not null)
            {
                ds.DrawImage(page, new Rect(0, 0, W, H));
                outgoing = null;
                current = null;
            }
        }
        if (outgoing is not null)
            DrawLayer(ds, outgoing, frames.Outgoing);
        if (current is not null)
            DrawLayer(ds, current, frames.Incoming);
        if (moment.Flight is { } flight && pages is not null && timeline.Script.Departure is not null)
        {
            // The flight from home: the globe fades in over the first photo, the plane flies, the photo grows out of its pin
            // (the page draws all of it, as in the player). If the page can't be had the photo simply stays.
            using var page = await pages(PageMoves.DepartureIndex, flight.T);
            if (page is not null)
                ds.DrawImage(page, new Rect(0, 0, W, H), page.Bounds, (float)Math.Clamp(flight.Fade, 0, 1));
        }
        if (moment.TitleT is { } titleT && timeline.Script.Title is { } card)
            DrawTitle(ds, card, cover, titleT);
        if (moment.Step.Names is { } names && moment.TitleT is null)
            DrawNames(ds, names, local.TotalSeconds, style?.FaceColours().Accent ?? Color.FromArgb(255, 255, 122, 61));
        if (moment.Step.Caption is { } caption && moment.TitleT is null)
            DrawCaption(ds, caption, local.TotalSeconds);
        // The end of the show fades to black, like the player's closing fade.
        var left = (timeline.Length - time).TotalSeconds;
        if (left < 1)
            ds.FillRectangle(0, 0, W, H, Color.FromArgb((byte)Math.Clamp(255 * (1 - left), 0, 255), 0, 0, 0));
        _lastStill = still;
    }


    private readonly HashSet<WashingLineTransition> _fitted = [];

    /// <summary>Tells a washing line the real shapes of its prints (the live show did that for its own window; the video has its own screen).</summary>
    private async Task FitLineAsync(WashingLineTransition line)
    {
        if (!_fitted.Add(line))
            return;
        var aspects = new List<double>();
        foreach (var print in line.Prints)
        {
            var image = thumbs is null ? null : await thumbs.GetAsync(print);
            aspects.Add(image is { Height: > 0 } ? image.Width / image.Height : 1.5);
        }
        line.Fit(aspects, W / H);
    }

    private async Task DrawWashingLineAsync(CanvasDrawingSession ds, WashingLineTransition line, double t, TransitionFrame frames, SlideImage? outgoing, SlideImage? incoming)
    {
        var props = (float)WashingLineTransition.Props(t);
        var (centre, edge) = style?.TableColours() ?? (Color.FromArgb(255, 30, 70, 70), Color.FromArgb(255, 10, 30, 30));
        var (accent, light) = style?.LineColours() ?? (Color.FromArgb(255, 255, 122, 61), Color.FromArgb(255, 255, 244, 230));
        if (props > 0.002f)
        {
            using var table = new CanvasLinearGradientBrush(ds, [new CanvasGradientStop { Position = 0, Color = centre }, new CanvasGradientStop { Position = 1, Color = edge }])
            { StartPoint = new Vector2(W / 2, 0), EndPoint = new Vector2(W / 2, H), Opacity = props };
            ds.FillRectangle(0, 0, W, H, table);
        }
        // The two photo layers are the main prints, swung about their own centre; the border grows with the props.
        var grow = props;
        if (outgoing is not null)
            DrawLayer(ds, outgoing, frames.Outgoing, (float)(line.Angle(line.From, t) * 180 / Math.PI), grow);
        if (incoming is not null)
            DrawLayer(ds, incoming, frames.Incoming, (float)(line.Angle(line.To, t) * 180 / Math.PI), grow);
        if (props <= 0.002f)
            return;

        // The world: the line, the pegs, the dates and the other prints, in screen heights, moved by the camera.
        var cam = line.Camera(t);
        var u = H;
        var world = Matrix3x2.CreateScale((float)cam.Zoom) * Matrix3x2.CreateTranslation((float)(W / 2 - cam.Zoom * cam.X * u), (float)(H / 2 - cam.Zoom * cam.Y * u));
        using var layer = ds.CreateLayer(props);
        ds.Transform = world;
        var points = line.LinePoints();
        using (var path = new CanvasPathBuilder(ds))
        {
            path.BeginFigure((float)(points[0].X * u), (float)(points[0].Y * u));
            for (var k = 1; k < points.Count; k++)
            {
                var from = new Vector2((float)(points[k - 1].X * u), (float)(points[k - 1].Y * u));
                var to = new Vector2((float)(points[k].X * u), (float)(points[k].Y * u));
                if (k % 2 == 1)
                {
                    // the line sags between two prints: a quadratic curve, written as the equal cubic one
                    var q = new Vector2((from.X + to.X) / 2, (from.Y + to.Y) / 2 + (float)(2 * WashingLineTransition.Sag * u));
                    path.AddCubicBezier(from + 2f / 3f * (q - from), to + 2f / 3f * (q - to), to);
                }
                else
                    path.AddLine(to);
            }
            path.EndFigure(CanvasFigureLoop.Open);
            using var geometry = CanvasGeometry.CreatePath(path);
            ds.DrawGeometry(geometry, Color.FromArgb(190, 255, 255, 255), Math.Max(2f, (float)(u * 0.0035)), new CanvasStrokeStyle { LineJoin = CanvasLineJoin.Round });
        }

        var card = Color.FromArgb(255, 0xFB, 0xFA, 0xF6);
        var band = Color.FromArgb(255, 0xD9, 0xDD, 0xE0);
        for (var i = 0; i < line.Prints.Count; i++)
        {
            var print = line.Layout[i];
            var main = i == line.From || i == line.To;
            var half = (float)(print.HalfWidth * u);
            ds.Transform = Matrix3x2.CreateRotation((float)line.Angle(i, t)) * Matrix3x2.CreateTranslation((float)(print.X * u), 0) * world;
            if (!main)
            {
                ds.FillRectangle(-half, 0, 2 * half, (float)(print.Height * u), card);
                var picture = thumbs is null ? null : await thumbs.GetAsync(line.Prints[i]);
                var pw = (float)(print.Aspect * u);
                var top = (float)(print.Border * u);
                if (picture is not null)
                {
                    var stored = picture.Bitmap.SizeInPixels;
                    ds.Transform = Matrix3x2.CreateTranslation(-stored.Width / 2f, -stored.Height / 2f) * picture.Upright
                                 * Matrix3x2.CreateScale(pw / picture.Width, (float)u / picture.Height)
                                 * Matrix3x2.CreateTranslation(0, top + (float)u / 2)
                                 * Matrix3x2.CreateRotation((float)line.Angle(i, t)) * Matrix3x2.CreateTranslation((float)(print.X * u), 0) * world;
                    ds.DrawImage(picture.Bitmap, new Rect(0, 0, stored.Width, stored.Height), new Rect(0, 0, stored.Width, stored.Height), 1f, CanvasImageInterpolation.Linear);
                    ds.Transform = Matrix3x2.CreateRotation((float)line.Angle(i, t)) * Matrix3x2.CreateTranslation((float)(print.X * u), 0) * world;
                }
                else
                    ds.FillRectangle(-pw / 2, top, pw, (float)u, Color.FromArgb(255, 70, 70, 76));
            }
            var pegHeight = (float)(0.11 * u);
            var pegWidth = pegHeight * 0.32f;
            foreach (var side in new[] { -1, 1 })
            {
                var x = (float)(side * half * WashingLineTransition.PegPosition);
                ds.FillRoundedRectangle(x - pegWidth / 2, -pegHeight * 0.4f, pegWidth, pegHeight, pegWidth * 0.3f, pegWidth * 0.3f, accent);
                ds.FillRectangle(x - pegWidth * 0.62f, -pegHeight * 0.12f, pegWidth * 1.24f, pegHeight * 0.09f, band);
            }
            if (line.Prints[i].Taken is { } taken)
            {
                using var labelFormat = new CanvasTextFormat { FontSize = (float)(0.07 * u), FontFamily = "Ink Free", HorizontalAlignment = CanvasHorizontalAlignment.Center };
                var label = line.LabelOf(taken, style?.Culture ?? System.Globalization.CultureInfo.CurrentCulture);
                ds.DrawText(line.PlaceOf(i) is { } place ? label + "\n" + place : label,
                            new Rect(-half, (print.Height + 0.02) * u, 2 * half, 0.24 * u), light, labelFormat);
            }
        }
        ds.Transform = Matrix3x2.Identity;
    }


    private readonly HashSet<FaceToFaceTransition> _fittedFaces = [];

    private async Task FitFacesAsync(FaceToFaceTransition move, ShowMoment moment)
    {
        if (!_fittedFaces.Add(move))
            return;
        var a = await images.GetAsync(moment.Previous!.Slide);
        var b = await images.GetAsync(moment.Step.Slide);
        move.Fit(a is { Height: > 0 } ? a.Width / a.Height : 1.5, b is { Height: > 0 } ? b.Width / b.Height : 1.5, W / H);
    }

    /// <summary>A ring drawn clockwise from the top, <paramref name="share"/> of the way round.</summary>
    private static void DrawRing(CanvasDrawingSession ds, Vector2 centre, float radius, double share, Color colour, float thickness)
    {
        if (share <= 0.002 || radius <= 0)
            return;
        var style = new CanvasStrokeStyle { StartCap = CanvasCapStyle.Round, EndCap = CanvasCapStyle.Round };
        if (share >= 0.998)
        {
            ds.DrawCircle(centre, radius, colour, thickness);
            return;
        }
        var steps = Math.Max(8, (int)(96 * share));
        using var path = new CanvasPathBuilder(ds);
        for (var i = 0; i <= steps; i++)
        {
            var angle = -Math.PI / 2 + 2 * Math.PI * share * i / steps;
            var point = new Vector2(centre.X + radius * (float)Math.Cos(angle), centre.Y + radius * (float)Math.Sin(angle));
            if (i == 0)
                path.BeginFigure(point);
            else
                path.AddLine(point);
        }
        path.EndFigure(CanvasFigureLoop.Open);
        using var geometry = CanvasGeometry.CreatePath(path);
        ds.DrawGeometry(geometry, colour, thickness, style);
    }

    private static Color WithAlpha(Color colour, double alpha) => Color.FromArgb((byte)Math.Clamp(colour.A * alpha, 0, 255), colour.R, colour.G, colour.B);

    /// <summary>Face to face as the player draws it: each photo cut to a circle, floating faces around, rings and the line between the two faces.</summary>
    private async Task DrawFacesAsync(CanvasDrawingSession ds, FaceToFaceTransition move, double t, TransitionFrame frames, SlideImage? outgoing, SlideImage? incoming)
    {
        var (background, accent) = style?.FaceColours() ?? (Color.FromArgb(255, 32, 32, 32), Color.FromArgb(255, 255, 122, 61));
        var u = H;
        var cam = move.Camera(t);
        var zoom = (float)cam.Zoom;
        // World (screen heights, on the first photo as it rests) to the screen.
        Vector2 Screen((double X, double Y) p) => new((float)((p.X - cam.X) * cam.Zoom * u + W / 2), (float)((p.Y - cam.Y) * cam.Zoom * u + H / 2));
        var back = FaceToFaceTransition.Background(t);
        if (back > 0.002)
            ds.FillRectangle(0, 0, W, H, WithAlpha(background, back));
        // The links first, so that both photos, every face and every ring lie on top of them; in the world, moved by the camera.
        var world = Matrix3x2.CreateScale(zoom) * Matrix3x2.CreateTranslation((float)(W / 2 - cam.Zoom * cam.X * u), (float)(H / 2 - cam.Zoom * cam.Y * u));
        ds.Transform = world;
        var places = new List<(double X, double Y)> { move.FaceAPosition, move.FaceBPosition };
        for (var i = 0; i < move.Others.Count; i++)
        {
            var place = move.OtherPlace(i);
            places.Add((place.X, place.Y));
        }
        double Presence(int node) => node < 2 ? 1 : FaceToFaceTransition.Appear(node - 2, t);
        var gone = FaceToFaceTransition.Gone(t);
        foreach (var (a, b) in move.Links)
        {
            var alpha = 0.55 * gone * Math.Min(Presence(a), Presence(b));
            if (alpha > 0.002)
                ds.DrawLine((float)(places[a].X * u), (float)(places[a].Y * u), (float)(places[b].X * u), (float)(places[b].Y * u), WithAlpha(Color.FromArgb(255, 255, 255, 255), alpha), 2.5f);
        }
        ds.Transform = Matrix3x2.Identity;

        if (outgoing is not null)
        {
            using var cut = CanvasGeometry.CreateCircle(ds, Screen(move.FaceAPosition), (float)(move.CutRadiusA(t) * cam.Zoom * u));
            using var layer = ds.CreateLayer(1f, cut);
            DrawLayer(ds, outgoing, frames.Outgoing);
        }
        if (incoming is not null)
        {
            using var cut = CanvasGeometry.CreateCircle(ds, Screen(move.FaceBPosition), (float)(move.CutRadiusB(t) * cam.Zoom * u));
            using var layer = ds.CreateLayer(1f, cut);
            DrawLayer(ds, incoming, frames.Incoming);
        }

        // Then the other faces, the rings and the line, in the world again.
        ds.Transform = world;
        for (var i = 0; i < move.Others.Count; i++)
        {
            var appear = FaceToFaceTransition.Appear(i, t);
            var alpha = appear * gone;
            if (alpha <= 0.002)
                continue;
            var place = move.OtherPlace(i);
            var scale = (float)(0.6 + 0.4 * appear);
            var centre = new Vector2((float)(place.X * u), (float)(place.Y * u));
            var radius = (float)(place.Radius * u) * scale;
            ds.FillCircle(centre, radius + 2.5f * scale, WithAlpha(Color.FromArgb(217, 255, 255, 255), alpha));
            var crop = thumbs is null ? null : await thumbs.GetAsync(new Slide(move.Others[i].Path, false));
            if (crop is null)
            {
                ds.FillCircle(centre, radius, WithAlpha(Color.FromArgb(255, 90, 96, 110), alpha));
                continue;
            }
            // A square around the face, the way the player cuts it, laid on the disc.
            var box = move.Others[i].Box;
            var side = Math.Clamp(Math.Max(box.Width * crop.Width, box.Height * crop.Height) * 1.6, 8, Math.Min(crop.Width, crop.Height));
            var x0 = Math.Clamp(box.CenterX * crop.Width - side / 2, 0, crop.Width - side);
            var y0 = Math.Clamp(box.CenterY * crop.Height - side / 2, 0, crop.Height - side);
            var stored = crop.Bitmap.SizeInPixels;
            using var disc = CanvasGeometry.CreateCircle(ds, centre, radius);
            using var layer = ds.CreateLayer((float)alpha, disc);
            ds.Transform = Matrix3x2.CreateTranslation(-stored.Width / 2f, -stored.Height / 2f) * crop.Upright
                         * Matrix3x2.CreateTranslation(crop.Width / 2f, crop.Height / 2f)
                         * Matrix3x2.CreateTranslation(-(float)(x0 + side / 2), -(float)(y0 + side / 2))
                         * Matrix3x2.CreateScale(2 * radius / (float)side)
                         * Matrix3x2.CreateTranslation(centre.X, centre.Y) * world;
            ds.DrawImage(crop.Bitmap, new Rect(0, 0, stored.Width, stored.Height), new Rect(0, 0, stored.Width, stored.Height), 1f, CanvasImageInterpolation.Linear);
            ds.Transform = world;
        }

        var px = (float)(u / 900.0); // line widths follow the screen's size
        var ringR = (float)(move.RingRadius * u);
        var a0 = new Vector2((float)(move.FaceAPosition.X * u), (float)(move.FaceAPosition.Y * u));
        var b0 = new Vector2((float)(move.FaceBPosition.X * u), (float)(move.FaceBPosition.Y * u));
        var photoA = FaceToFaceTransition.PhotoAAlpha(t);
        DrawRing(ds, a0, ringR + 7 * px, FaceToFaceTransition.RingA(t), WithAlpha(Color.FromArgb(230, 255, 255, 255), photoA), 1.6f * px);
        DrawRing(ds, a0, ringR, FaceToFaceTransition.RingA(t), WithAlpha(accent, photoA), 4.5f * px);
        var ringB = FaceToFaceTransition.ShowB(t) * FaceToFaceTransition.RingBAlpha(t);
        var radiusB = (float)(move.CutRadiusB(t) * u);
        DrawRing(ds, b0, radiusB, 1, WithAlpha(Color.FromArgb(217, 255, 255, 255), ringB), 2.5f * px);
        DrawRing(ds, b0, radiusB, FaceToFaceTransition.RingBLit(t), WithAlpha(accent, ringB), 4.5f * px);
        // The names under the rings (the ones the live show gave the move), in the world so the camera carries them.
        if (timeline.Script.FaceNames)
        {
            if (move.NameA is { } nameA && FaceToFaceTransition.NameAAlpha(t) > 0.002)
                DrawNamePill(ds, nameA, (float)(move.NameAnchor(false).X * u), (float)(move.NameAnchor(false).Y * u), (float)(move.NameFontSize * u), FaceToFaceTransition.NameAAlpha(t));
            if (move.NameB is { } nameB && FaceToFaceTransition.NameBAlpha(t) > 0.002)
                DrawNamePill(ds, nameB, (float)(move.NameAnchor(true).X * u), (float)(move.NameAnchor(true).Y * u), (float)(move.NameFontSize * u), FaceToFaceTransition.NameBAlpha(t));
        }
        // The accent line shoots from the first face to the second, a bright head at its tip.
        var lineAlpha = FaceToFaceTransition.LineAlpha(t);
        var progress = FaceToFaceTransition.LineProgress(t);
        var dir = b0 - a0;
        var length = dir.Length();
        if (length > 1 && lineAlpha > 0.002 && progress > 0)
        {
            var gap = ringR + 7 * px;
            var unit = dir / length;
            var s0 = a0 + unit * gap;
            var s1 = b0 - unit * gap;
            var tip = s0 + (s1 - s0) * (float)progress;
            ds.DrawLine(s0, tip, WithAlpha(accent, lineAlpha), 4 * px, new CanvasStrokeStyle { StartCap = CanvasCapStyle.Round, EndCap = CanvasCapStyle.Round });
            if (progress < 1)
                ds.FillCircle(tip, 6 * px, WithAlpha(Color.FromArgb(255, 255, 255, 255), lineAlpha));
        }
        ds.Transform = Matrix3x2.Identity;
    }


    private readonly HashSet<PhotoPileTransition> _fittedPiles = [];

    private async Task FitPileAsync(PhotoPileTransition pile, ShowMoment moment)
    {
        if (!_fittedPiles.Add(pile))
            return;
        var aspects = new double[pile.Count];
        for (var m = 0; m < aspects.Length; m++)
        {
            SlideImage? image = null;
            if (m == 0)
                image = await images.GetAsync(moment.Previous!.Slide);
            else if (m == pile.Picked)
                image = await images.GetAsync(moment.Step.Slide);
            else if (pile.Prints[m] is { } print && thumbs is not null)
                image = await thumbs.GetAsync(print);
            aspects[m] = image is { Height: > 0 } ? image.Width / image.Height : 1.5;
        }
        pile.Fit(aspects, W / H);
    }

    /// <summary>One flat picture of a print drawn into a command list at the size it has at rest (origin top left).</summary>
    private static CanvasCommandList Flat(CanvasDrawingSession ds, float width, float height, Action<CanvasDrawingSession> draw)
    {
        var list = new CanvasCommandList(ds);
        using (var inner = list.CreateDrawingSession())
            draw(inner);
        return list;
    }

    private static void DrawPhotoInto(CanvasDrawingSession ds, SlideImage? image, float x, float y, float width, float height)
    {
        if (image is null)
        {
            ds.FillRectangle(x, y, width, height, Color.FromArgb(255, 70, 70, 76));
            return;
        }
        var stored = image.Bitmap.SizeInPixels;
        ds.Transform = Matrix3x2.CreateTranslation(-stored.Width / 2f, -stored.Height / 2f) * image.Upright
                     * Matrix3x2.CreateScale(width / image.Width, height / image.Height)
                     * Matrix3x2.CreateTranslation(x + width / 2, y + height / 2);
        ds.DrawImage(image.Bitmap, new Rect(0, 0, stored.Width, stored.Height), new Rect(0, 0, stored.Width, stored.Height), 1f, CanvasImageInterpolation.HighQualityCubic);
        ds.Transform = Matrix3x2.Identity;
    }

    private static void DrawFlat(CanvasDrawingSession ds, CanvasCommandList content, Matrix4x4 matrix)
    {
        using var effect = new Transform3DEffect { Source = content, TransformMatrix = matrix, InterpolationMode = CanvasImageInterpolation.Linear };
        ds.DrawImage(effect);
    }

    /// <summary>The photo pile as the player draws it: a loose pile of prints on the table seen in perspective, the next photo pulled out and risen to fill the screen.</summary>
    private async Task DrawPileAsync(CanvasDrawingSession ds, PhotoPileTransition pile, double t, SlideImage? outgoing, SlideImage? incoming)
    {
        var u = H;
        var props = (float)PhotoPileTransition.Props(t);
        var (centre, edge) = style?.TableColours() ?? (Color.FromArgb(255, 30, 70, 70), Color.FromArgb(255, 10, 30, 30));
        if (props > 0.002f)
        {
            using var table = new CanvasLinearGradientBrush(ds, [new CanvasGradientStop { Position = 0, Color = centre }, new CanvasGradientStop { Position = 1, Color = edge }])
            { StartPoint = new Vector2(W / 2, 0), EndPoint = new Vector2(W / 2, H), Opacity = props };
            ds.FillRectangle(0, 0, W, H, table);
            // The soft shadow under the pile.
            var sw = (float)(PhotoPileTransition.ShadowWidth * u);
            var sh = (float)(PhotoPileTransition.ShadowHeight * u);
            using var shadowBrush = new CanvasRadialGradientBrush(ds, [new CanvasGradientStop { Position = 0, Color = Color.FromArgb(140, 0, 0, 0) }, new CanvasGradientStop { Position = 1, Color = Color.FromArgb(0, 0, 0, 0) }])
            { Center = new Vector2(sw / 2, sh / 2), RadiusX = sw / 2, RadiusY = sh / 2 };
            using var shadow = Flat(ds, sw, sh, d => d.FillRectangle(0, 0, sw, sh, shadowBrush));
            var shadowFit = Matrix4x4.CreateTranslation(-sw / 2, -sh / 2, 0) * Matrix4x4.CreateScale(1f / (float)u, 1f / (float)u, 1);
            using var layer = ds.CreateLayer(props);
            DrawFlat(ds, shadow, shadowFit * pile.ShadowToScreen(t) * Matrix4x4.CreateScale((float)u, (float)u, 1));
        }

        async Task PrintAsync(int m, bool main)
        {
            var aspect = pile.Aspect(m);
            var border = pile.Border(m);
            var w = (float)((aspect + 2 * border) * u);
            var h = (float)((1 + 2 * border) * u);
            var fit = Matrix4x4.CreateTranslation(-w / 2, -h / 2, 0) * Matrix4x4.CreateScale(1f / (float)u, 1f / (float)u, 1);
            var matrix = fit * pile.PrintToScreen(m, t) * Matrix4x4.CreateScale((float)u, (float)u, 1);
            SlideImage? photo = m == 0 ? outgoing : m == pile.Picked ? incoming
                : pile.Prints[m] is { } slide && thumbs is not null ? await thumbs.GetAsync(slide) : null;
            var blank = m != 0 && m != pile.Picked && pile.Prints[m] is null;
            using var card = Flat(ds, w, h, d => d.FillRectangle(0, 0, w, h, Color.FromArgb(255, 0xFB, 0xFA, 0xF6)));
            using var picture = Flat(ds, w, h, d => DrawPhotoInto(d, blank ? null : photo, (float)(border * u), (float)(border * u), (float)(aspect * u), (float)u));
            if (main)
            {
                // A photo layer: its white border comes and goes with the props, the photo has its own opacity.
                using (var l1 = ds.CreateLayer(props))
                    DrawFlat(ds, card, matrix);
                using (var l2 = ds.CreateLayer((float)(m == 0 ? pile.PhotoOpacity(0, t) : 1)))
                    DrawFlat(ds, picture, matrix);
                return;
            }
            // A print of the pile: card, picture and a dark veil for how deep it lies, faded together.
            using var whole = ds.CreateLayer(m == pile.Picked ? (float)pile.PhotoOpacity(m, t) : props);
            DrawFlat(ds, card, matrix);
            DrawFlat(ds, picture, matrix);
            var veil = (float)(1 - pile.Shade(m, t));
            if (veil > 0.002f)
            {
                using var dark = Flat(ds, w, h, d => d.FillRectangle(0, 0, w, h, Color.FromArgb(255, 0, 0, 0)));
                using var shade = ds.CreateLayer(veil);
                DrawFlat(ds, dark, matrix);
            }
        }

        var swapped = t >= PhotoPileTransition.SwapTime;
        if (props > 0.002f)
        {
            for (var m = pile.Count - 1; m >= 1; m--)
                if (!(m == pile.Picked && swapped))
                    await PrintAsync(m, false);
        }
        await PrintAsync(0, true);
        if (swapped)
            await PrintAsync(pile.Picked, true);
    }


    /// <summary>The caption at the bottom left, as the player shows it: the place, person or trip and, smaller, when.</summary>
    private void DrawCaption(CanvasDrawingSession ds, StepCaption caption, double seconds)
    {
        var alpha = CaptionTiming.Alpha(seconds - caption.RestAt, caption.HoldAtRest);
        if (alpha <= 0.002)
            return;
        var px = (float)(Math.Min(W, H) / 1080.0);
        var room = (float)(W - 2 * 62 * px);
        using var titleFormat = new CanvasTextFormat { FontSize = 24 * px, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontFamily = "Segoe UI Variable Text", WordWrapping = CanvasWordWrapping.NoWrap, TrimmingGranularity = CanvasTextTrimmingGranularity.Character };
        using var detailFormat = new CanvasTextFormat { FontSize = 16 * px, FontFamily = "Segoe UI Variable Text", WordWrapping = CanvasWordWrapping.NoWrap, TrimmingGranularity = CanvasTextTrimmingGranularity.Character };
        using var title = new CanvasTextLayout(ds, caption.Text.Title, titleFormat, Math.Min(800 * px, room), 100 * px);
        using var detail = new CanvasTextLayout(ds, caption.Text.Detail ?? "", detailFormat, Math.Min(800 * px, room), 100 * px);
        var titleHeight = (float)title.LayoutBounds.Height;
        var detailHeight = caption.Text.Detail is null ? 0 : (float)detail.LayoutBounds.Height + px;
        var width = (float)Math.Max(title.LayoutBounds.Width, caption.Text.Detail is null ? 0 : detail.LayoutBounds.Width) + 28 * px;
        var height = titleHeight + detailHeight + 18 * px;
        var left = 48 * px;
        var top = (float)H - 48 * px - height;
        ds.FillRoundedRectangle(left, top, width, height, 8 * px, 8 * px, WithAlpha(Color.FromArgb(0x99, 0, 0, 0), alpha));
        ds.DrawTextLayout(title, left + 14 * px, top + 8 * px, WithAlpha(Color.FromArgb(255, 255, 255, 255), alpha));
        if (caption.Text.Detail is not null)
            ds.DrawTextLayout(detail, left + 14 * px, top + 8 * px + titleHeight + px, WithAlpha(Color.FromArgb(0xCC, 255, 255, 255), alpha));
    }

    /// <summary>The names on the faces of a photo: a ring drawn round each face, then its name on a dark pill beside it.</summary>
    private void DrawNames(CanvasDrawingSession ds, StepNames names, double seconds, Color accent)
    {
        var t = seconds - names.RestAt;
        if (t < 0)
            return;
        var px = (float)(H / 900.0);
        foreach (var label in names.Labels)
        {
            var state = NameLabelLayout.At(label, t, names.HoldAtRest);
            if (!state.IsVisible)
                continue;
            var centre = new Vector2((float)(label.X * H), (float)(label.Y * H));
            var radius = (float)(label.Radius * H);
            if (state.RingAlpha > 0.002 && state.RingProgress > 0.002)
            {
                DrawRing(ds, centre, radius + 3 * px, state.RingProgress, WithAlpha(Color.FromArgb(120, 0, 0, 0), state.RingAlpha), 11 * px);
                DrawRing(ds, centre, radius + 7 * px, state.RingProgress, WithAlpha(Color.FromArgb(230, 255, 255, 255), state.RingAlpha), 1.6f * px);
                DrawRing(ds, centre, radius, state.RingProgress, WithAlpha(accent, state.RingAlpha), 4.5f * px);
            }
            if (state.NameAlpha <= 0.002)
                continue;
            var fontSize = (float)Math.Max(14, label.FontSize * H);
            using var textFormat = new CanvasTextFormat { FontSize = fontSize, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontFamily = "Segoe UI Variable Text", WordWrapping = CanvasWordWrapping.NoWrap, TrimmingGranularity = CanvasTextTrimmingGranularity.Character };
            using var layout = new CanvasTextLayout(ds, label.Name, textFormat, (float)Math.Max(120, 0.9 * W), H);
            var padX = fontSize * 0.55f;
            var padTop = fontSize * 0.15f;
            var padBottom = fontSize * 0.2f;
            var textBounds = layout.LayoutBounds;
            var width = (float)textBounds.Width + 2 * padX;
            var height = (float)textBounds.Height + padTop + padBottom;
            var ax = (float)(label.AnchorX * H);
            var ay = (float)(label.AnchorY * H);
            var (left, top) = label.Side switch
            {
                NameSide.Right => (ax, ay - height / 2),
                NameSide.Left => (ax - width, ay - height / 2),
                NameSide.Below => (ax - width / 2, ay),
                _ => (ax - width / 2, ay - height),
            };
            left = Math.Clamp(left, 0, Math.Max(0, W - width));
            top = Math.Clamp(top, 0, Math.Max(0, H - height));
            var slide = (float)(state.NameSlide * H);
            var (dx, dy) = label.Side switch
            {
                NameSide.Right => (slide, 0f),
                NameSide.Left => (-slide, 0f),
                NameSide.Below => (0f, slide),
                _ => (0f, -slide),
            };
            left += dx;
            top += dy;
            ds.FillRoundedRectangle(left, top, width, height, fontSize * 0.6f, fontSize * 0.6f, WithAlpha(Color.FromArgb(150, 0, 0, 0), state.NameAlpha));
            ds.DrawTextLayout(layout, left + padX, top + padTop, WithAlpha(Color.FromArgb(255, 255, 255, 255), state.NameAlpha));
        }
    }

    /// <summary>A name on a dark pill, its top edge middle at the anchor (like the names beside faces).</summary>
    private static void DrawNamePill(CanvasDrawingSession ds, string name, float anchorX, float anchorY, float size, double alpha)
    {
        var fontSize = Math.Max(10f, size);
        using var textFormat = new CanvasTextFormat { FontSize = fontSize, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontFamily = "Segoe UI Variable Text", WordWrapping = CanvasWordWrapping.NoWrap };
        using var layout = new CanvasTextLayout(ds, name, textFormat, 4000, fontSize * 3);
        var padX = fontSize * 0.55f;
        var padTop = fontSize * 0.15f;
        var padBottom = fontSize * 0.2f;
        var width = (float)layout.LayoutBounds.Width + 2 * padX;
        var height = (float)layout.LayoutBounds.Height + padTop + padBottom;
        var left = anchorX - width / 2;
        ds.FillRoundedRectangle(left, anchorY, width, height, fontSize * 0.6f, fontSize * 0.6f, WithAlpha(Color.FromArgb(150, 0, 0, 0), alpha));
        ds.DrawTextLayout(layout, left + padX, anchorY + padTop, WithAlpha(Color.FromArgb(255, 255, 255, 255), alpha));
    }

    private const float PrintBorder = 0.055f;

    /// <summary>The light table as the player draws it: a table behind two white-bordered prints that roll a little as they move.</summary>
    private void DrawLightTable(CanvasDrawingSession ds, double t, TransitionFrame frames, SlideImage? outgoing, SlideImage? incoming)
    {
        var (centre, edge) = style?.TableColours() ?? (Color.FromArgb(255, 30, 70, 70), Color.FromArgb(255, 10, 30, 30));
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
