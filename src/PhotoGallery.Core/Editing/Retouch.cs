namespace PhotoGallery.Core.Editing;

/// <summary>The retouch tools of the Edit pane (E-11, E-15).</summary>
public enum RetouchTool
{
    /// <summary>Blemish touch-up: a click or a short stroke over a spot, healed from matching skin or background nearby.</summary>
    Spot,

    /// <summary>Magic eraser: paint over what should go, and the AI model fills it with matching background.</summary>
    Erase,

    /// <summary>Red eye: a click on an eye turns the red glow from the flash back into a dark pupil (E-15).</summary>
    RedEye,

    /// <summary>Animal eyeshine: like red eye, for the yellow, green, white or red glow in animals' eyes (E-15).</summary>
    Eyeshine,
}

/// <summary>
/// One brush stroke: the points it went through as fractions (0-1) of the upright photo's width and height, and
/// the brush radius as a fraction of the photo's longer side, so it applies to the preview and the full-size photo
/// alike. <paramref name="Iris"/> is for the eye tools: the colour given back to an iris the flash turned red.
/// <paramref name="Radii"/>, when given, holds the radius at each point (same units as <paramref name="Radius"/>),
/// for a brush whose size was changed in the middle of the stroke.
/// </summary>
public sealed record RetouchStroke(RetouchTool Tool, IReadOnlyList<(double X, double Y)> Points, double Radius,
                                   EyeColour Iris = EyeColour.Auto, IReadOnlyList<double>? Radii = null)
{
    /// <summary>One of the eye tools, which fix the eye under the click instead of painting.</summary>
    public bool ForEyes => Tool is RetouchTool.RedEye or RetouchTool.Eyeshine;

    /// <summary>The brush radius in pixels on a picture of this size.</summary>
    public double RadiusIn(int width, int height) => Math.Max(1, Radius * Math.Max(width, height));

    /// <summary>The brush radius in pixels at point <paramref name="index"/> on a picture of this size.</summary>
    public double RadiusAt(int index, int width, int height) =>
        Radii is { } radii && radii.Count == Points.Count
            ? Math.Max(1, radii[index] * Math.Max(width, height))
            : RadiusIn(width, height);
}

/// <summary>Turns strokes into masks and heals spots (E-11). Pixels are 8-bit BGRA, changed in place.</summary>
public static class Retouch
{
    /// <summary>
    /// The brush keys as typed characters, so they work on every keyboard layout: [ and ] like Photoshop and
    /// Lightroom, and - and + (also on the number pad) where [ and ] are awkward to reach. -1 smaller, +1 larger, 0 other.
    /// </summary>
    public static int BrushKeyStep(char typed) => typed switch
    {
        '[' or '-' => -1,
        ']' or '+' => 1,
        _ => 0,
    };

    /// <summary>
    /// The pixels the stroke covers (255) on a picture of this size, one byte per pixel; <paramref name="grow"/>
    /// widens the brush by that many pixels.
    /// </summary>
    public static byte[] Mask(RetouchStroke stroke, int width, int height, double grow = 0)
    {
        var mask = new byte[width * height];
        var points = stroke.Points.Select(p => (X: p.X * width, Y: p.Y * height)).ToList();
        if (points.Count == 0)
            return mask;
        var radii = Enumerable.Range(0, points.Count).Select(i => stroke.RadiusAt(i, width, height) + grow).ToList();
        if (points.Count == 1)
        {
            points.Add(points[0]);
            radii.Add(radii[0]);
        }
        for (var i = 1; i < points.Count; i++)
            Capsule(mask, width, height, points[i - 1], points[i], radii[i - 1], radii[i]);
        return mask;
    }

    // Every pixel whose centre is within the brush of the line from a to b; the brush grows evenly from ra at a to
    // rb at b (the same at both ends unless the size was changed while painting).
    private static void Capsule(byte[] mask, int width, int height, (double X, double Y) a, (double X, double Y) b,
                                double ra, double rb)
    {
        var r = Math.Max(ra, rb);
        var left = Math.Max(0, (int)Math.Floor(Math.Min(a.X, b.X) - r));
        var right = Math.Min(width - 1, (int)Math.Ceiling(Math.Max(a.X, b.X) + r));
        var top = Math.Max(0, (int)Math.Floor(Math.Min(a.Y, b.Y) - r));
        var bottom = Math.Min(height - 1, (int)Math.Ceiling(Math.Max(a.Y, b.Y) + r));
        double dx = b.X - a.X, dy = b.Y - a.Y, length = dx * dx + dy * dy;
        for (var y = top; y <= bottom; y++)
        {
            for (var x = left; x <= right; x++)
            {
                double px = x + 0.5 - a.X, py = y + 0.5 - a.Y;
                var t = length > 0 ? Math.Clamp((px * dx + py * dy) / length, 0, 1) : 0;
                double ex = px - t * dx, ey = py - t * dy, rt = length > 0 ? ra + t * (rb - ra) : r;
                if (ex * ex + ey * ey <= rt * rt)
                    mask[y * width + x] = 255;
            }
        }
    }

    /// <summary>The smallest rectangle around the masked pixels, or null when nothing is masked.</summary>
    public static PixelRect? Bounds(byte[] mask, int width, int height)
    {
        int left = width, top = height, right = -1, bottom = -1;
        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                if (mask[row + x] == 0)
                    continue;
                left = Math.Min(left, x);
                right = Math.Max(right, x);
                top = Math.Min(top, y);
                bottom = Math.Max(bottom, y);
            }
        }
        return right < 0 ? null : new PixelRect(left, top, right - left + 1, bottom - top + 1);
    }

    /// <summary>
    /// The part of a picture of this size that applying the stroke may change (the brush plus the eraser's soft
    /// edge), so it can be kept to undo the stroke; null when the stroke lies outside the picture.
    /// </summary>
    public static PixelRect? Affected(RetouchStroke stroke, int width, int height)
    {
        if (Bounds(Mask(stroke, width, height, grow: 1), width, height) is not { } bounds)
            return null;
        var edge = 2 * Math.Max(2, (int)Math.Ceiling(2.0 * Math.Max(width, height) / EraseModel.Size)) + 2;
        return Grow(bounds, edge, width, height);
    }

    /// <summary>
    /// Heals the masked part like a healing brush: it finds the nearby patch whose surroundings look most like the
    /// spot's surroundings, takes its texture, and blends it in smoothly (a Poisson blend), so skin pores or sand
    /// grain carry on and the colour and light match at every edge. Needs no AI model and is instant for spots.
    /// </summary>
    public static void Heal(byte[] bgra, int width, int height, byte[] mask)
    {
        if (Bounds(mask, width, height) is not { } hole)
            return;
        var size = Math.Max(hole.Width, hole.Height);
        var pad = Math.Max(4, size / 3);
        var area = Grow(hole, pad, width, height);
        if (BestSource(bgra, width, height, mask, area, size) is not var (dx, dy))
            return;
        Blend(bgra, width, mask, area, dx, dy);
    }

    private static PixelRect Grow(PixelRect r, int by, int width, int height)
    {
        var left = Math.Max(0, r.X - by);
        var top = Math.Max(0, r.Y - by);
        var right = Math.Min(width, r.X + r.Width + by);
        var bottom = Math.Min(height, r.Y + r.Height + by);
        return new PixelRect(left, top, right - left, bottom - top);
    }

    // The shift to the source patch. First a coarse search over every shift in a wide square around the spot (up to
    // four times its size away), then a fine search around the best few. A candidate must lie inside the photo and
    // keep clear of the spot. Its score is how much the texture around the spot differs; an overall difference in
    // brightness or colour counts only a little, because the Poisson blend evens that out anyway, so the patch with
    // the best matching texture wins even when it is a bit lighter. Near patches are slightly preferred. Null when
    // no candidate fits (a spot as large as the photo).
    private static (int Dx, int Dy)? BestSource(byte[] bgra, int width, int height, byte[] mask, PixelRect area, int size)
    {
        // Compare every pixel of small areas, every second or third of big ones; the result is the same.
        var step = Math.Max(1, Math.Max(area.Width, area.Height) / 40);
        var samples = new List<int>();
        var ring = new List<int>();
        for (var y = area.Y; y < area.Y + area.Height; y += step)
        {
            for (var x = area.X; x < area.X + area.Width; x += step)
            {
                var i = y * width + x;
                samples.Add(i);
                if (mask[i] == 0)
                    ring.Add(i);
            }
        }
        if (ring.Count == 0)
            return null;

        // How grainy the spot's surroundings are (see Grain); the patch copied into the spot should be as grainy.
        var holeSamples = samples.Where(i => mask[i] != 0).ToList();
        double ringGrain = 0;
        foreach (var i in ring)
            ringGrain += Grain(bgra, width, height, i);
        ringGrain = Math.Sqrt(ringGrain / ring.Count);

        var reach = Math.Max(4, size * 4);
        var minimum = size * 0.9;
        var coarse = Math.Max(1, size / 5);
        var found = new List<(double Score, int Dx, int Dy)>();
        for (var dy = -reach; dy <= reach; dy += coarse)
            for (var dx = -reach; dx <= reach; dx += coarse)
                if (Score(dx, dy) is { } score)
                    found.Add((score, dx, dy));
        if (found.Count == 0)
            return null;

        (int, int)? best = null;
        var bestScore = double.MaxValue;
        foreach (var (_, cx, cy) in found.OrderBy(f => f.Score).Take(4))
        {
            for (var dy = cy - coarse; dy <= cy + coarse; dy++)
            {
                for (var dx = cx - coarse; dx <= cx + coarse; dx++)
                {
                    if (Score(dx, dy) is { } score && score < bestScore)
                        (bestScore, best) = (score, (dx, dy));
                }
            }
        }
        return best;

        double? Score(int dx, int dy)
        {
            var distance = Math.Sqrt(dx * dx + dy * dy);
            if (distance < minimum ||
                area.X + dx < 0 || area.Y + dy < 0 || area.X + area.Width + dx > width || area.Y + area.Height + dy > height)
                return null;
            var shift = dy * width + dx;
            // The patch would take its texture from the spot itself.
            foreach (var i in samples)
                if (mask[i + shift] != 0)
                    return null;
            Span<double> sum = stackalloc double[3];
            Span<double> squares = stackalloc double[3];
            foreach (var i in ring)
            {
                for (var c = 0; c < 3; c++)
                {
                    double d = bgra[i * 4 + c] - bgra[(i + shift) * 4 + c];
                    sum[c] += d;
                    squares[c] += d * d;
                }
            }
            double total = 0;
            for (var c = 0; c < 3; c++)
            {
                var mean = sum[c] / ring.Count;
                var texture = squares[c] / ring.Count - mean * mean;
                total += texture + 0.2 * mean * mean;
            }
            // A smooth patch differs from grainy surroundings less than a grainy patch that is a little off, so on
            // its own the difference would pick smooth patches and leave a blurry blob. A patch whose grain (where it
            // is copied into the spot) is weaker or stronger than the surroundings' is therefore marked down.
            if (holeSamples.Count > 0)
            {
                double grain = 0;
                foreach (var i in holeSamples)
                    grain += Grain(bgra, width, height, i + shift);
                total += 6 * Square(Math.Sqrt(grain / holeSamples.Count) - ringGrain);
            }
            return total * (1 + 0.1 * distance / size);
        }
    }

    private static double Square(double x) => x * x;

    // How much a pixel's brightness differs from the average of its four neighbours, squared: large on grain, pores
    // and fine detail, small on smooth or blurry parts and on gentle gradients.
    private static double Grain(byte[] bgra, int width, int height, int i)
    {
        var (x, y) = (i % width, i / width);
        var around = (Brightness(bgra, y * width + Math.Max(0, x - 1)) + Brightness(bgra, y * width + Math.Min(width - 1, x + 1)) +
                      Brightness(bgra, Math.Max(0, y - 1) * width + x) + Brightness(bgra, Math.Min(height - 1, y + 1) * width + x)) / 4;
        return Square(Brightness(bgra, i) - around);
    }

    private static double Brightness(byte[] bgra, int i) => 0.114 * bgra[i * 4] + 0.587 * bgra[i * 4 + 1] + 0.299 * bgra[i * 4 + 2];

    // The source's texture plus a smooth correction that is zero inside nothing but meets the difference between the
    // target and the source at the spot's edge (Laplace's equation, solved by over-relaxation), so no seam shows.
    private static void Blend(byte[] bgra, int width, byte[] mask, PixelRect area, int dx, int dy)
    {
        int w = area.Width, h = area.Height;
        var inside = new bool[w * h];
        var correction = new double[3][];
        for (var c = 0; c < 3; c++)
            correction[c] = new double[w * h];
        var edgeSum = new double[3];
        var edgeCount = 0;
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var target = (area.Y + y) * width + area.X + x;
                var source = target + dy * width + dx;
                var i = y * w + x;
                inside[i] = mask[target] != 0;
                for (var c = 0; c < 3; c++)
                {
                    var difference = bgra[target * 4 + c] - bgra[source * 4 + c];
                    correction[c][i] = difference;
                    if (mask[target] == 0)
                        edgeSum[c] += difference;
                }
                if (mask[target] == 0)
                    edgeCount++;
            }
        }
        // Start from the average difference, which is already close, so few rounds are needed.
        for (var i = 0; i < w * h; i++)
        {
            if (!inside[i])
                continue;
            for (var c = 0; c < 3; c++)
                correction[c][i] = edgeCount > 0 ? edgeSum[c] / edgeCount : 0;
        }
        var rounds = Math.Clamp(Math.Max(w, h) * 3, 40, 800);
        const double over = 1.85;
        for (var round = 0; round < rounds; round++)
        {
            for (var y = 0; y < h; y++)
            {
                for (var x = 0; x < w; x++)
                {
                    var i = y * w + x;
                    if (!inside[i])
                        continue;
                    // At the photo's edge only the neighbours that exist count.
                    var n = (x > 0 ? 1 : 0) + (x < w - 1 ? 1 : 0) + (y > 0 ? 1 : 0) + (y < h - 1 ? 1 : 0);
                    for (var c = 0; c < 3; c++)
                    {
                        var d = correction[c];
                        var sum = (x > 0 ? d[i - 1] : 0) + (x < w - 1 ? d[i + 1] : 0) + (y > 0 ? d[i - w] : 0) + (y < h - 1 ? d[i + w] : 0);
                        d[i] += over * (sum / n - d[i]);
                    }
                }
            }
        }
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var i = y * w + x;
                if (!inside[i])
                    continue;
                var target = ((area.Y + y) * width + area.X + x) * 4;
                var source = target + (dy * width + dx) * 4;
                for (var c = 0; c < 3; c++)
                    bgra[target + c] = (byte)Math.Clamp(Math.Round(bgra[source + c] + correction[c][i]), 0, 255);
            }
        }
    }

    /// <summary>
    /// Applies the strokes in order: spots are healed here, erased parts go to <paramref name="erase"/> (the AI
    /// model; strokes are skipped without one), eyes are fixed where the glow is found. Returns how many strokes
    /// changed the picture: an eye stroke where no glowing eye was found changes nothing.
    /// </summary>
    public static int Apply(byte[] bgra, int width, int height, IEnumerable<RetouchStroke> strokes, Eraser? erase,
                            CancellationToken cancellationToken = default)
    {
        var changed = 0;
        foreach (var stroke in strokes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            switch (stroke.Tool)
            {
                case RetouchTool.Spot:
                    Heal(bgra, width, height, Mask(stroke, width, height, grow: 1));
                    changed++;
                    break;
                case RetouchTool.Erase when erase is not null:
                    erase.Erase(bgra, width, height, Mask(stroke, width, height));
                    changed++;
                    break;
                case RetouchTool.RedEye or RetouchTool.Eyeshine when stroke.Points.Count > 0:
                    // A short drag counts as a click in its middle.
                    var (x, y) = (stroke.Points.Average(p => p.X) * width, stroke.Points.Average(p => p.Y) * height);
                    if (EyeFix.Fix(bgra, width, height, x, y, stroke.RadiusIn(width, height), stroke.Tool == RetouchTool.Eyeshine, stroke.Iris))
                        changed++;
                    break;
            }
        }
        return changed;
    }
}
