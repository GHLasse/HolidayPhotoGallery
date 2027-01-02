using System.Text.Json;
using PhotoGallery.Core.Geocoding;
using PhotoGallery.Core.Slideshow;

namespace PhotoGallery.Core.Music;

/// <summary>
/// Something a show is about, with the words that name it in any of the app's languages: a place (<paramref name="Theme"/>
/// null) or a theme of the photos' tags. <paramref name="Share"/> is the share of the photos it covers.
/// </summary>
public sealed record ShowSubject(IReadOnlyList<string> Words, double Boost, double Share, string? Theme = null);

/// <summary>
/// The places and themes of a show, which song names are searched for. A place must cover a quarter of the placed photos
/// (the home country and its continent don't count, its cities do); a theme a fifth of all photos.
/// </summary>
public static class ShowSubjects
{
    public const double CityBoost = 0.30, CountryBoost = 0.20, StateBoost = 0.20, ThemeBoost = 0.20, RegionBoost = 0.15;
    public const double PlaceShare = 0.25, ThemeShare = 0.20;

    private sealed record City(string Country, string[] Names);

    private sealed record Region(string[] Names, HashSet<string> Countries);

    private sealed record Theme(string Id, string[] Words, string[] Tags);

    private sealed record Words(City[] Cities, Dictionary<string, string[]> Peoples, Region[] Regions, Theme[] Themes);

    private static readonly Lazy<Words> Data = new(Load);

    public static IReadOnlyList<ShowSubject> Of(IReadOnlyList<Slide> slides, string? homeCountry)
    {
        var subjects = new List<ShowSubject>();
        if (slides.Count == 0)
            return subjects;
        var data = Data.Value;

        var placed = slides.Where(s => s.Place is not null || !string.IsNullOrEmpty(s.Country)).ToList();
        if (placed.Count > 0)
        {
            foreach (var (city, share, country) in Dominant(placed, s => s.Place?.City))
            {
                var words = data.Cities.Where(c => (country is null || c.Country == country) && c.Names.Contains(city, StringComparer.OrdinalIgnoreCase))
                    .SelectMany(c => c.Names).Prepend(city).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                subjects.Add(new ShowSubject(words, CityBoost, share));
            }
            foreach (var (state, share, _) in Dominant(placed, s => s.Place?.State))
                subjects.Add(new ShowSubject([state], StateBoost, share));

            var countries = placed.Where(s => !string.IsNullOrEmpty(s.Country) && !string.Equals(s.Country, homeCountry, StringComparison.OrdinalIgnoreCase))
                .Select(s => s.Country!.ToUpperInvariant()).ToList();
            foreach (var group in countries.GroupBy(c => c))
            {
                var share = (double)group.Count() / placed.Count;
                if (share < PlaceShare)
                    continue;
                var words = new[] { "en", "de", "es", "ar", "zh-Hans", "local" }
                    .Select(language => Countries.Name(group.Key, language)).OfType<string>()
                    .Concat(data.Peoples.GetValueOrDefault(group.Key) ?? [])
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                subjects.Add(new ShowSubject(words, CountryBoost, share));
            }
            foreach (var region in data.Regions)
            {
                var share = (double)countries.Count(region.Countries.Contains) / placed.Count;
                if (share >= PlaceShare)
                    subjects.Add(new ShowSubject(region.Names, RegionBoost, share));
            }
        }

        foreach (var theme in data.Themes)
        {
            var share = (double)slides.Count(s => s.Tags?.Any(t => MusicChooser.Matches(t, theme.Tags)) == true) / slides.Count;
            if (share >= ThemeShare)
                subjects.Add(new ShowSubject(theme.Words, ThemeBoost, share, theme.Id));
        }
        return subjects;
    }

    /// <summary>Names that cover enough of the placed photos, with their share and the country they are mostly in.</summary>
    private static IEnumerable<(string Name, double Share, string? Country)> Dominant(IReadOnlyList<Slide> placed, Func<Slide, string?> name)
        => placed.Where(s => !string.IsNullOrWhiteSpace(name(s)))
            .GroupBy(s => name(s)!.Trim(), StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() >= PlaceShare * placed.Count)
            .Select(g => (g.Key, (double)g.Count() / placed.Count, g.Select(s => s.Country?.ToUpperInvariant()).FirstOrDefault(c => !string.IsNullOrEmpty(c))));

    private static Words Load()
    {
        using var stream = typeof(ShowSubjects).Assembly.GetManifestResourceStream("PhotoGallery.Core.Music.songwords.json")
            ?? throw new InvalidOperationException("songwords.json is missing from the build.");
        using var doc = JsonDocument.Parse(stream);
        static string[] Strings(JsonElement e) => e.EnumerateArray().Select(v => v.GetString()!).ToArray();
        var root = doc.RootElement;
        return new Words(
            root.GetProperty("cities").EnumerateArray().Select(c => new City(c.GetProperty("c").GetString()!, Strings(c.GetProperty("n")))).ToArray(),
            root.GetProperty("peoples").EnumerateObject().ToDictionary(p => p.Name, p => Strings(p.Value)),
            root.GetProperty("regions").EnumerateArray().Select(r => new Region(Strings(r.GetProperty("n")), [.. Strings(r.GetProperty("c"))])).ToArray(),
            root.GetProperty("themes").EnumerateArray().Select(t => new Theme(t.GetProperty("id").GetString()!, Strings(t.GetProperty("words")), Strings(t.GetProperty("tags")))).ToArray());
    }
}
