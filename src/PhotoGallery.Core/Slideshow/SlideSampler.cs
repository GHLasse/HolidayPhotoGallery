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
        for (var i = 0; i < count; i++)
        {
            // Stretch i is [from, to): the slides are split as evenly as whole numbers allow.
            var from = (int)((long)i * slides.Count / count);
            var to = (int)((long)(i + 1) * slides.Count / count);
            if (startAt >= from && startAt < to)
            {
                start = i;
                picked.Add(slides[startAt]);
            }
            else
                picked.Add(slides[random.Next(from, to)]);
        }
        return (picked, start);
    }
}
