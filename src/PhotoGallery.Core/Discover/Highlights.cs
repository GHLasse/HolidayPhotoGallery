using PhotoGallery.Core.Library;
using PhotoGallery.Core.Metadata;

namespace PhotoGallery.Core.Discover;

/// <summary>Photos from earlier years taken around today's date, "1 year ago", "7 years ago".</summary>
/// <param name="Photos">Best first.</param>
public sealed record OnThisDayGroup(int YearsAgo, IReadOnlyList<IndexedPhoto> Photos);

/// <summary>A trip found from the photos' dates and places: a run of days away from home.</summary>
/// <param name="Name">The album's name when a folder album matches the trip, else the place most photos were taken in; null with no place known.</param>
/// <param name="AlbumFolder">The folder album that gave the trip its name, if any.</param>
/// <param name="Photos">The trip's highlights in time order (rejected, too few stars and repeated similar shots left out).</param>
/// <param name="Cover">The trip's best photo.</param>
/// <param name="Countries">The countries visited, most photos first.</param>
public sealed record Trip(string? Name, string? AlbumFolder, DateTime From, DateTime To, IReadOnlyList<IndexedPhoto> Photos,
                          IndexedPhoto Cover, IReadOnlyList<string> Countries)
{
    /// <summary>Calendar days from the first photo to the last, both counted.</summary>
    public int Days => (To.Date - From.Date).Days + 1;
}

/// <summary>The best photos of one year, spread over its months.</summary>
/// <param name="Photos">In time order.</param>
public sealed record YearBest(int Year, IReadOnlyList<IndexedPhoto> Photos);

/// <summary>Someone named in the highlights, with the photos they are in.</summary>
/// <param name="Photos">Best first.</param>
public sealed record FavouritePerson(string Name, IReadOnlyList<IndexedPhoto> Photos);

/// <summary>A country or city ranked by the trips that went there and the days spent there.</summary>
/// <param name="City">Null for a country.</param>
/// <param name="Photos">Its highlights, best first; empty when no photo there has enough stars.</param>
public sealed record Destination(string Country, string? City, int Trips, int Days, IReadOnlyList<IndexedPhoto> Photos)
{
    public string Name => City ?? Country;
}

/// <summary>A folder album as far as trips care: its name and the dates of its photos.</summary>
public sealed record AlbumSpan(string Folder, string Name, DateTime From, DateTime To);

/// <summary>Everything the Discover page shows (DS-1), worked out at once from the index.</summary>
public sealed record HighlightSet(
    IReadOnlyList<OnThisDayGroup> OnThisDay,
    IReadOnlyList<Trip> Trips,
    IReadOnlyList<YearBest> BestOfYear,
    IReadOnlyList<FavouritePerson> People,
    IReadOnlyList<FavouritePerson> PeopleLastYear,
    IReadOnlyList<Destination> Countries,
    IReadOnlyList<Destination> Cities,
    IReadOnlyList<GeoPosition> Homes,
    int HighlightCount,
                                  StarLevel Level = default)
{
    public static readonly HighlightSet Empty = new([], [], [], [], [], [], [], [], 0);

    /// <summary>Every highlight on the page once (by path), for the endless show.</summary>
    public IReadOnlyList<IndexedPhoto> AllPhotos() =>
        OnThisDay.SelectMany(g => g.Photos)
            .Concat(Trips.SelectMany(t => t.Photos))
            .Concat(BestOfYear.SelectMany(y => y.Photos))
            .Concat(People.SelectMany(p => p.Photos))
            .Concat(PeopleLastYear.SelectMany(p => p.Photos))
            .Concat(Countries.SelectMany(d => d.Photos))
            .Concat(Cities.SelectMany(d => d.Photos))
            .DistinctBy(p => p.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>
    /// What the endless show plays. Where the library has enough rated photos, nothing below three stars or the fewest
    /// stars asked for, except unrated photos from folders nobody has rated yet.
    /// </summary>
    public IReadOnlyList<IndexedPhoto> EndlessPhotos() =>
        Level.Unrated ? AllPhotos()
        : AllPhotos().Where(p => p.Rating <= 0 ? !RatedFolders.Contains(p.Folder)
                                               : p.Rating >= Math.Min(Level.MinRating, Highlights.DefaultMinRating)).ToList();

    /// <summary>The folders with at least one rated photo.</summary>
    public IReadOnlySet<string> RatedFolders { get; init; } = new HashSet<string>();
}

/// <summary>
/// The highlights of the Discover page (DS-1): On this day, trips, best of each year, favourite people and top
/// destinations. The rules (Lasse's concept, 2026-12-07):
/// <list type="bullet">
/// <item>a highlight is a photo with at least the minimum number of stars (Settings, 3 by default); flags only put
/// a photo ahead of others with the same stars; there is no AI "best photo" score;</item>
/// <item>rejected photos never appear, and one stack of similar shots counts once (its best photo);</item>
/// <item>private photos never get here outside private mode: the index leaves them out of every search, so people
/// and places only seen in them are left out too;</item>
/// <item>everything is worked out in memory from the index, nothing is written to the photos or sent anywhere;
/// trips and home are found again whenever the page is built, so there is nothing to keep in step.</item>
/// </list>
/// </summary>
/// <summary>Which photos count as highlights by their stars: at least <see cref="MinRating"/>, plus unrated ones if <see cref="Unrated"/>.</summary>
public readonly record struct StarLevel(int MinRating, bool Unrated = false)
{
    /// <summary>The widening steps of automatic mode: 5 stars, then 4 up, 3 up, 3 up with unrated, everything.</summary>
    public static readonly IReadOnlyList<StarLevel> Steps = [new(5), new(4), new(3), new(3, true), new(1, true)];

    public static StarLevel All => Steps[^1];

    public bool Allows(int rating) => rating >= MinRating || (Unrated && rating <= 0);

    /// <summary>The first step that yields <paramref name="target"/> photos, or everything if none does.</summary>
    public static StarLevel Reaching(IEnumerable<IndexedPhoto> photos, int target)
    {
        var ratings = photos.Select(p => p.Rating).ToList();
        foreach (var step in Steps)
        {
            if (ratings.Count(step.Allows) >= target)
                return step;
        }
        return All;
    }
}

public static class Highlights
{
    public const int DefaultMinRating = 3;

    /// <summary>As a minimum rating: widen from 5 stars until there are enough photos.</summary>
    public const int Automatic = 0;

    /// <summary>Automatic mode stops widening once Discover has this many photos.</summary>
    public const int EnoughPhotos = 100;

    /// <summary>In automatic mode a year with fewer highlights than this widens on its own.</summary>
    public const int EnoughPerYear = 12;

    /// <summary>On this day looks this many days either side of today's date in earlier years.</summary>
    public const int OnThisDayWindow = 3;

    /// <summary>A gap longer than this between two photos away from home ends a trip.</summary>
    public static readonly TimeSpan TripGap = TimeSpan.FromDays(2);

    /// <summary>Photos within this distance of a home count as taken at home.</summary>
    public const double HomeRadiusKm = 50;

    /// <summary>A trip of a single day counts only this far from home: shorter outings aren't trips.</summary>
    public const double DayTripKm = 150;

    /// <summary>How many photos Best of year picks for each year.</summary>
    public const int YearCount = 36;

    /// <summary>The fewest photos a run away from home needs to be a trip.</summary>
    public const int MinTripPhotos = 3;

    public static HighlightSet Build(IReadOnlyList<IndexedPhoto> photos, DateTime today, int minRating = DefaultMinRating,
                                     Func<IndexedPhoto, string?>? stackOf = null, IReadOnlyList<AlbumSpan>? albums = null,
                                     IReadOnlyList<GeoPosition>? homes = null, IEnumerable<string>? hiddenPeople = null)
    {
        stackOf ??= _ => null;
        var hidden = new HashSet<string>((hiddenPeople ?? []).Select(n => n.Trim()), StringComparer.CurrentCultureIgnoreCase);
        var level = LevelFor(photos, minRating);
        var highlights = BestFirst(photos.Where(p => IsHighlight(p, level)));
        highlights = OncePerStack(highlights, stackOf);
        var kept = new HashSet<IndexedPhoto>(highlights, ReferenceEqualityComparer.Instance);
        homes ??= FindHomes(photos);
        var ratedFolders = photos.Where(p => p.Rating > 0).Select(p => p.Folder).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Func<IReadOnlyList<IndexedPhoto>, int, IReadOnlyList<IndexedPhoto>>? widen = minRating != Automatic ? null : (group, target) =>
        {
            // Where the library has enough rated photos, only folders nobody has rated yet may add unrated ones.
            if (!level.Unrated)
            {
                var allowed = group.Where(p => p.Rating > 0 || !ratedFolders.Contains(p.Folder)).ToList();
                if (allowed.Any(p => !p.Rejected))
                    group = allowed; // else nothing else to show on the shelf: the endless show still leaves them out
            }
            var own = StarLevel.Reaching(group, target);
            return OncePerStack(BestFirst(group.Where(p => IsHighlight(p, own))), stackOf);
        };
        var trips = FindTrips(photos, homes, kept, albums ?? [], widen);
        var (countries, cities) = TopDestinations(trips.All, kept);
        return new HighlightSet(
            OnThisDay(highlights, today),
            trips.WithHighlights,
            BestOfYear(widen is null ? highlights : WidenYears(photos, highlights, widen)),
            FavouritePeople(highlights, hidden: hidden),
            FavouritePeople(widen is null ? highlights : WidenRecent(photos, highlights, widen, today.Date.AddYears(-1), hidden),
                            since: today.Date.AddYears(-1), hidden: hidden),
            countries,
            cities,
            homes,
            highlights.Count,
            level) { RatedFolders = ratedFolders };
    }

    /// <summary>The stars a highlight needs: the fixed minimum, or with <see cref="Automatic"/> the first step with enough photos.</summary>
    public static StarLevel LevelFor(IEnumerable<IndexedPhoto> photos, int minRating) =>
        minRating != Automatic ? new StarLevel(Math.Clamp(minRating, 1, 5))
        : StarLevel.Reaching(photos.Where(p => !p.Rejected && p.DateTaken is not null), EnoughPhotos);

    /// <summary>The highlights, with years that have only a few of them at the overall level widened on their own.</summary>
    /// <summary>
    /// The highlights "Last 12 months" of favourite people is picked from. The star level is chosen over the whole
    /// library, so many well rated older photos could leave recent, less rated ones out: then those widen on their own.
    /// </summary>
    private static IReadOnlyList<IndexedPhoto> WidenRecent(IReadOnlyList<IndexedPhoto> photos, IReadOnlyList<IndexedPhoto> highlights,
        Func<IReadOnlyList<IndexedPhoto>, int, IReadOnlyList<IndexedPhoto>> widen, DateTime since, HashSet<string> hidden)
    {
        bool RecentWithPeople(IndexedPhoto p) =>
            p.DateTaken is { } taken && taken.Local >= since && p.People.Any(n => !hidden.Contains(n.Name.Trim()));
        return highlights.Count(RecentWithPeople) >= EnoughPerYear
            ? highlights
            : widen(photos.Where(p => !p.Rejected && RecentWithPeople(p)).ToList(), EnoughPerYear);
    }

    private static List<IndexedPhoto> WidenYears(IReadOnlyList<IndexedPhoto> photos, List<IndexedPhoto> highlights,
                                                 Func<IReadOnlyList<IndexedPhoto>, int, IReadOnlyList<IndexedPhoto>> widen)
    {
        var have = highlights.ToLookup(p => p.DateTaken!.Value.Local.Year);
        return BestFirst(photos.Where(p => !p.Rejected && p.DateTaken is not null)
                               .GroupBy(p => p.DateTaken!.Value.Local.Year)
                               .SelectMany(year => have[year.Key].Count() >= EnoughPerYear
                                                   ? have[year.Key] : widen(year.ToList(), EnoughPerYear)));
    }

    /// <summary>Whether a photo may appear in Discover at all.</summary>
    public static bool IsHighlight(IndexedPhoto photo, int minRating) =>
        IsHighlight(photo, new StarLevel(Math.Clamp(minRating, 1, 5)));

    public static bool IsHighlight(IndexedPhoto photo, StarLevel level) =>
        !photo.Rejected && level.Allows(photo.Rating) && photo.DateTaken is not null;

    /// <summary>Most stars first, then flagged, then the newest; photos before videos among equals.</summary>
    public static List<IndexedPhoto> BestFirst(IEnumerable<IndexedPhoto> photos) =>
        photos.OrderByDescending(p => p.Rating)
              .ThenByDescending(p => p.Flagged)
              .ThenBy(p => p.IsVideo)
              .ThenByDescending(p => p.DateTaken?.Local ?? DateTime.MinValue)
              .ThenBy(p => p.Path, StringComparer.OrdinalIgnoreCase)
              .ToList();

    /// <summary>Keeps the first photo of each stack of similar shots: given best first, that is the stack's best.</summary>
    public static List<IndexedPhoto> OncePerStack(IEnumerable<IndexedPhoto> bestFirst, Func<IndexedPhoto, string?> stackOf)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return bestFirst.Where(p => stackOf(p) is not { } key || seen.Add(key)).ToList();
    }

    // ---- On this day ----

    /// <summary>
    /// Highlights taken within <see cref="OnThisDayWindow"/> days of today's date in earlier years, by how many years
    /// ago, the latest year first. Around New Year a photo of 30 December counts for 2 January.
    /// </summary>
    public static IReadOnlyList<OnThisDayGroup> OnThisDay(IReadOnlyList<IndexedPhoto> bestFirst, DateTime today)
    {
        var groups = new SortedDictionary<int, List<IndexedPhoto>>();
        foreach (var photo in bestFirst)
        {
            var taken = photo.DateTaken!.Value.Local.Date;
            // The same date in this year, last year and next year: the nearest one decides.
            foreach (var shift in new[] { 0, -1, 1 })
            {
                var sameDay = SameDayIn(taken, today.Year + shift);
                if (Math.Abs((sameDay - today.Date).TotalDays) <= OnThisDayWindow)
                {
                    var ago = sameDay.Year - taken.Year;
                    if (ago >= 1)
                    {
                        if (!groups.TryGetValue(ago, out var list))
                            groups[ago] = list = [];
                        list.Add(photo);
                    }
                    break;
                }
            }
        }
        return groups.Select(g => new OnThisDayGroup(g.Key, g.Value)).ToList();
    }

    /// <summary>A date moved to another year; 29 February becomes 28 February outside leap years.</summary>
    private static DateTime SameDayIn(DateTime date, int year) =>
        new(year, date.Month, Math.Min(date.Day, DateTime.DaysInMonth(year, date.Month)));

    /// <summary>The few photos the hero cross-fades through: the best of each year first, then the next best.</summary>
    public static IReadOnlyList<IndexedPhoto> HeroPhotos(IReadOnlyList<OnThisDayGroup> groups, int count = 5)
    {
        var result = new List<IndexedPhoto>();
        for (var round = 0; result.Count < count; round++)
        {
            var added = false;
            foreach (var group in groups)
            {
                if (round < group.Photos.Count && result.Count < count)
                {
                    result.Add(group.Photos[round]);
                    added = true;
                }
            }
            if (!added)
                break;
        }
        return result;
    }

    // ---- Home and trips ----

    private const double CellDegrees = 0.25;

    /// <summary>
    /// Where home is: the area (about 25 km across) with photos in the most different months. Another area counts as
    /// a home too when it has at least half as many months and at least six, for example after a move.
    /// </summary>
    public static IReadOnlyList<GeoPosition> FindHomes(IEnumerable<IndexedPhoto> photos)
    {
        var cells = new Dictionary<(int, int), (HashSet<int> Months, double Lat, double Lon, int Count)>();
        foreach (var p in photos)
        {
            if (p.Location is not { IsValid: true } at || p.DateTaken is not { } taken)
                continue;
            var key = ((int)Math.Floor(at.Latitude / CellDegrees), (int)Math.Floor(at.Longitude / CellDegrees));
            if (!cells.TryGetValue(key, out var cell))
                cell = ([], 0, 0, 0);
            cell.Months.Add(taken.Local.Year * 12 + taken.Local.Month);
            cells[key] = (cell.Months, cell.Lat + at.Latitude, cell.Lon + at.Longitude, cell.Count + 1);
        }
        if (cells.Count == 0)
            return [];
        var most = cells.Values.Max(c => c.Months.Count);
        return cells.Values
            .Where(c => c.Months.Count == most || (c.Months.Count >= 6 && c.Months.Count * 2 >= most))
            .OrderByDescending(c => c.Months.Count)
            .Select(c => new GeoPosition(c.Lat / c.Count, c.Lon / c.Count))
            .ToList();
    }

    /// <summary>
    /// Home with a name for the Settings page and the flight from home: <see cref="FindHomes"/>' first area, called after
    /// the town most of the photos around it carry (null name when none has one).
    /// </summary>
    public static Slideshow.SlidePlace? FindHomePlace(IReadOnlyList<IndexedPhoto> photos)
    {
        var homes = FindHomes(photos);
        if (homes.Count == 0)
            return null;
        var home = homes[0];
        var name = photos
            .Where(p => p.Location is { IsValid: true } at && DistanceKm(home, at) <= HomeRadiusKm)
            .Select(p => p.Place?.City ?? p.Place?.State)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .GroupBy(n => n!)
            .OrderByDescending(g => g.Count())
            .FirstOrDefault()?.Key;
        return new Slideshow.SlidePlace(home.Latitude, home.Longitude, name);
    }

    /// <summary>Great-circle distance in kilometres.</summary>
    public static double DistanceKm(GeoPosition a, GeoPosition b)
    {
        const double earth = 6371;
        double Rad(double degrees) => degrees * Math.PI / 180;
        var dLat = Rad(b.Latitude - a.Latitude);
        var dLon = Rad(b.Longitude - a.Longitude);
        var h = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                Math.Cos(Rad(a.Latitude)) * Math.Cos(Rad(b.Latitude)) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 2 * earth * Math.Asin(Math.Min(1, Math.Sqrt(h)));
    }

    private enum Where { Home, Away, Unknown }

    /// <summary>When a photo was taken, comparable between cameras in different time zones where the offset is known.</summary>
    private static DateTime Moment(IndexedPhoto p) => p.DateTaken!.Value.Instant?.UtcDateTime ?? p.DateTaken!.Value.Local;

    internal sealed record FoundTrips(IReadOnlyList<(Trip Trip, IReadOnlyList<IndexedPhoto> All)> All, IReadOnlyList<Trip> WithHighlights);

    /// <summary>
    /// Trips: photos in time order, a run of photos away from home that a photo at home or a gap of more than
    /// <see cref="TripGap"/> ends. Photos without a position belong to the run they fall in. A run is a trip with at
    /// least <see cref="MinTripPhotos"/> photos over two days or more, or one day at least <see cref="DayTripKm"/>
    /// from home. Newest first.
    /// </summary>
    public static IReadOnlyList<Trip> FindTrips(IReadOnlyList<IndexedPhoto> photos, IReadOnlyList<GeoPosition> homes,
                                                Func<IndexedPhoto, bool> isHighlight, IReadOnlyList<AlbumSpan>? albums = null) =>
        FindTrips(photos, homes, new HashSet<IndexedPhoto>(photos.Where(isHighlight), ReferenceEqualityComparer.Instance), albums ?? []).WithHighlights;

    private static FoundTrips FindTrips(IReadOnlyList<IndexedPhoto> photos, IReadOnlyList<GeoPosition> homes,
                                        HashSet<IndexedPhoto> highlights, IReadOnlyList<AlbumSpan> albums,
                                        Func<IReadOnlyList<IndexedPhoto>, int, IReadOnlyList<IndexedPhoto>>? widen = null)
    {
        var all = new List<(Trip, IReadOnlyList<IndexedPhoto>)>();
        if (homes.Count == 0)
            return new FoundTrips(all, []);
        Where WhereIs(IndexedPhoto p) =>
            p.Location is not { IsValid: true } at ? Where.Unknown
            : homes.Any(h => DistanceKm(h, at) <= HomeRadiusKm) ? Where.Home : Where.Away;

        var dated = photos.Where(p => p.DateTaken is not null && !p.Rejected).OrderBy(Moment).ToList();
        var run = new List<(IndexedPhoto Photo, Where Where)>();
        void Close()
        {
            if (MakeTrip(run, homes, highlights, albums, widen) is { } trip)
                all.Add(trip);
            run.Clear();
        }
        foreach (var photo in dated)
        {
            var where = WhereIs(photo);
            if (where == Where.Home)
            {
                Close();
                continue;
            }
            if (run.Count > 0 && Moment(photo) - Moment(run[^1].Photo) > TripGap)
                Close();
            run.Add((photo, where));
        }
        Close();
        all.Reverse(); // newest first
        return new FoundTrips(all, all.Where(t => t.Item1.Photos.Count > 0).Select(t => t.Item1).ToList());
    }

    private static (Trip, IReadOnlyList<IndexedPhoto>)? MakeTrip(List<(IndexedPhoto Photo, Where Where)> run, IReadOnlyList<GeoPosition> homes,
                                                                 HashSet<IndexedPhoto> highlights, IReadOnlyList<AlbumSpan> albums,
                                                                 Func<IReadOnlyList<IndexedPhoto>, int, IReadOnlyList<IndexedPhoto>>? widen)
    {
        var first = run.FindIndex(r => r.Where == Where.Away);
        if (first < 0)
            return null;
        var last = run.FindLastIndex(r => r.Where == Where.Away);
        // Photos without a position before the first photo away (or after the last) count only on the same day:
        // the camera's photos at home the day before leaving aren't the trip.
        var firstDay = run[first].Photo.DateTaken!.Value.Local.Date;
        var lastDay = run[last].Photo.DateTaken!.Value.Local.Date;
        while (first > 0 && run[first - 1].Photo.DateTaken!.Value.Local.Date == firstDay)
            first--;
        while (last < run.Count - 1 && run[last + 1].Photo.DateTaken!.Value.Local.Date == lastDay)
            last++;
        var photos = run.GetRange(first, last - first + 1).Select(r => r.Photo).ToList();
        if (photos.Count < MinTripPhotos)
            return null;
        var from = photos.Min(p => p.DateTaken!.Value.Local);
        var to = photos.Max(p => p.DateTaken!.Value.Local);
        var farthest = photos.Where(p => p.Location is { IsValid: true })
                             .Max(p => homes.Min(h => DistanceKm(h, p.Location!.Value)));
        if (from.Date == to.Date && farthest < DayTripKm)
            return null;

        var countries = photos.Where(p => !string.IsNullOrWhiteSpace(p.Place?.Country))
                              .GroupBy(p => p.Place!.Country!.Trim(), StringComparer.OrdinalIgnoreCase)
                              .OrderByDescending(g => g.Count()).Select(g => g.Key).ToList();
        var album = AlbumFor(from, to, albums);
        var best = BestFirst(photos.Where(highlights.Contains));
        if (best.Count < MinTripPhotos && widen is not null)
            best = widen(photos, MinTripPhotos).ToList();
        var shown = best.OrderBy(p => p.DateTaken!.Value.Local).ToList();
        var cover = best.FirstOrDefault(p => !p.IsVideo) ?? best.FirstOrDefault() ?? photos[0];
        var trip = new Trip(album?.Name ?? PlaceNameOf(photos), album?.Folder, from, to, shown, cover, countries);
        return (trip, photos);
    }

    /// <summary>
    /// The folder album that covers most of a trip's days (at least half of them) without being much longer than
    /// the trip, such as "Iceland 2025" for a trip in Iceland; a yearly album doesn't name a week away.
    /// </summary>
    public static AlbumSpan? AlbumFor(DateTime from, DateTime to, IReadOnlyList<AlbumSpan> albums)
    {
        var days = (to.Date - from.Date).TotalDays + 1;
        AlbumSpan? best = null;
        var bestOverlap = 0.0;
        foreach (var album in albums)
        {
            var start = album.From.Date > from.Date ? album.From.Date : from.Date;
            var end = album.To.Date < to.Date ? album.To.Date : to.Date;
            var overlap = (end - start).TotalDays + 1;
            var albumDays = (album.To.Date - album.From.Date).TotalDays + 1;
            if (overlap * 2 >= days && albumDays <= days * 2 + 7 && overlap > bestOverlap)
                (best, bestOverlap) = (album, overlap);
        }
        return best;
    }

    /// <summary>
    /// A trip's name from its places: the city when most photos (60 %) were taken there, else the region, else the
    /// country, or the two countries with most photos.
    /// </summary>
    public static string? PlaceNameOf(IReadOnlyList<IndexedPhoto> photos)
    {
        var placed = photos.Where(p => p.Place is { IsEmpty: false }).Select(p => p.Place!).ToList();
        if (placed.Count == 0)
            return null;
        string? Dominant(Func<PlaceName, string?> part, double share = 0.6)
        {
            var top = placed.Select(part).Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!.Trim())
                            .GroupBy(s => s, StringComparer.OrdinalIgnoreCase)
                            .OrderByDescending(g => g.Count()).FirstOrDefault();
            return top is not null && top.Count() >= share * placed.Count ? top.Key : null;
        }
        if (Dominant(p => p.City) is { } city)
            return city;
        if (Dominant(p => p.State) is { } state)
            return state;
        if (Dominant(p => p.Country, 0.5) is { } country)
            return country;
        var two = placed.Select(p => p.Country).Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!.Trim())
                        .GroupBy(s => s, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count())
                        .Take(2).Select(g => g.Key).ToList();
        return two.Count == 0 ? null : string.Join(" · ", two);
    }

    // ---- Top destinations ----

    /// <summary>
    /// Countries and cities ranked by how many trips went there, then by the days spent there (not by photo count,
    /// so one long shoot doesn't win). Only trips count: home is no destination.
    /// </summary>
    internal static (IReadOnlyList<Destination> Countries, IReadOnlyList<Destination> Cities) TopDestinations(
        IReadOnlyList<(Trip Trip, IReadOnlyList<IndexedPhoto> All)> trips, HashSet<IndexedPhoto> highlights)
    {
        var countries = new Dictionary<string, Tally>(StringComparer.OrdinalIgnoreCase);
        var cities = new Dictionary<(string, string), Tally>(new PairComparer());
        for (var t = 0; t < trips.Count; t++)
        {
            foreach (var photo in trips[t].All)
            {
                if (photo.Place?.Country is not { Length: > 0 } country)
                    continue;
                country = country.Trim();
                var day = photo.DateTaken!.Value.Local.Date;
                Add(countries.TryGetValue(country, out var c) ? c : countries[country] = new Tally(country, null), t, day, photo);
                if (photo.Place.City is { Length: > 0 } city)
                {
                    var key = (country, city.Trim());
                    Add(cities.TryGetValue(key, out var ci) ? ci : cities[key] = new Tally(country, city.Trim()), t, day, photo);
                }
            }
        }
        void Add(Tally tally, int trip, DateTime day, IndexedPhoto photo)
        {
            tally.Trips.Add(trip);
            tally.Days.Add(day);
            if (highlights.Contains(photo))
                tally.Photos.Add(photo);
        }
        static IReadOnlyList<Destination> Rank(IEnumerable<Tally> tallies) =>
            tallies.OrderByDescending(t => t.Trips.Count).ThenByDescending(t => t.Days.Count)
                   .ThenBy(t => t.City ?? t.Country, StringComparer.CurrentCultureIgnoreCase)
                   .Select(t => new Destination(t.Country, t.City, t.Trips.Count, t.Days.Count, BestFirst(t.Photos)))
                   .ToList();
        return (Rank(countries.Values), Rank(cities.Values));
    }

    private sealed class Tally(string country, string? city)
    {
        public string Country { get; } = country;
        public string? City { get; } = city;
        public HashSet<int> Trips { get; } = [];
        public HashSet<DateTime> Days { get; } = [];
        public List<IndexedPhoto> Photos { get; } = [];
    }

    private sealed class PairComparer : IEqualityComparer<(string, string)>
    {
        public bool Equals((string, string) a, (string, string) b) =>
            StringComparer.OrdinalIgnoreCase.Equals(a.Item1, b.Item1) && StringComparer.OrdinalIgnoreCase.Equals(a.Item2, b.Item2);

        public int GetHashCode((string, string) pair) =>
            HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(pair.Item1), StringComparer.OrdinalIgnoreCase.GetHashCode(pair.Item2));
    }

    // ---- Best of year ----

    /// <summary>
    /// For each year (newest first), its <see cref="YearCount"/> best highlights, spread over the months: no month
    /// takes more than its share until every month has had its turn, so one big holiday doesn't fill the year.
    /// </summary>
    public static IReadOnlyList<YearBest> BestOfYear(IReadOnlyList<IndexedPhoto> bestFirst, int count = YearCount)
    {
        var result = new List<YearBest>();
        foreach (var year in bestFirst.GroupBy(p => p.DateTaken!.Value.Local.Year).OrderByDescending(g => g.Key))
        {
            var list = year.ToList(); // still best first
            var months = list.Select(p => p.DateTaken!.Value.Local.Month).Distinct().Count();
            var share = Math.Max(2, (int)Math.Ceiling((double)count / months));
            var perMonth = new int[13];
            var picked = new List<IndexedPhoto>();
            var skipped = new List<IndexedPhoto>();
            foreach (var photo in list)
            {
                if (picked.Count >= count)
                    break;
                var month = photo.DateTaken!.Value.Local.Month;
                if (perMonth[month] < share)
                {
                    perMonth[month]++;
                    picked.Add(photo);
                }
                else
                    skipped.Add(photo);
            }
            picked.AddRange(skipped.Take(count - picked.Count));
            result.Add(new YearBest(year.Key, picked.OrderBy(p => p.DateTaken!.Value.Local).ToList()));
        }
        return result;
    }

    // ---- Favourite people ----

    /// <summary>
    /// The people named in most highlights (since a date, or all time), most first; each with their highlights,
    /// best first.
    /// </summary>
    public static IReadOnlyList<FavouritePerson> FavouritePeople(IReadOnlyList<IndexedPhoto> bestFirst, DateTime? since = null, int max = 24,
                                                                IReadOnlySet<string>? hidden = null)
    {
        var byName = new Dictionary<string, List<IndexedPhoto>>(StringComparer.CurrentCultureIgnoreCase);
        foreach (var photo in bestFirst)
        {
            if (since is { } from && photo.DateTaken!.Value.Local < from)
                continue;
            foreach (var name in photo.People.Select(p => p.Name.Trim()).Where(n => n.Length > 0 && hidden?.Contains(n) != true).Distinct(StringComparer.CurrentCultureIgnoreCase))
            {
                if (!byName.TryGetValue(name, out var list))
                    byName[name] = list = [];
                list.Add(photo);
            }
        }
        return byName.OrderByDescending(p => p.Value.Count)
                     .ThenByDescending(p => p.Value.Max(x => x.DateTaken!.Value.Local))
                     .ThenBy(p => p.Key, StringComparer.CurrentCultureIgnoreCase)
                     .Take(max)
                     .Select(p => new FavouritePerson(p.Key, p.Value))
                     .ToList();
    }
}
