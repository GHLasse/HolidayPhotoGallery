namespace PhotoGallery.Core.Slideshow;

/// <summary>
/// A deliberately loose "same scene" test between two neighbouring photos of a show, looser than the stack of similar shots
/// (which wants the same shot again): a special slideshow move between two photos of one scene would only get in the way.
/// Time apart is a hint: shots seconds apart are one scene even with little in common.
/// </summary>
public static class SameScene
{
    /// <summary>Photos further apart than this are never one scene.</summary>
    public static readonly TimeSpan MaxGap = TimeSpan.FromMinutes(15);

    /// <summary>Within this the looser limits apply, and without any picture data the shots count as one scene.</summary>
    public static readonly TimeSpan QuickGap = TimeSpan.FromSeconds(20);

    /// <summary>Picture vectors at least this close (cosine) are one scene; stacks need 0.85.</summary>
    public const float VectorCloseness = 0.72f, QuickVectorCloseness = 0.6f;

    /// <summary>Fingerprints (64 bits) at most this many bits apart are one scene; stacks allow 16.</summary>
    public const int HashDistance = 26, QuickHashDistance = 30;

    /// <param name="apart">How long between the two shots, or null when a date is missing (then never one scene).</param>
    /// <param name="closeness">How close their picture vectors are, or null without both.</param>
    /// <param name="hashDistance">How many bits their fingerprints differ in, or null without both.</param>
    public static bool Alike(TimeSpan? apart, float? closeness, int? hashDistance)
    {
        if (apart is not { } span)
            return false;
        span = span.Duration();
        if (span > MaxGap)
            return false;
        var quick = span <= QuickGap;
        if (closeness is { } c)
            return c >= (quick ? QuickVectorCloseness : VectorCloseness);
        if (hashDistance is { } d)
            return d <= (quick ? QuickHashDistance : HashDistance);
        return quick;
    }
}
