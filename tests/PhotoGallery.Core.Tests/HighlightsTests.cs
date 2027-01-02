using PhotoGallery.Core.Discover;
using PhotoGallery.Core.Faces;
using PhotoGallery.Core.Library;
using PhotoGallery.Core.Metadata;

namespace PhotoGallery.Core.Tests;

/// <summary>The Discover page's highlights (DS-1), on a made-up library: home in Hamburg, trips to Lisbon and Iceland.</summary>
public sealed class HighlightsTests
{
    private static readonly GeoPosition Hamburg = new(53.55, 9.99);
    private static readonly GeoPosition Lisbon = new(38.72, -9.14);
    private static readonly GeoPosition Reykjavik = new(64.15, -21.94);
    private static readonly GeoPosition Lubeck = new(53.87, 10.69); // about 55 km from Hamburg

    private static int s_count;

    private static IndexedPhoto Photo(DateTime taken, int rating = 0, GeoPosition? at = null, string? city = null, string? country = null,
                                      bool flagged = false, bool rejected = false, string[]? people = null, TimeSpan? offset = null)
    {
        var n = ++s_count;
        return new IndexedPhoto
        {
            Path = $@"C:\Photos\{n:D5}.jpg",
            Folder = @"C:\Photos",
            DateTaken = new DateTaken(taken, offset),
            Rating = rating,
            Flagged = flagged,
            Rejected = rejected,
            Location = at,
            Place = city is null && country is null ? null : new PlaceName { City = city, Country = country },
            People = (people ?? []).Select(name => new PersonTag(name, new FaceBox(0.1, 0.1, 0.2, 0.2))).ToList(),
        };
    }

    /// <summary>Home photos in many months of two years, so Hamburg is home.</summary>
    private static List<IndexedPhoto> HomeLife()
    {
        var list = new List<IndexedPhoto>();
        for (var month = 0; month < 24; month++)
            list.Add(Photo(new DateTime(2023, 1, 10).AddMonths(month), 1, Hamburg, "Hamburg", "Germany"));
        return list;
    }

    [Fact]
    public void AutomaticWidensFromFiveStarsUntilThereAreEnoughPhotos()
    {
        static List<IndexedPhoto> Rated(int rating, int count) =>
            Enumerable.Range(0, count).Select(i => Photo(new DateTime(2024, 1, 1).AddHours(i), rating)).ToList();
        StarLevel Level(params List<IndexedPhoto>[] sets) => Highlights.LevelFor(sets.SelectMany(x => x), Highlights.Automatic);

        Assert.Equal(new StarLevel(5), Level(Rated(5, 100), Rated(4, 50)));
        Assert.Equal(new StarLevel(4), Level(Rated(5, 60), Rated(4, 60), Rated(0, 500)));
        Assert.Equal(new StarLevel(3), Level(Rated(4, 50), Rated(3, 50)));
        Assert.Equal(new StarLevel(3, true), Level(Rated(5, 1), Rated(0, 120), Rated(1, 200)));
        Assert.Equal(StarLevel.All, Level(Rated(5, 1), Rated(2, 20)));
        Assert.Equal(new StarLevel(3), Highlights.LevelFor(Rated(5, 500), 3)); // a fixed minimum stays fixed
    }

    [Fact]
    public void AutomaticWidensATripAndAYearThatHaveNoBestPhotos()
    {
        var photos = HomeLife();
        photos.AddRange(Enumerable.Range(0, 120).Select(i => Photo(new DateTime(2024, 12, 20).AddMinutes(i), 5, Hamburg)));
        photos.AddRange(Enumerable.Range(0, 5).Select(i => Photo(new DateTime(2022, 6, 1).AddDays(i), 0, Lisbon)));

        var set = Highlights.Build(photos, new DateTime(2025, 1, 1), Highlights.Automatic);

        Assert.Equal(new StarLevel(5), set.Level);
        Assert.Equal(5, Assert.Single(set.Trips).Photos.Count);
        Assert.Equal(5, set.BestOfYear.Single(y => y.Year == 2022).Photos.Count);
    }

    [Fact]
    public void WithARatedLibraryOnlyUnratedFoldersAddUnratedPhotos()
    {
        var photos = HomeLife();
        photos.AddRange(Enumerable.Range(0, 120).Select(i => Photo(new DateTime(2024, 12, 20).AddMinutes(i), 5, Hamburg)));
        // 2022: a rated folder with many photos left unrated, and another folder nobody has rated yet
        photos.AddRange(Enumerable.Range(0, 30).Select(i => Photo(new DateTime(2022, 6, 1).AddHours(i), i < 2 ? 4 : 0, Lisbon)));
        var untouched = Enumerable.Range(0, 5).Select(i => Photo(new DateTime(2022, 6, 1, 12, 30, 0).AddDays(i), 0, Lisbon) with { Folder = @"C:\New" }).ToList();
        photos.AddRange(untouched);

        var set = Highlights.Build(photos, new DateTime(2025, 1, 1), Highlights.Automatic);

        Assert.Equal(7, set.BestOfYear.Single(y => y.Year == 2022).Photos.Count);
        var endless = set.EndlessPhotos();
        Assert.All(endless, p => Assert.True(p.Rating >= 3 || p.Folder == @"C:\New"));
        Assert.All(untouched, p => Assert.Contains(p, endless));
    }

    [Fact]
    public void WithFewRatingsTheEndlessShowTakesUnratedPhotos()
    {
        var photos = HomeLife();
        photos.AddRange(Enumerable.Range(0, 30).Select(i => Photo(new DateTime(2022, 6, 1).AddHours(i), 0, Lisbon)));

        var set = Highlights.Build(photos, new DateTime(2025, 1, 1), Highlights.Automatic);

        Assert.Contains(set.EndlessPhotos(), p => p.Rating == 0);
    }

    [Fact]
    public void HomeIsWhereThePhotosOfMostMonthsAre()
    {
        var photos = HomeLife();
        photos.AddRange(Enumerable.Range(0, 40).Select(i => Photo(new DateTime(2024, 6, 1).AddHours(i), 5, Lisbon)));
        var home = Assert.Single(Highlights.FindHomes(photos));
        Assert.True(Highlights.DistanceKm(home, Hamburg) < 5);
    }

    [Fact]
    public void HomePlaceIsNamedAfterTheTownAroundIt()
    {
        var photos = HomeLife();
        photos.AddRange(Enumerable.Range(0, 40).Select(i => Photo(new DateTime(2024, 6, 1).AddHours(i), 5, Lisbon, "Lisbon", "Portugal")));
        var home = Highlights.FindHomePlace(photos);
        Assert.NotNull(home);
        Assert.Equal("Hamburg", home!.Name);
        Assert.True(Highlights.DistanceKm(home.Position, Hamburg) < 5);
    }

    [Fact]
    public void NoPositionsNoHomePlace() => Assert.Null(Highlights.FindHomePlace([Photo(new DateTime(2024, 1, 1))]));

    [Fact]
    public void AFormerHomeCountsAsHomeToo()
    {
        var photos = HomeLife();
        for (var month = 0; month < 14; month++)
            photos.Add(Photo(new DateTime(2020, 1, 10).AddMonths(month), 1, Lisbon));
        Assert.Equal(2, Highlights.FindHomes(photos).Count);
    }

    [Fact]
    public void TripsAreRunsAwayFromHomeNamedAfterTheirPlace()
    {
        var photos = HomeLife();
        // Lisbon, 3 days in May 2024
        photos.AddRange(Enumerable.Range(0, 9).Select(i => Photo(new DateTime(2024, 5, 3, 10, 0, 0).AddHours(i * 7), 4, Lisbon, "Lisbon", "Portugal")));
        // Back home for a day, then Iceland in June
        photos.Add(Photo(new DateTime(2024, 5, 7, 12, 0, 0), 2, Hamburg));
        photos.AddRange(Enumerable.Range(0, 6).Select(i => Photo(new DateTime(2024, 6, 20, 9, 0, 0).AddDays(i), 3, Reykjavik, "Reykjavík", "Iceland")));
        var set = Highlights.Build(photos, new DateTime(2026, 12, 12));
        Assert.Equal(["Reykjavík", "Lisbon"], set.Trips.Select(t => t.Name));
        Assert.Equal(6, set.Trips[0].Days);
        Assert.Equal(9, set.Trips[1].Photos.Count);
        Assert.Equal(["Portugal"], set.Trips[1].Countries);
    }

    [Fact]
    public void ShortOutingsNearHomeAreNoTrips()
    {
        var photos = HomeLife();
        // An afternoon in Lübeck (55 km away): no trip. A weekend there is one.
        photos.AddRange(Enumerable.Range(0, 5).Select(i => Photo(new DateTime(2024, 3, 2, 13, 0, 0).AddMinutes(i * 30), 4, Lubeck, "Lübeck", "Germany")));
        Assert.Empty(Highlights.Build(photos, new DateTime(2026, 1, 1)).Trips);
        photos.AddRange(Enumerable.Range(0, 3).Select(i => Photo(new DateTime(2024, 3, 3, 10, 0, 0).AddHours(i), 4, Lubeck, "Lübeck", "Germany")));
        Assert.Single(Highlights.Build(photos, new DateTime(2026, 1, 1)).Trips);
    }

    [Fact]
    public void ALongGapSplitsTripsAndPhotosWithoutPositionJoinTheirTrip()
    {
        var photos = HomeLife();
        photos.AddRange(Enumerable.Range(0, 4).Select(i => Photo(new DateTime(2024, 8, 1, 10, 0, 0).AddDays(i), 3, Lisbon, "Lisbon", "Portugal")));
        photos.Add(Photo(new DateTime(2024, 8, 2, 18, 0, 0), 5)); // camera without GPS, during the trip
        photos.Add(Photo(new DateTime(2024, 7, 30, 18, 0, 0), 5)); // camera at home, two days before
        photos.AddRange(Enumerable.Range(0, 4).Select(i => Photo(new DateTime(2024, 8, 10, 10, 0, 0).AddDays(i), 3, Lisbon, "Lisbon", "Portugal")));
        var trips = Highlights.Build(photos, new DateTime(2026, 1, 1)).Trips;
        Assert.Equal(2, trips.Count);
        Assert.Equal(5, trips[1].Photos.Count);
        Assert.Equal(new DateTime(2024, 8, 1), trips[1].From.Date);
    }

    [Fact]
    public void AMatchingFolderAlbumNamesTheTrip()
    {
        var photos = HomeLife();
        photos.AddRange(Enumerable.Range(0, 5).Select(i => Photo(new DateTime(2025, 6, 10, 10, 0, 0).AddDays(i), 4, Reykjavik, "Reykjavík", "Iceland")));
        AlbumSpan[] albums =
        [
            new(@"C:\Photos\2025", "All of 2025", new DateTime(2025, 1, 1), new DateTime(2025, 12, 31)),
            new(@"C:\Photos\Iceland", "Iceland with Mia", new DateTime(2025, 6, 9), new DateTime(2025, 6, 15)),
        ];
        var trip = Assert.Single(Highlights.Build(photos, new DateTime(2026, 1, 1), albums: albums).Trips);
        Assert.Equal("Iceland with Mia", trip.Name);
        Assert.Equal(@"C:\Photos\Iceland", trip.AlbumFolder);
    }

    [Fact]
    public void TripsWithoutHighlightsAreLeftOut()
    {
        var photos = HomeLife();
        photos.AddRange(Enumerable.Range(0, 5).Select(i => Photo(new DateTime(2025, 6, 10).AddDays(i), 2, Reykjavik)));
        Assert.Empty(Highlights.Build(photos, new DateTime(2026, 1, 1)).Trips);
        Assert.Single(Highlights.Build(photos, new DateTime(2026, 1, 1), minRating: 2).Trips);
    }

    [Fact]
    public void BestMeansStarsThenFlagsAndRejectsNeverShow()
    {
        var a = Photo(new DateTime(2024, 1, 1), 4);
        var b = Photo(new DateTime(2024, 1, 2), 5);
        var c = Photo(new DateTime(2024, 1, 3), 4, flagged: true);
        var rejected = Photo(new DateTime(2024, 1, 4), 5, rejected: true);
        var low = Photo(new DateTime(2024, 1, 5), 2);
        var year = Assert.Single(Highlights.Build([a, b, c, rejected, low], new DateTime(2026, 1, 1)).BestOfYear);
        Assert.Equal([a, b, c], year.Photos); // time order on the shelf
        Assert.Equal([b, c, a], Highlights.BestFirst([a, b, c]));
    }

    [Fact]
    public void AStackCountsOnceByItsBestPhoto()
    {
        var first = Photo(new DateTime(2024, 5, 1, 10, 0, 0), 3);
        var second = Photo(new DateTime(2024, 5, 1, 10, 0, 2), 5);
        var other = Photo(new DateTime(2024, 5, 2), 4);
        var set = Highlights.Build([first, second, other], new DateTime(2026, 1, 1),
                                   stackOf: p => p == first || p == second ? "stack" : null);
        Assert.Equal([second, other], set.BestOfYear[0].Photos);
        Assert.Equal(2, set.HighlightCount);
    }

    [Fact]
    public void BestOfYearSpreadsOverTheMonths()
    {
        var photos = new List<IndexedPhoto>();
        photos.AddRange(Enumerable.Range(0, 20).Select(i => Photo(new DateTime(2024, 7, 1).AddHours(i), 5))); // one big holiday
        photos.AddRange(Enumerable.Range(0, 11).Select(i => Photo(new DateTime(2024, 1, 15).AddMonths(i < 6 ? i : i + 1), 3)));
        var best = Highlights.BestOfYear(Highlights.BestFirst(photos), count: 12);
        var year = Assert.Single(best).Photos;
        Assert.Equal(12, year.Count);
        Assert.Equal(2, year.Count(p => p.DateTaken!.Value.Local.Month == 7));
    }

    [Fact]
    public void OnThisDayLooksAFewDaysEitherSideInEarlierYears()
    {
        var today = new DateTime(2026, 1, 2);
        var newYearsEve = Photo(new DateTime(2020, 12, 31, 23, 0, 0), 4);
        var lastYear = Photo(new DateTime(2025, 1, 4), 5);
        var thisYear = Photo(new DateTime(2026, 1, 1), 5);
        var farOff = Photo(new DateTime(2024, 1, 10), 5);
        var groups = Highlights.Build([newYearsEve, lastYear, thisYear, farOff], today).OnThisDay;
        Assert.Equal([1, 5], groups.Select(g => g.YearsAgo));
        Assert.Same(newYearsEve, groups[1].Photos[0]);
        Assert.Equal([lastYear, newYearsEve], Highlights.HeroPhotos(groups));
    }

    [Fact]
    public void LeapDayPhotosShowOnTheTwentyEighth()
    {
        var leap = Photo(new DateTime(2024, 2, 29), 4);
        var group = Assert.Single(Highlights.Build([leap], new DateTime(2025, 2, 28)).OnThisDay);
        Assert.Equal(1, group.YearsAgo);
    }

    [Fact]
    public void TheLastTwelveMonthsOfFavouritePeopleSurviveManyOlderTopRatedPhotos()
    {
        // Early January: nothing this year yet, and last year's photos with people are less rated than old ones.
        var photos = Enumerable.Range(0, Highlights.EnoughPhotos)
            .Select(i => Photo(new DateTime(2020, 6, 1).AddDays(i), rating: 5))
            .Append(Photo(new DateTime(2026, 8, 1), rating: 3, people: ["Mia"]))
            .Append(Photo(new DateTime(2026, 8, 2), rating: 2, people: ["Tom"]))
            .ToList();

        var set = Highlights.Build(photos, new DateTime(2027, 1, 2), Highlights.Automatic);

        Assert.Equal(["Tom", "Mia"], set.PeopleLastYear.Select(p => p.Name));
        Assert.Empty(Highlights.Build(photos, new DateTime(2027, 1, 2), 5).PeopleLastYear);
    }

    [Fact]
    public void FavouritePeopleAreThoseInMostHighlights()
    {
        var photos = new[]
        {
            Photo(new DateTime(2025, 3, 1), 4, people: ["Mia", "Tom"]),
            Photo(new DateTime(2025, 4, 1), 5, people: ["Mia"]),
            Photo(new DateTime(2020, 4, 1), 5, people: ["Tom"]),
            Photo(new DateTime(2020, 5, 1), 5, people: ["Tom"]),
            Photo(new DateTime(2025, 6, 1), 1, people: ["Ann"]), // too few stars
        };
        var set = Highlights.Build(photos, new DateTime(2025, 12, 1));
        Assert.Equal(["Tom", "Mia"], set.People.Select(p => p.Name));
        Assert.Equal(["Mia", "Tom"], set.PeopleLastYear.Select(p => p.Name));
        Assert.Equal(5, set.People[1].Photos[0].Rating); // best first
    }

    [Fact]
    public void DestinationsRankByTripsAndDaysNotPhotoCount()
    {
        var photos = HomeLife();
        // One long shoot in Lisbon (60 photos, one day) and two short trips to Reykjavík.
        photos.AddRange(Enumerable.Range(0, 60).Select(i => Photo(new DateTime(2024, 5, 3, 8, 0, 0).AddMinutes(i * 5), 4, Lisbon, "Lisbon", "Portugal")));
        photos.AddRange(Enumerable.Range(0, 3).Select(i => Photo(new DateTime(2024, 6, 1).AddDays(i), 4, Reykjavik, "Reykjavík", "Iceland")));
        photos.AddRange(Enumerable.Range(0, 3).Select(i => Photo(new DateTime(2024, 9, 1).AddDays(i), 4, Reykjavik, "Reykjavík", "Iceland")));
        var set = Highlights.Build(photos, new DateTime(2026, 1, 1));
        Assert.Equal(["Iceland", "Portugal"], set.Countries.Select(c => c.Name));
        Assert.Equal(2, set.Countries[0].Trips);
        Assert.Equal(6, set.Countries[0].Days);
        Assert.Equal(["Reykjavík", "Lisbon"], set.Cities.Select(c => c.Name));
        Assert.DoesNotContain(set.Countries, c => c.Name == "Germany"); // home is no destination
    }

    [Fact]
    public void TimeZonesKeepTheOrderOfCamerasInDifferentZones()
    {
        var photos = HomeLife();
        // Phone in Lisbon time with offset, camera still on German time without offset: same trip.
        photos.AddRange(Enumerable.Range(0, 3).Select(i => Photo(new DateTime(2024, 5, 3, 10, 0, 0).AddDays(i), 4, Lisbon, "Lisbon", "Portugal", offset: TimeSpan.FromHours(1))));
        photos.Add(Photo(new DateTime(2024, 5, 4, 12, 0, 0), 4));
        var trip = Assert.Single(Highlights.Build(photos, new DateTime(2026, 1, 1)).Trips);
        Assert.Equal(4, trip.Photos.Count);
    }

    [Fact]
    public void AnEmptyLibraryHasNoHighlights()
    {
        var set = Highlights.Build([], new DateTime(2026, 1, 1));
        Assert.Equal(0, set.HighlightCount);
        Assert.Empty(set.Trips);
        Assert.Empty(set.Homes);
    }
}
