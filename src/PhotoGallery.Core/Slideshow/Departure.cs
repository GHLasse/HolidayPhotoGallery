using PhotoGallery.Core.Metadata;

namespace PhotoGallery.Core.Slideshow;

/// <summary>
/// The start of a trip show that flies from home (Lasse 2026-12-17, Settings › Slideshow "Start from home"): after the title
/// card the globe turns up at home, the plane flies to the first photo's place and the first photo grows out of its pin.
/// Only when the first photo has a position at least <see cref="TravelTransition.MinKm"/> from home, only for shows that
/// start at their first photo and run in time order (an endless show, a random pick or a start in the middle has no beginning).
/// </summary>
public static class Departure
{
    /// <summary>The globe fades in over the photo before the plane leaves.</summary>
    public const double FadeInSeconds = 0.7;

    /// <summary>The flight from home, or null when this show starts without one.</summary>
    public static TravelTransition? Plan(SlidePlace? home, IReadOnlyList<Slide> slides, int startAt, bool chronological)
    {
        if (home is null || !chronological || startAt != 0 || slides.Count == 0)
            return null;
        if (slides[0] is not { IsVideo: false, Place: { } first })
            return null;
        var move = new TravelTransition(home, first);
        return move.Km >= TravelTransition.MinKm ? move : null;
    }

    /// <summary>How long the show waits for the flight (counted when the music is fitted to the show).</summary>
    public static double Seconds(TravelTransition? move) => move is null ? 0 : FadeInSeconds + move.NaturalDuration.TotalSeconds;

    /// <summary>
    /// Home as the show uses it: the place typed in Settings when there is one, else the one found from the photos.
    /// </summary>
    public static SlidePlace? Home(double? latitude, double? longitude, string? name, SlidePlace? found) =>
        latitude is { } la && longitude is { } lo && new GeoPosition(la, lo).IsValid
            ? new SlidePlace(la, lo, string.IsNullOrWhiteSpace(name) ? null : name.Trim())
            : found;
}
