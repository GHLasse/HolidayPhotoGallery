namespace PhotoGallery.Core.Housekeeping;

/// <summary>
/// When the app gives memory back (Lasse 2026-12-11: about 1 GB with nothing to do). While the user browses, edits or
/// a background job runs, what makes that quick stays loaded; once things are quiet, it goes.
/// </summary>
public static class MemoryPolicy
{
    /// <summary>An AI model is let go of once nothing has used it for this long. A background job uses its
    /// model all the time while it works; one that waits while the user browses or watches a slideshow lets go of it too,
    /// and loads it again when its turn comes.</summary>
    public static readonly TimeSpan KeepModelsFor = TimeSpan.FromMinutes(5);

    /// <summary>
    /// After this long without a key press or click and with no work going on, the thumbnails no tile shows are let
    /// go of too (they load again from Windows' thumbnail cache when scrolled to).
    /// </summary>
    public static readonly TimeSpan QuietFor = TimeSpan.FromMinutes(5);

    /// <summary>How often the app looks whether there is something to give back.</summary>
    public static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Whether to tidy up now: the user has been away for <see cref="QuietFor"/>, nothing is running, and it wasn't
    /// done already since the user was last active.
    /// </summary>
    public static bool TimeToTidy(TimeSpan sinceUserActivity, bool workGoingOn, bool tidiedSinceActivity) =>
        !workGoingOn && !tidiedSinceActivity && sinceUserActivity >= QuietFor;

    /// <summary>From this much private memory on, pictures no longer shown are freed without waiting for a quiet moment.</summary>
    public const long Plenty = 1_500L * 1024 * 1024;

    /// <summary>At most this often while the app is in use.</summary>
    public static readonly TimeSpan CollectEvery = TimeSpan.FromMinutes(5);

    /// <summary>Whether to free what nothing uses although the app is in use.</summary>
    public static bool TimeToCollect(long privateBytes, TimeSpan sinceLast) => privateBytes >= Plenty && sinceLast >= CollectEvery;

    /// <summary>A change in memory use worth a line in activity.log.</summary>
    public const long WorthLogging = 250L * 1024 * 1024;

    public static bool ShouldLog(long total, long lastLogged) => Math.Abs(total - lastLogged) >= WorthLogging;
}
