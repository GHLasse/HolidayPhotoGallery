using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using PhotoGallery.Core.Slideshow;
using PhotoGallery.Core.Video;
using Windows.UI;

namespace PhotoGallery.App.Controls;

// The names on faces (Settings › Slideshow › "Show names of people"): once a photo is at rest, a ring is drawn round the
// face of a person who hasn't been named yet in this show, clockwise from 12 o'clock, and the full name fades in beside it.
// Core's NameIntros plans over the whole show who is named on which photo; NameLabelLayout says where each name goes and
// how far its drawing has come at every moment (a video made from the show draws from the same functions). The ring is the
// one of the face to face move: the palette's accent with a white edge, here with a dark band under it and a dark pill
// behind the name, so both stay readable on any photo.
public sealed partial class SlideshowPlayer
{
    /// <summary>Whether the show names people on their faces (Settings › Slideshow); set before <see cref="Play"/>.</summary>
    public bool ShowNames { get; set; } = true;

    private IReadOnlyDictionary<int, IReadOnlyList<SlideFace>>? _namePlan;
    private readonly HashSet<string> _namedPeople = new(StringComparer.CurrentCultureIgnoreCase);
    private int _namesVersion;

    /// <summary>Samples of the name animation: this far apart (seconds) while the drawing changes.</summary>
    private const double NameSampleStep = 0.05;

    private void ResetNames()
    {
        _namePlan = null;
        _namedPeople.Clear();
        ClearNames();
    }

    /// <summary>Removes the names on show (the photo changes, or the show ends).</summary>
    private void ClearNames()
    {
        _namesVersion++;
        if (NameWorld.Children.Count == 0 && NameWorld.Opacity == 0)
            return;
        foreach (var child in NameWorld.Children.ToList())
        {
            foreach (var running in _running.Where(r => ReferenceEquals(r.Element, child)).ToList())
            {
                try
                {
                    child.StopAnimation(running.Animation);
                }
                catch (Exception ex)
                {
                    App.Trace($"slideshow names stop animation: {ex.Message}");
                }
                _running.Remove(running);
            }
        }
        NameWorld.Children.Clear();
        NameWorld.Opacity = 0;
        try
        {
            ElementCompositionPreview.SetElementChildVisual(NameWorld, null);
        }
        catch (Exception ex)
        {
            App.Trace($"slideshow names clear: {ex.Message}");
        }
    }

    /// <summary>Waits until the slide is at rest: its move over, loaded, the title card and the flight from home gone. False when another slide came meanwhile.</summary>
    private async Task<bool> AtRestAsync(int version)
    {
        for (var waited = 0; (_finishTransition is not null || _titleLeft > TimeSpan.Zero || _departing || _loading) && waited < 500; waited++)
        {
            await Task.Delay(50);
            if (version != _version || _session is null)
                return false;
        }
        return version == _version && _session is not null;
    }

    /// <summary>
    /// Waits until the photo is at rest (its move over, the title card gone), then draws the names planned for it. Nothing
    /// is drawn when the photo is about to change, when it stayed shorter than names need, or after a step to another photo.
    /// </summary>
    private async Task BeginNamesAsync(ISlideTransition transition, int version)
    {
        try
        {
            if (!ShowNames || _session is null || version != _version)
                return;
            if (!await AtRestAsync(version))
                return;
            if (version != _version || _session is not { } session || session.IsFinished || session.Current.IsVideo)
                return;
            var width = Stage.ActualWidth;
            var height = Stage.ActualHeight;
            if (width < 64 || height < 64)
                return;
            var screenAspect = width / height;
            var intro = StoryFaceOf(session, transition, screenAspect);
            var faces = NamedFacesOf(session, screenAspect, intro);
            if (faces.Count == 0)
                return;
            // what is really left: the beat the photo changes on decides, not the planned time
            var hold = session.RemainingSeconds();
            if (hold < NameIntros.MinReadSeconds)
                return;
            var slide = session.Current;
            var front = _front;
            var aspect = slide.Aspect is > 0 ? slide.Aspect.Value : front is not null ? AspectOf(front) : NameIntros.DefaultAspect;
            var (first, gap) = BeatStart(session);
            var labels = NameLabelLayout.Layout(faces, aspect, screenAspect, hold, gap, first);
            if (labels.Count == 0)
                return;
            foreach (var label in labels)
                _namedPeople.Add(label.Name);
            // When the photo really came to rest (the move, loading and the title card over the first photo took their time):
            // the saved video draws the names from then on, not from the end of the move alone.
            var restAt = _recorder.StepCount > 0 ? Math.Max(Math.Max(0, transition.Duration.TotalSeconds), _stepClock.Elapsed.TotalSeconds) : 0;
            // a saved video without names gets the caption this name stands in for
            var instead = intro is not null && _caption is { } caption ? new StepCaption(caption, restAt, hold) : null;
            _recorder.Names(new StepNames(labels, restAt, hold, aspect, instead));
            DrawNames(labels, width, height, hold);
            App.Trace($"slideshow names: {string.Join(", ", labels.Select(l => l.Name))}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            App.Trace($"slideshow names: {ex.Message}");
            ClearNames();
        }
    }

    /// <summary>
    /// A face to face move names its two main people under their rings (counts as their introduction: a person is named once
    /// per show). Someone named before, or names off, stays unnamed in the move.
    /// </summary>
    private void NameFaceToFace(ISlideTransition transition)
    {
        if (transition is not FaceToFaceTransition move)
            return;
        move.NameA = move.NameB = null;
        if (!ShowNames)
            return;
        var a = move.FaceA.Name;
        if (!string.IsNullOrWhiteSpace(a) && _namedPeople.Add(a))
            move.NameA = a;
        var b = move.FaceB.Name;
        if (!string.IsNullOrWhiteSpace(b) && _namedPeople.Add(b))
            move.NameB = b;
    }

    /// <summary>The faces planned to be named on the photo now on show (not those named by now).</summary>
    private List<SlideFace> NamedFacesOf(SlideshowSession session, double screenAspect, SlideFace? intro)
    {
        if (!ShowNames || screenAspect <= 0)
            return new List<SlideFace>();
        _namePlan ??= NameIntros.Plan(session.Slides, screenAspect, session.PhotoTime.TotalSeconds, session.Index, _namedPeople);
        var faces = _namePlan.TryGetValue(session.Index, out var planned)
            ? planned.Where(f => !_namedPeople.Contains(f.Name)).ToList() // a person named by now (another photo came first) isn't named again
            : new List<SlideFace>();
        if (intro is null)
            return faces;
        // the story's person comes first, named again even if the show named them before
        faces.RemoveAll(f => string.Equals(f.Name, intro.Name, StringComparison.CurrentCultureIgnoreCase));
        faces.Insert(0, intro);
        return faces.Take(NameIntros.MaxPerPhoto).ToList();
    }

    /// <summary>The face ringed in place of a person story's caption (both settings on).</summary>
    private SlideFace? StoryFaceOf(SlideshowSession session, ISlideTransition transition, double screenAspect) =>
        ShowNames && ShowCaptions ? NameIntros.StoryFace(session.Current, transition, screenAspect) : null;

    /// <summary>Whether names are planned for the photo that comes on show, so its move must leave it time to be read.</summary>
    private bool NamesPlannedFor(SlideshowSession session, ISlideTransition transition)
    {
        if (Stage.ActualHeight < 64 || session.Current.IsVideo)
            return false;
        var screenAspect = Stage.ActualWidth / Stage.ActualHeight;
        return NamedFacesOf(session, screenAspect, StoryFaceOf(session, transition, screenAspect)).Count > 0;
    }

    /// <summary>When the first ring starts (so that it falls on a beat of the song) and the time between names (a beat), if the song's beats are known.</summary>
    private static (double First, double? Gap) BeatStart(SlideshowSession session)
    {
        if (session.Beats is { Grid: { IsUsable: true } grid, Position: { } position })
        {
            var now = position.TotalSeconds;
            if (NameLabelLayout.NextBeat(grid.Beats, now + NameLabelLayout.FirstStart) is { } beat)
                return (Math.Clamp(beat - now, 0.25, 1.2), grid.MedianGap);
        }
        return (NameLabelLayout.FirstStart, null);
    }

    private void DrawNames(IReadOnlyList<NameLabel> labels, double width, double height, double hold)
    {
        var version = _namesVersion;
        var compositor = CompositionTarget.GetCompositorForCurrentThread();
        var linear = compositor.CreateLinearEasingFunction();
        var accent = MainWindow.FaceAccent();
        var px = (float)(height / 900.0); // line widths follow the screen's size, as in the face to face move
        var root = compositor.CreateContainerVisual();
        NameWorld.Opacity = 1;

        foreach (var label in labels)
        {
            var times = SampleTimes(label, hold);
            ScalarKeyFrameAnimation Scalar(Func<NameState, double> value)
            {
                var a = compositor.CreateScalarKeyFrameAnimation();
                a.Duration = TimeSpan.FromSeconds(hold);
                foreach (var t in times)
                    a.InsertKeyFrame(Key(t, hold), (float)value(NameLabelLayout.At(label, t, hold, _animations)), linear);
                return a;
            }

            // The ring: a dark band, the white edge outside and the accent ring on top, all drawn by the same trim.
            var visual = compositor.CreateShapeVisual();
            visual.Size = new Vector2((float)width, (float)height);
            visual.Opacity = 0;
            var radius = (float)(label.Radius * height);
            var centre = new Vector2((float)(label.X * height), (float)(label.Y * height));
            var trim = Scalar(s => s.RingProgress);
            var geometries = new List<CompositionEllipseGeometry>();
            void Ring(float r, Color colour, float thickness)
            {
                var geometry = compositor.CreateEllipseGeometry();
                geometry.Center = centre;
                geometry.Radius = new Vector2(r);
                geometry.TrimStart = 0;
                geometry.TrimEnd = 0;
                geometry.TrimOffset = 0.75f; // starts at the top
                var shape = compositor.CreateSpriteShape(geometry);
                shape.StrokeBrush = compositor.CreateColorBrush(colour);
                shape.StrokeThickness = thickness;
                shape.StrokeStartCap = CompositionStrokeCap.Round;
                shape.StrokeEndCap = CompositionStrokeCap.Round;
                visual.Shapes.Add(shape);
                geometries.Add(geometry);
            }
            Ring(radius + 3 * px, Color.FromArgb(120, 0, 0, 0), 11 * px);
            Ring(radius + 7 * px, Color.FromArgb(230, 255, 255, 255), 1.6f * px);
            Ring(radius, accent, 4.5f * px);
            foreach (var geometry in geometries)
                geometry.StartAnimation("TrimEnd", trim);
            visual.StartAnimation("Opacity", Scalar(s => s.RingAlpha));
            root.Children.InsertAtTop(visual);

            // The name: white on a dark pill, beside the ring.
            var fontSize = Math.Max(14, label.FontSize * height);
            var text = new TextBlock
            {
                Text = label.Name,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 255, 255, 255)),
                FontSize = fontSize,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = Math.Max(120, 0.45 * width),
            };
            var pill = new Border
            {
                Child = text,
                Background = new SolidColorBrush(Color.FromArgb(150, 0, 0, 0)),
                CornerRadius = new CornerRadius(fontSize * 0.6),
                Padding = new Thickness(fontSize * 0.55, fontSize * 0.15, fontSize * 0.55, fontSize * 0.2),
                Opacity = 0,
                IsHitTestVisible = false,
            };
            pill.Measure(new Windows.Foundation.Size(width, height));
            var size = pill.DesiredSize;
            var ax = label.AnchorX * height;
            var ay = label.AnchorY * height;
            var (left, top) = label.Side switch
            {
                NameSide.Right => (ax, ay - size.Height / 2),
                NameSide.Left => (ax - size.Width, ay - size.Height / 2),
                NameSide.Below => (ax - size.Width / 2, ay),
                _ => (ax - size.Width / 2, ay - size.Height),
            };
            Canvas.SetLeft(pill, Math.Clamp(left, 0, Math.Max(0, width - size.Width)));
            Canvas.SetTop(pill, Math.Clamp(top, 0, Math.Max(0, height - size.Height)));
            NameWorld.Children.Add(pill);

            var opacity = Scalar(s => s.NameAlpha);
            opacity.Target = "Opacity";
            Start(pill, opacity);
            var move = compositor.CreateVector3KeyFrameAnimation(); // from a little further out, towards the ring
            move.Target = "Translation";
            move.Duration = TimeSpan.FromSeconds(hold);
            foreach (var t in times)
            {
                var d = (float)(NameLabelLayout.At(label, t, hold, _animations).NameSlide * height);
                move.InsertKeyFrame(Key(t, hold), label.Side switch
                {
                    NameSide.Right => new Vector3(d, 0, 0),
                    NameSide.Left => new Vector3(-d, 0, 0),
                    NameSide.Below => new Vector3(0, d, 0),
                    _ => new Vector3(0, -d, 0),
                }, linear);
            }
            Start(pill, move);
        }

        if (version != _namesVersion)
            return;
        ElementCompositionPreview.SetElementChildVisual(NameWorld, root);
    }

    /// <summary>
    /// The key frame position of a moment: the composition refuses anything outside 0 to 1, and a rounded sample time can
    /// lie a hair past the end (Lasse's log 2026-12-16: "normalizedProgressKey", the names did not show).
    /// </summary>
    private static float Key(double t, double hold) => hold <= 0 ? 0f : Math.Clamp((float)(t / hold), 0f, 1f);

    /// <summary>The moments to key: every <see cref="NameSampleStep"/> while the drawing changes (it grows, it fades out), the ends otherwise.</summary>
    private static List<double> SampleTimes(NameLabel label, double hold)
    {
        var times = new SortedSet<double> { 0, hold };
        void Dense(double from, double to)
        {
            for (var t = Math.Max(0, from); t < Math.Min(hold, to); t += NameSampleStep)
                times.Add(Math.Round(t, 3));
            times.Add(Math.Min(hold, to));
        }
        Dense(label.Start - NameSampleStep, label.Start + NameLabelLayout.NameDelay + NameLabelLayout.RingTime + NameSampleStep);
        Dense(hold - NameLabelLayout.FadeOutBefore - NameLabelLayout.FadeOutTime - NameSampleStep, hold);
        return times.ToList();
    }
}
