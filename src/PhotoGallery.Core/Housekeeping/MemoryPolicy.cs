namespace PhotoGallery.Core.Housekeeping;

/// <summary>
/// When the app gives memory back (Lasse 2026-12-11: about 1 GB with nothing to do). While the user browses, edits or
/// a background job runs, what makes that quick stays loaded; once things are quiet, it goes.
/// </summary>
public static class MemoryPolicy
{
    /// <summary>An AI model is let go of once nothing has used it for this long (a running background job keeps its model).</summary>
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
}
