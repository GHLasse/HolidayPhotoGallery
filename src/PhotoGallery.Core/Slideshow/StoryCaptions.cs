using System.Globalization;

namespace PhotoGallery.Core.Slideshow;

/// <summary>What a story of the endless show is about, on its first slide (<see cref="Discover.StoryShow"/>).</summary>
/// <param name="Title">The person, trip or place; null when only the time holds it together.</param>
public sealed record StoryAbout(string? Title, DateTime? From, DateTime? To, bool Person = false);

/// <summary>A caption at the bottom left of the photo: where it was taken or what the story is about, and when.</summary>
public sealed record StoryCaption(string Title, string? Detail);

/// <summary>
/// Which photos of a show get a caption (Settings › Slideshow › "Show places and stories"): only where something new starts
/// and the move that led there hasn't said so. The plane, car and boat pages name the city, the face to face move ends on the
/// person, the washing line writes the place under its prints. In the endless show a story is introduced once; in every other
/// show a caption comes when the place changes. One planner per show, asked once for each slide shown.
/// </summary>
public sealed class CaptionPlanner(CultureInfo culture)
{
    /// <summary>Two places nearer than this are the same one: no new caption for the next suburb.</summary>
    public const double SamePlaceKm = 3;

    private SlidePlace? _told;

    /// <param name="introduced">Something else already named the place (the flight from home).</param>
    public StoryCaption? Next(Slide slide, ISlideTransition move, bool introduced = false)
    {
        introduced |= move is TravelTransition or TripTransition;
        if (slide.Story > 0)
        {
            return slide.About is not { } about || introduced || move is FaceToFaceTransition ? null : About(about);
        }
        if (slide.Place is not { } place || PlaceText(place) is not { } text)
            return null;
        var isNew = IsNewPlace(_told, place);
        if (isNew)
            _told = place;
        return !isNew || introduced || move is WashingLineTransition { ShowPlaces: true } ? null : new StoryCaption(text, MonthText(slide.Taken, slide.Taken));
    }

    private StoryCaption? About(StoryAbout about)
    {
        var when = MonthText(about.From, about.To);
        return string.IsNullOrWhiteSpace(about.Title) ? when is null ? null : new StoryCaption(when, null) : new StoryCaption(about.Title.Trim(), when);
    }

    /// <summary>Whether <paramref name="place"/> has another name than <paramref name="before"/> and isn't next to it.</summary>
    public static bool IsNewPlace(SlidePlace? before, SlidePlace place) =>
        before is null ||
        (AmbientPlanner.CityChanged(before, place) && Discover.Highlights.DistanceKm(before.Position, place.Position) >= SamePlaceKm);

    /// <summary>"Antalya, Turkey", or only the part that is known; null when neither is.</summary>
    public static string? PlaceText(SlidePlace? place)
    {
        var parts = new[] { place?.Name, place?.CountryName }.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim())
            .Distinct(StringComparer.CurrentCultureIgnoreCase).ToList();
        return parts.Count == 0 ? null : string.Join(", ", parts);
    }

    /// <summary>"July 2019" for one month, "2019" for one year, "2015 – 2024" for several; null without dates.</summary>
    public string? MonthText(DateTime? from, DateTime? to)
    {
        if ((from ?? to) is not { } a || (to ?? from) is not { } b)
            return null;
        if (a.Year != b.Year)
            return $"{a.Year} – {b.Year}";
        return a.Month == b.Month ? a.ToString("Y", culture) : a.Year.ToString(CultureInfo.InvariantCulture);
    }
}

/// <summary>When a caption fades in and out, shared by the player and the saved video.</summary>
public static class CaptionTiming
{
    public const double FadeIn = 0.35, FadeOut = 0.4;

    /// <summary>A caption is gone after this long, even when the photo stays.</summary>
    public const double MaxShown = 5;

    /// <summary>A photo that rests shorter than this gets no caption: nobody could read it.</summary>
    public const double MinShown = 1.5;

    /// <summary>When the fade out starts, in seconds after the photo came to rest.</summary>
    public static double OutAt(double hold) => Math.Max(0, Math.Min(hold - 0.1, MaxShown) - FadeOut);

    /// <summary>How visible the caption is <paramref name="t"/> seconds after the photo came to rest.</summary>
    public static double Alpha(double t, double hold) =>
        t <= 0 ? 0 : Math.Min(Math.Clamp(t / FadeIn, 0, 1), 1 - Math.Clamp((t - OutAt(hold)) / FadeOut, 0, 1));

    /// <summary>Which still or moving part of its time the caption is in: two frames of the same even phase look the same.</summary>
    public static int Phase(double t, double hold)
    {
        var o = OutAt(hold);
        return t <= 0 ? 0 : t >= o + FadeOut ? 4 : t >= o ? 3 : t >= FadeIn ? 2 : 1;
    }
}
