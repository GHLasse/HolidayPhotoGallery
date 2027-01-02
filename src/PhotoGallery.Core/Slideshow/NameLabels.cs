namespace PhotoGallery.Core.Slideshow;

/// <summary>
/// Which people a slideshow names on their faces (a ring drawn round the face, the full name beside it), and on which
/// photo. Everything is planned ahead over the whole show so that people who appear on few photos are named on the
/// photo where they appear instead of losing their turn to a later one:
/// <list type="bullet">
/// <item>every person is named once per show (the endless Discover show included, however often it repeats a photo);</item>
/// <item>only on a still photo, never a video; at most <see cref="MaxPerPhoto"/> names on one photo, and none when the photo has more than <see cref="MaxFacesOnPhoto"/> named faces;</item>
/// <item>only on a good photo for the person: their face is 8 to 45 % of the screen's height and the ring lies fully on the screen;</item>
/// <item>never on two photos of three in a row (<see cref="Spacing"/>), and only when a photo stays at least <see cref="MinHoldSeconds"/>;</item>
/// <item>people with the fewest good photos are placed first, each on the earliest good photo with room.</item>
/// </list>
/// The faces are <see cref="Slide.Faces"/>: named in the file, with a usable box, the hidden people already left out.
/// </summary>
public static class NameIntros
{
    public const double MinFaceHeight = 0.08, MaxFaceHeight = 0.45;
    public const int MaxPerPhoto = 3, MaxFacesOnPhoto = 6;

    /// <summary>A named photo is followed by this many photos without names (one named photo in three at most).</summary>
    public const int Spacing = 3;

    /// <summary>A photo must stay at least this long to carry names (the names need their time to be read).</summary>
    public const double MinHoldSeconds = 3.5;

    /// <summary>The photo must really stay at least this long once its names can start (beat and move included), else it carries none.</summary>
    public const double MinReadSeconds = 3.0;

    /// <summary>The aspect assumed for a photo whose size isn't known.</summary>
    public const double DefaultAspect = 1.5;

    /// <summary>The photo as it lies on the screen (fitted, centred): its width, height and offsets, in units of the screen's height.</summary>
    public static (double Width, double Height, double X, double Y) PhotoRect(double photoAspect, double screenAspect)
    {
        if (photoAspect <= 0 || screenAspect <= 0)
            return (screenAspect, 1, 0, 0);
        double w, h;
        if (photoAspect >= screenAspect)
        {
            w = screenAspect;
            h = screenAspect / photoAspect;
        }
        else
        {
            h = 1;
            w = photoAspect;
        }
        return (w, h, (screenAspect - w) / 2, (1 - h) / 2);
    }

    /// <summary>The ring's centre and radius for a face, in units of the screen's height (the ring is 1.4 times the face's box).</summary>
    public static (double X, double Y, double Radius) RingOf(SlideFace face, double photoAspect, double screenAspect)
    {
        var photo = PhotoRect(photoAspect, screenAspect);
        var cx = photo.X + face.Box.CenterX * photo.Width;
        var cy = photo.Y + face.Box.CenterY * photo.Height;
        var side = Math.Max(face.Box.Width * photo.Width, face.Box.Height * photo.Height);
        return (cx, cy, 0.7 * side);
    }

    /// <summary>Whether a face is good to be named on this photo: neither tiny nor huge on the screen, and its ring fully on the screen.</summary>
    public static bool IsGoodFace(SlideFace face, double photoAspect, double screenAspect)
    {
        var photo = PhotoRect(photoAspect, screenAspect);
        var heightOnScreen = face.Box.Height * photo.Height;
        if (heightOnScreen < MinFaceHeight || heightOnScreen > MaxFaceHeight)
            return false;
        var (x, y, r) = RingOf(face, photoAspect, screenAspect);
        return x - r >= 0 && x + r <= screenAspect && y - r >= 0 && y + r <= 1;
    }

    /// <summary>
    /// The face to ring on the first photo of a person's story, in place of the caption at the bottom left; null when the
    /// slide doesn't open one, its move already says who it is, or the face can't be ringed (then the caption stays).
    /// </summary>
    public static SlideFace? StoryFace(Slide slide, ISlideTransition move, double screenAspect)
    {
        if (slide.IsVideo || slide.Story <= 0 || screenAspect <= 0 || slide.About is not { Person: true, Title: { } name } ||
            move is FaceToFaceTransition or TravelTransition or TripTransition)
            return null;
        var face = slide.Faces?.Where(f => string.Equals(f.Name, name, StringComparison.CurrentCultureIgnoreCase) && SlideFaces.IsUsableBox(f.Box))
                               .MaxBy(f => f.Box.Area);
        if (face is null)
            return null;
        var aspect = slide.Aspect is > 0 ? slide.Aspect.Value : DefaultAspect;
        var photo = PhotoRect(aspect, screenAspect);
        var (x, y, r) = RingOf(face, aspect, screenAspect);
        // A close-up may be larger than a planned name's face, as long as its ring stays on the screen.
        return face.Box.Height * photo.Height >= MinFaceHeight && x - r >= 0 && x + r <= screenAspect && y - r >= 0 && y + r <= 1 ? face : null;
    }

    /// <summary>
    /// The names to show, by the slide's index: the faces to name on each slide. Slides before <paramref name="firstIndex"/>
    /// (a show started in the middle) get none; <paramref name="named"/> are people who already had their turn.
    /// </summary>
    /// <param name="screenAspect">The screen's width over height.</param>
    /// <param name="holdSeconds">How long a photo stays; below <see cref="MinHoldSeconds"/> nothing is named.</param>
    public static IReadOnlyDictionary<int, IReadOnlyList<SlideFace>> Plan(IReadOnlyList<Slide> slides, double screenAspect, double holdSeconds,
                                                                          int firstIndex = 0, IEnumerable<string>? named = null)
    {
        var result = new Dictionary<int, IReadOnlyList<SlideFace>>();
        if (holdSeconds < MinHoldSeconds || screenAspect <= 0)
            return result;
        var done = new HashSet<string>(named ?? [], StringComparer.CurrentCultureIgnoreCase);

        // Per person: the slides (in show order) on which their face is good, and the face (the bigger one when a person is on a photo twice, e.g. a mirror).
        var options = new Dictionary<string, List<(int Slide, SlideFace Face)>>(StringComparer.CurrentCultureIgnoreCase);
        for (var i = Math.Max(0, firstIndex); i < slides.Count; i++)
        {
            var slide = slides[i];
            if (slide.IsVideo || slide.Faces is not { Count: > 0 and <= MaxFacesOnPhoto } faces)
                continue;
            var aspect = slide.Aspect is > 0 ? slide.Aspect.Value : DefaultAspect;
            foreach (var group in faces.Where(f => !string.IsNullOrWhiteSpace(f.Name) && SlideFaces.IsUsableBox(f.Box)).GroupBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                if (done.Contains(group.Key))
                    continue;
                var face = group.MaxBy(f => f.Box.Area)!;
                if (!IsGoodFace(face, aspect, screenAspect))
                    continue;
                if (!options.TryGetValue(group.Key, out var list))
                    options[group.Key] = list = [];
                list.Add((i, face));
            }
        }

        var counts = new Dictionary<int, List<SlideFace>>();
        foreach (var person in options.OrderBy(p => p.Value.Count).ThenBy(p => p.Value[0].Slide).ThenBy(p => p.Key, StringComparer.CurrentCultureIgnoreCase))
        {
            foreach (var (index, face) in person.Value)
            {
                if (counts.TryGetValue(index, out var onSlide))
                {
                    if (onSlide.Count >= MaxPerPhoto)
                        continue;
                    onSlide.Add(face);
                    break;
                }
                if (Enumerable.Range(index - Spacing + 1, 2 * Spacing - 1).Any(counts.ContainsKey))
                    continue;
                counts[index] = [face];
                break;
            }
        }
        foreach (var (index, list) in counts)
            result[index] = list.OrderBy(f => f.Box.CenterX).ToList();
        return result;
    }
}

/// <summary>One name on a photo: where its ring lies and how the name sits beside it, in units of the screen's height (the screen is as wide as its aspect).</summary>
/// <param name="X">The ring's centre.</param>
/// <param name="Radius">The ring's radius.</param>
/// <param name="Side">Where the name lies next to the ring.</param>
/// <param name="AnchorX">The point of the name that touches the ring's side: its left edge for Right, its right edge for Left, its centre for Below and Above.</param>
/// <param name="AnchorY">The name's vertical middle for Right and Left, its top for Below, its bottom for Above.</param>
/// <param name="FontSize">The name's text size.</param>
/// <param name="Start">When the ring starts to draw, counted from the photo being at rest.</param>
public sealed record NameLabel(string Name, double X, double Y, double Radius, NameSide Side, double AnchorX, double AnchorY, double FontSize, double Start);

public enum NameSide { Right, Left, Below, Above }

/// <summary>How far a name's drawing has come at a moment: the ring (0-1 of a turn from 12 o'clock, clockwise), and the name.</summary>
/// <param name="RingAlpha">The ring's opacity.</param>
/// <param name="NameAlpha">The name's opacity.</param>
/// <param name="NameSlide">How far the name still has to slide to its place, in units of the screen's height (towards the ring; 0 at rest).</param>
public readonly record struct NameState(double RingProgress, double RingAlpha, double NameAlpha, double NameSlide)
{
    public bool IsVisible => RingAlpha > 0 || NameAlpha > 0;
}

/// <summary>
/// Where the names of a photo go and when they show (the app draws them live and a video draws them from the same functions,
/// so both look alike). The ring starts <see cref="FirstStart"/> after the photo is at rest, on a beat with music; the next
/// name follows one beat (or <see cref="Step"/>) later.
/// </summary>
public static class NameLabelLayout
{
    public const double FirstStart = 0.4, Step = 0.6;
    public const double RingTime = 0.7, NameTime = 0.35, NameDelay = 0.35, FadeOutTime = 0.4, FadeOutBefore = 0.2, ShortFade = 0.3;
    public const double FontSize = 0.03, Gap = 0.012, Margin = 0.02, SlideDistance = 0.012;
    private static readonly NameSide[] WideSides = [NameSide.Right, NameSide.Left, NameSide.Below, NameSide.Above];

    /// <summary>On an upright screen there is little room beside a face, so the name goes below the ring, else above, then beside it.</summary>
    private static readonly NameSide[] UprightSides = [NameSide.Below, NameSide.Above, NameSide.Right, NameSide.Left];

    private const double CharWidth = 0.56; // of the text size: a good guess for a semibold sans, only used to keep names apart

    /// <summary>
    /// Places the names of <paramref name="faces"/> on a photo: right of the ring if there is room, else left, below or above;
    /// a name that finds no free place isn't shown. With <paramref name="upright"/> (a screen taller than wide) it is below the ring, else above, then beside it. <paramref name="beatGap"/> is the time between beats of the song, if known.
    /// </summary>
    public static IReadOnlyList<NameLabel> Layout(IReadOnlyList<SlideFace> faces, double photoAspect, double screenAspect, double holdSeconds, double? beatGap = null,
                                                  double firstStart = FirstStart, bool upright = false)
    {
        var rings = faces.Select(f => (Face: f, Ring: NameIntros.RingOf(f, photoAspect, screenAspect))).OrderBy(r => r.Ring.X).ToList();
        var taken = rings.Select(r => (r.Ring.X - r.Ring.Radius, r.Ring.Y - r.Ring.Radius, r.Ring.X + r.Ring.Radius, r.Ring.Y + r.Ring.Radius)).ToList();
        var labels = new List<NameLabel>();
        var gap = beatGap is > 0.15 ? Math.Clamp(beatGap.Value, 0.4, 1.2) : Step;
        var texts = new List<(double L, double T, double R, double B)>();
        var order = 0;
        for (var i = 0; i < rings.Count; i++)
        {
            var (face, (cx, cy, r)) = rings[i];
            var w = face.Name.Length * FontSize * CharWidth;
            var h = FontSize * 1.3;
            foreach (var side in upright ? UprightSides : WideSides)
            {
                var (rect, ax, ay) = Place(side, cx, cy, r, w, h);
                if (rect.L < Margin || rect.T < Margin || rect.R > screenAspect - Margin || rect.B > 1 - Margin)
                    continue;
                if (taken.Where((_, k) => k != i).Any(o => Overlaps(rect, o)) || texts.Any(o => Overlaps(rect, o)))
                    continue;
                var start = firstStart + order * gap;
                if (start + NameDelay + NameTime > holdSeconds - FadeOutBefore - FadeOutTime)
                    break; // no time left to show it
                texts.Add(rect);
                labels.Add(new NameLabel(face.Name, cx, cy, r, side, ax, ay, FontSize, start));
                order++;
                break;
            }
        }
        return labels;
    }

    private static ((double L, double T, double R, double B) Rect, double AnchorX, double AnchorY) Place(NameSide side, double cx, double cy, double r, double w, double h)
    {
        switch (side)
        {
            case NameSide.Right:
                return ((cx + r + Gap, cy - h / 2, cx + r + Gap + w, cy + h / 2), cx + r + Gap, cy);
            case NameSide.Left:
                return ((cx - r - Gap - w, cy - h / 2, cx - r - Gap, cy + h / 2), cx - r - Gap, cy);
            case NameSide.Below:
                return ((cx - w / 2, cy + r + Gap, cx + w / 2, cy + r + Gap + h), cx, cy + r + Gap);
            default:
                return ((cx - w / 2, cy - r - Gap - h, cx + w / 2, cy - r - Gap), cx, cy - r - Gap);
        }
    }

    private static bool Overlaps((double L, double T, double R, double B) a, (double L, double T, double R, double B) b) =>
        a.L < b.R && b.L < a.R && a.T < b.B && b.T < a.B;

    /// <summary>The drawing at <paramref name="t"/> seconds after the photo is at rest, for a photo that stays <paramref name="holdSeconds"/>.</summary>
    public static NameState At(NameLabel label, double t, double holdSeconds, bool animations = true)
    {
        var fadeStart = holdSeconds - FadeOutBefore - (animations ? FadeOutTime : ShortFade);
        var fadeLength = animations ? FadeOutTime : ShortFade;
        var outAlpha = 1 - Math.Clamp((t - fadeStart) / fadeLength, 0, 1);
        var local = t - label.Start;
        if (local <= 0 || outAlpha <= 0)
            return new NameState(0, 0, 0, 0);
        if (!animations)
        {
            var fade = Math.Clamp(local / ShortFade, 0, 1) * outAlpha;
            return new NameState(1, fade, fade, 0);
        }
        var ring = EaseOut(Math.Clamp(local / RingTime, 0, 1));
        var name = EaseOut(Math.Clamp((local - NameDelay) / NameTime, 0, 1));
        return new NameState(ring, outAlpha, name * outAlpha, (1 - name) * SlideDistance);
    }

    private static double EaseOut(double x) => 1 - Math.Pow(1 - x, 3);

    /// <summary>When the ring of the first name should start so that it falls on a beat: the first beat at or after <paramref name="earliest"/> (song seconds), or null when there is none.</summary>
    public static double? NextBeat(IReadOnlyList<double> beats, double earliest)
    {
        foreach (var b in beats)
        {
            if (b >= earliest)
                return b;
        }
        return null;
    }
}
