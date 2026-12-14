namespace PhotoGallery.Core.Slideshow;

/// <summary>
/// Picks the slides of a long Discover play (DS-1): a trip with thousands of highlights is far too long for one run,
/// so a run shows a few at random. The list is cut into as many equal stretches as slides wanted and one slide is
/// drawn from each, so the run is random yet keeps the order it came in and covers the whole span. The playlist rules
/// (no rejects, private only in private mode, stacks once) are already applied to the slides given.
/// </summary>
public static class SlideSampler
{
    public const int DefaultCount = 40;
    public const int MinCount = 10;
    public const int MaxCount = 200;

    /// <summary>How many of the left-out photos a slide remembers (<see cref="Slide.Skipped"/>): enough to fill a washing line.</summary>
    public const int MaxSkippedShown = 4;

    /// <summary>The choices Settings offers for the number of photos in one play.</summary>
    public static readonly IReadOnlyList<int> CountChoices = [20, 30, 40, 50, 75, 100];

    public static int ClampCount(int count) => Math.Clamp(count, MinCount, MaxCount);

    /// <summary>
    /// At most <paramref name="count"/> slides, in the original order. Fewer slides than that are all kept. A
    /// <paramref name="startAt"/> slide (the one clicked) is always among them; <see cref="Sample"/>'s second value is
    /// where it lies in the result.
    /// </summary>
    public static (IReadOnlyList<Slide> Slides, int Start) Sample(IReadOnlyList<Slide> slides, int count, int startAt = 0, Random? random = null)
    {
        count = ClampCount(count);
        startAt = Math.Clamp(startAt, 0, Math.Max(0, slides.Count - 1));
        if (slides.Count <= count)
            return (slides, startAt);
        random ??= Random.Shared;
        var picked = new List<Slide>(count);
        var start = 0;
        var previous = -1;
        for (var i = 0; i < count; i++)
        {
            // Stretch i is [from, to): the slides are split as evenly as whole numbers allow.
            var from = (int)((long)i * slides.Count / count);
            var to = (int)((long)(i + 1) * slides.Count / count);
            int chosen;
            if (startAt >= from && startAt < to)
            {
                start = i;
                chosen = startAt;
            }
            else
                chosen = random.Next(from, to);
            picked.Add(previous >= 0 ? slides[chosen] with { Skipped = LeftOut(slides, previous, chosen) } : slides[chosen]);
            previous = chosen;
        }
        return (picked, start);
    }

    /// <summary>Up to <see cref="MaxSkippedShown"/> photos (no videos) evenly spread between two picked slides, left out of the show.</summary>
    private static IReadOnlyList<Slide>? LeftOut(IReadOnlyList<Slide> slides, int previous, int chosen)
    {
        var between = new List<Slide>();
        for (var k = previous + 1; k < chosen; k++)
        {
            if (!slides[k].IsVideo)
                between.Add(slides[k]);
        }
        if (between.Count == 0)
            return null;
        if (between.Count <= MaxSkippedShown)
            return between;
        var shown = new List<Slide>(MaxSkippedShown);
        for (var k = 0; k < MaxSkippedShown; k++)
            shown.Add(between[(int)((k + 0.5) * between.Count / MaxSkippedShown)]);
        return shown;
    }
}
