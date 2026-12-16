using System.Globalization;
using PhotoGallery.Core.Localization;
using PhotoGallery.Core.Music;
using PhotoGallery.Core.Tagging;

namespace PhotoGallery.Core.Slideshow;

/// <summary>
/// The opening card of a slideshow: the album's cover (else a good photo of the show) behind the show's name,
/// the dates, and at the bottom the song that plays. Every line is optional; a card without a name is not shown.
/// </summary>
/// <param name="Title">The album's name, else the folder's name, else a short description made from the photos' tags.</param>
/// <param name="Dates">The day, or the first and last day, the photos were taken; null without dates.</param>
/// <param name="Song">The song's title, and its composer unless the song was made by the AI; null without music.</param>
/// <param name="CoverPath">The photo shown behind the text.</param>
public sealed record TitleCard(string Title, string? Dates, string? Song, string? CoverPath);

public static class TitleCards
{
    /// <summary>The share of the display width a card's title covers: at least this much, at most that much.</summary>
    public const double TitleMinShare = 0.20, TitleMaxShare = 0.40;

    /// <summary>
    /// How wide the card's title is laid out, for a title of <paramref name="naturalWidth"/> on one line at the
    /// base size: scaled up to a fifth of the display, and at most two fifths (longer titles wrap).
    /// </summary>
    public static double TitleWidth(double naturalWidth, double displayWidth) =>
        Math.Clamp(naturalWidth, displayWidth * TitleMinShare, displayWidth * TitleMaxShare);

    /// <summary>
    /// Builds the card for a show. <paramref name="name"/> is the album's or folder's name when there is one;
    /// <paramref name="cover"/> the album's cover when it has one and is among the slides' photos' folder.
    /// </summary>
    public static TitleCard? Build(IReadOnlyList<Slide> slides, string? name, string? cover, Song? firstSong, CultureInfo? culture = null)
    {
        if (slides.Count == 0)
            return null;
        culture ??= CultureInfo.CurrentCulture;
        var title = !string.IsNullOrWhiteSpace(name) ? name!.Trim() : Describe(slides);
        if (string.IsNullOrWhiteSpace(title))
            return null;
        var coverPath = cover is { Length: > 0 } && File.Exists(cover) ? cover : PickPhoto(slides);
        return new TitleCard(title, DateText(slides.Where(s => s.Taken is not null).Select(s => s.Taken!.Value), culture),
                             SongText(firstSong), coverPath);
    }

    /// <summary>A good photo of the show when the album has no cover: the middle photo (never a video).</summary>
    public static string? PickPhoto(IReadOnlyList<Slide> slides)
    {
        var photos = slides.Where(s => !s.IsVideo).ToList();
        return photos.Count == 0 ? null : photos[photos.Count / 2].Path;
    }

    /// <summary>"Beach, sunset and mountains": the tags most photos have (the image-to-text model's tags included), up to three.</summary>
    public static string? Describe(IReadOnlyList<Slide> slides, int max = 3)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var slide in slides)
        {
            if (slide.Tags is null)
                continue;
            foreach (var tag in slide.Tags.Select(AutoTags.Label).Where(t => t.Length > 1 && !t.Contains('/')).Distinct(StringComparer.OrdinalIgnoreCase))
                counts[tag] = counts.GetValueOrDefault(tag) + 1;
        }
        var top = counts.Where(kv => kv.Value * 5 >= slides.Count) // on at least a fifth of the photos
            .OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Take(max).Select(kv => kv.Key).ToList();
        if (top.Count == 0)
            return null;
        var text = top.Count == 1 ? top[0] : string.Join(", ", top.Take(top.Count - 1)) + " " + Strings.Tr("and") + " " + top[^1];
        return char.ToUpper(text[0], CultureInfo.CurrentCulture) + text[1..];
    }

    /// <summary>"12 March 2024", "3–7 March 2024", "28 Feb – 3 Mar 2024" or "28 Dec 2023 – 3 Jan 2024"; null without dates.</summary>
    public static string? DateText(IEnumerable<DateTime> dates, CultureInfo culture)
    {
        var sorted = dates.OrderBy(d => d).ToList();
        if (sorted.Count == 0)
            return null;
        // A few stray photos long before or after the trip don't stretch the span: drop the outer 2 % of 50 or more.
        if (sorted.Count >= 50)
        {
            var cut = sorted.Count / 50;
            sorted = sorted[cut..^cut];
        }
        var from = sorted[0].Date;
        var to = sorted[^1].Date;
        if (from == to)
            return from.ToString("d MMMM yyyy", culture);
        if (from.Year == to.Year && from.Month == to.Month)
            return $"{from.Day}–{to.ToString("d MMMM yyyy", culture)}";
        if (from.Year == to.Year)
            return $"{from.ToString("d MMM", culture)} – {to.ToString("d MMM yyyy", culture)}";
        return $"{from.ToString("d MMM yyyy", culture)} – {to.ToString("d MMM yyyy", culture)}";
    }

    /// <summary>"Title · Composer" for public-domain and own songs; just the title for the AI's (Lyria) songs.</summary>
    public static string? SongText(Song? song)
    {
        if (song is null || string.IsNullOrWhiteSpace(song.Title))
            return null;
        var showComposer = song.Source != MusicSources.Lyria && !string.IsNullOrWhiteSpace(song.Composer);
        return showComposer ? $"{song.Title.Trim()} · {song.Composer.Trim()}" : song.Title.Trim();
    }
}
