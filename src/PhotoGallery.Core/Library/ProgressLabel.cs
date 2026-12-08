using static PhotoGallery.Core.Localization.Strings;

namespace PhotoGallery.Core.Library;

/// <summary>
/// The one way the app tells how far some work has got, in the title bar and in the background jobs' list
/// (Lasse 2026-12-08: no mix of "x to go", "x of y" and plain "…"): "Label: 34,031 of 36,125" when the total is
/// known, "Label…" only when it is not. Numbers follow the region's format (34.031 in German), and the count
/// never breaks across two lines.
/// </summary>
public static class ProgressLabel
{
    private const char NoBreakSpace = '\u00A0';

    /// <summary>
    /// "Label: current of total". <paramref name="current"/> is the one worked on now, counted from 1 (so the
    /// first photo of three reads "1 of 3"), kept between 0 and total.
    /// </summary>
    public static string Of(string label, int current, int total)
    {
        total = Math.Max(0, total);
        current = Math.Clamp(current, 0, total);
        var count = Tr("{0:N0} of {1:N0}", current, total).Replace(' ', NoBreakSpace);
        return Tr("{0}: {1}", label, count);
    }

    /// <summary>"Label: next of total" for a job's progress, the one worked on now being <see cref="JobProgress.Next"/>.</summary>
    public static string Of(string label, JobProgress progress) => Of(label, progress.Next, progress.Total);

    /// <summary>"Label…", for work whose total isn't known.</summary>
    public static string Unknown(string label) => label.TrimEnd('.', '…', ' ') + "…";
}
