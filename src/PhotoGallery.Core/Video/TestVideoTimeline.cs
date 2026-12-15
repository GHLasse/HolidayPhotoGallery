namespace PhotoGallery.Core.Video;

/// <summary>The three parts of the test video that proves the video encoder (PR 1 of "Save slideshow as video").</summary>
public enum TestVideoPart
{
    /// <summary>A coloured card that fades in and out (the simplest move: a fade made by Win2D).</summary>
    Fade,
    /// <summary>A few photos sliding onto a light table (a move drawn natively by Win2D).</summary>
    LightTable,
    /// <summary>The plane flight over the globe from the travel page, captured from an off-screen WebView2.</summary>
    Globe,
}

/// <summary>
/// Maps the time of the test video to a part and the progress (0 to 1) inside it. A real show will get a timeline of
/// its own from the show script; this fixed one only has to prove that every kind of frame source ends up in one MP4.
/// </summary>
public static class TestVideoTimeline
{
    public static readonly TimeSpan Length = TimeSpan.FromSeconds(20);

    private static readonly (TestVideoPart Part, double Start, double End)[] Parts =
    [
        (TestVideoPart.Fade, 0, 5),
        (TestVideoPart.LightTable, 5, 11),
        (TestVideoPart.Globe, 11, 20),
    ];

    public static (TestVideoPart Part, double Progress) At(TimeSpan time)
    {
        var s = Math.Clamp(time.TotalSeconds, 0, Length.TotalSeconds);
        foreach (var (part, start, end) in Parts)
            if (s < end)
                return (part, Math.Clamp((s - start) / (end - start), 0, 1));
        var last = Parts[^1];
        return (last.Part, 1);
    }

    /// <summary>How long a part lasts in seconds.</summary>
    public static double Seconds(TestVideoPart part)
    {
        var item = Parts.First(x => x.Part == part);
        return item.End - item.Start;
    }
}
