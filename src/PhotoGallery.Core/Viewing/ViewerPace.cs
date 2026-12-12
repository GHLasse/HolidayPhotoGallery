namespace PhotoGallery.Core.Viewing;

/// <summary>
/// How the viewer keeps up when photos are stepped through faster than it can show them, e.g. with an arrow key
/// held down (Lasse 2026-12-11, test 15.6).
/// <para>
/// Each step used to decode its photo in full, glide the filmstrip and load the details, and the steps queued up:
/// after a few dozen photos the viewer, the filmstrip and the details pane fell behind and showed sporadic photos,
/// and long after the key was let go they were still catching up. Now a step only moves the photo index; the work
/// for showing a photo runs for the newest step only, at most every <see cref="MaxLag"/> while the key is held, and
/// once more for the photo the steps end on. Lasse minds the jumps far less than the viewer falling out of step.
/// </para>
/// </summary>
public static class ViewerPace
{
    /// <summary>Steps closer together than this are counted as rapid (a held key or quick clicks).</summary>
    public const int RapidMs = 250;

    /// <summary>The longest the photo, the filmstrip and the details may lag behind a held key before they catch up.</summary>
    public const int MaxLagMs = 120;

    /// <summary>
    /// Whether a step comes so soon after the one before (<paramref name="sinceLastStepMs"/>) that it is part of a
    /// rapid run. The first step (no step before: null) never is.
    /// </summary>
    public static bool IsRapid(double? sinceLastStepMs) => sinceLastStepMs is { } ms && ms >= 0 && ms < RapidMs;

    /// <summary>
    /// Whether a step shows its photo at once, or leaves it to the next quiet moment. A single step shows at once;
    /// in a rapid run the photo is shown only when the last one shown is <see cref="MaxLagMs"/> old (null: none yet),
    /// so the viewer still moves along while the key is held but never works through a queue of photos.
    /// </summary>
    public static bool ShowsAtOnce(bool rapid, double? sinceLastShownMs) =>
        !rapid || sinceLastShownMs is not { } ms || ms < 0 || ms >= MaxLagMs;

    /// <summary>
    /// Whether the filmstrip glides to the photo on show: only for single steps, and only with Windows' animation
    /// effects on. In a rapid run each glide would still be under way when the next one starts, so it jumps instead.
    /// </summary>
    public static bool StripGlides(bool rapid, bool animationsOn) => animationsOn && !rapid;
}
