using PhotoGallery.Core.Discover;
using PhotoGallery.Core.Faces;
using PhotoGallery.Core.Slideshow;

namespace PhotoGallery.Core.Tests;

public class StoryShowTests
{
    private static readonly (string City, string Country, double Lat, double Lon)[] Places =
        [("Hamburg", "DE", 53.55, 9.99), ("Antalya", "TR", 36.9, 30.7), ("Izmir", "TR", 38.4, 27.1), ("Rome", "IT", 41.9, 12.5), ("Tokyo", "JP", 35.7, 139.7)];
    private static readonly string[] Names = ["Anna", "Ben", "Cleo", "Dan"];

    /// <summary>A library: at home most of the time, a two-week trip every year, a person on about half of the photos, a few videos.</summary>
    private static (List<Slide> Slides, List<(string? Name, IReadOnlyList<string> Paths)> Trips) Library(int count, int seed = 1)
    {
        var random = new Random(seed);
        var slides = new List<Slide>();
        var trips = new Dictionary<int, List<string>>();
        for (var i = 0; i < count; i++)
        {
            var year = 2015 + random.Next(10);
            var away = random.Next(5) < 2;
            var taken = away ? new DateTime(year, 7, 1).AddMinutes(random.Next(14 * 24 * 60)) : new DateTime(year, 1, 1).AddMinutes(random.Next(180 * 24 * 60));
            var p = Places[away ? 1 + year % 4 : 0];
            var faces = new List<SlideFace>();
            if (random.Next(2) == 0)
                faces.Add(new SlideFace(Names[random.Next(4)], new FaceBox(0.2, 0.2, 0.2, 0.3)));
            if (random.Next(4) == 0 && Names[random.Next(4)] is var second && faces.All(f => f.Name != second))
                faces.Add(new SlideFace(second, new FaceBox(0.6, 0.2, 0.1, 0.15)));
            var path = $"p{i}.jpg";
            if (away)
            {
                if (!trips.TryGetValue(year, out var trip))
                    trips[year] = trip = [];
                trip.Add(path);
            }
            slides.Add(new Slide(path, random.Next(30) == 0, taken, new SlidePlace(p.Lat, p.Lon, p.City, p.Country), Faces: faces, Country: p.Country));
        }
        return (slides, trips.Select(t => ((string?)$"Trip {t.Key}", (IReadOnlyList<string>)t.Value)).ToList());
    }

    private static List<List<Slide>> Stories(IReadOnlyList<Slide> show) =>
        show.GroupBy(s => s.Story).OrderBy(g => g.Key).Select(g => g.ToList()).ToList();

    private static IReadOnlyList<Slide> Play(int count, int minSlides, AmbientOptions? options = null, int seed = 1)
    {
        var (slides, trips) = Library(count, seed);
        return StoryShow.Order(slides, trips, PersonLinks.Of(slides), options ?? AmbientOptions.Default, new Random(seed), minSlides);
    }

    [Theory]
    [InlineData(AmbientOptions.Rarely)]
    [InlineData(AmbientOptions.Sometimes)]
    [InlineData(AmbientOptions.Often)]
    public void StoriesHaveTheLengthSetInSettingsAndRunInTimeOrder(int gap)
    {
        var options = new AmbientOptions(breakEvery: gap);
        var (min, max) = StoryShow.StoryLength(options);
        Assert.InRange(min, options.Gap.Min, options.Gap.Max);
        Assert.InRange(max, options.Gap.Min, options.Gap.Max);
        var stories = Stories(Play(600, 3000, options)).SkipLast(1).ToList();
        Assert.All(stories, s => Assert.InRange(s.Count, 1, max));
        Assert.True(stories.Count(s => s.Count >= min) > stories.Count * 0.95);
        Assert.All(stories, s => Assert.Equal(s.OrderBy(x => x.Taken).Select(x => x.Path), s.Select(x => x.Path)));
    }

    [Fact]
    public void PhotosOfAStoryShareAPersonAPlaceOrAMoment()
    {
        foreach (var story in Stories(Play(600, 3000)))
        {
            var person = Names.Any(n => story.All(s => s.Faces!.Any(f => f.Name == n)));
            var place = story.Select(s => s.Country).Distinct().Count() == 1;
            var moment = story[^1].Taken - story[0].Taken <= StoryShow.MomentSpan * 2;
            Assert.True(person || place || moment);
        }
    }

    [Fact]
    public void TheMoveLeadsToWhatTheNextStoryIsAbout()
    {
        var (slides, trips) = Library(600);
        var links = PersonLinks.Of(slides);
        var stories = Stories(StoryShow.Order(slides, trips, links, AmbientOptions.Default, new Random(5), 3000));
        var planner = new AmbientPlanner(links: links) { Chronological = false };
        var used = new Dictionary<string, int>();
        for (var i = 1; i < stories.Count; i++)
        {
            var (from, to) = (stories[i - 1][^1], stories[i][0]);
            Assert.All(stories[i].Skip(1), s => Assert.Null(s.Opens));
            used[to.Opens!] = used.GetValueOrDefault(to.Opens!) + 1;
            switch (to.Opens)
            {
                case AmbientOptions.FaceToFace:
                    var who = SlideFaces.Main(to)!.Name;
                    Assert.NotEqual(who, SlideFaces.Main(from)!.Name);
                    Assert.All(stories[i], s => Assert.Contains(s.Faces!, f => f.Name == who));
                    break;
                case AmbientOptions.Travel:
                    Assert.True(AmbientPlanner.IsFar(from, to));
                    break;
                case AmbientOptions.PhotoPile:
                    Assert.True((to.Taken!.Value - from.Taken!.Value).Duration() >= StoryShow.TimeJump);
                    break;
            }
            // The player really makes the planned move, and none inside the story.
            if (!from.IsVideo && !to.IsVideo)
                Assert.StartsWith(to.Opens!, planner.Choose(from, to, true, true).Key);
            for (var j = 1; j < stories[i].Count; j++)
                Assert.Equal("cut", planner.Choose(stories[i][j - 1], stories[i][j], true, true).Key);
        }
        // A good mix: each of the big moves comes regularly, the light table is the exception.
        foreach (var key in new[] { AmbientOptions.FaceToFace, AmbientOptions.Travel, AmbientOptions.PhotoPile })
            Assert.True(used.GetValueOrDefault(key) > stories.Count / 10, $"{key}: {used.GetValueOrDefault(key)} of {stories.Count}");
        Assert.True(used.GetValueOrDefault(AmbientOptions.LightTable) < stories.Count / 10);
    }

    [Fact]
    public void TheFirstSlideOfAStorySaysWhatItIsAbout()
    {
        foreach (var story in Stories(Play(600, 3000)))
        {
            Assert.All(story.Skip(1), s => Assert.Null(s.About));
            var about = story[0].About!;
            Assert.Equal((story[0].Taken, story[^1].Taken), (about.From, about.To));
            if (about.Title is { } title && Names.Contains(title))
                Assert.All(story, s => Assert.Contains(s.Faces!, f => f.Name == title));
            else if (about.Title is { } trip && trip.StartsWith("Trip "))
                Assert.Equal(trip, $"Trip {story[^1].Taken!.Value.Year}");
            else if (about.Title is { } place)
                Assert.All(story, s => Assert.Contains(s.Country!, place));
        }
    }

    [Theory]
    [InlineData(12)]
    [InlineData(40)]
    [InlineData(600)]
    public void EveryPhotoComesUpAndNoneComesAgainSoon(int count)
    {
        var show = Play(count, count * 6);
        Assert.Equal(count, show.Take(count * 2).Select(s => s.Path).Distinct().Count());
        var last = new Dictionary<string, int>();
        for (var i = 0; i < show.Count; i++)
        {
            if (last.TryGetValue(show[i].Path, out var before))
                Assert.True(i - before > Math.Min(StoryShow.MaxRest, count / 3) - 10 && i - before > 1, $"{show[i].Path} after {i - before}");
            last[show[i].Path] = i;
        }
    }

    [Fact]
    public void MovesSwitchedOffAreNotPlanned()
    {
        var off = new AmbientOptions([AmbientOptions.FaceToFace, AmbientOptions.Travel, AmbientOptions.PhotoPile]);
        Assert.DoesNotContain(Play(300, 1500, off), s => s.Opens is AmbientOptions.FaceToFace or AmbientOptions.Travel or AmbientOptions.PhotoPile);
    }

    [Fact]
    public void WorksWithoutPeoplePlacesOrTrips()
    {
        var start = new DateTime(2020, 1, 1);
        var slides = Enumerable.Range(0, 100).Select(i => new Slide($"p{i}.jpg", i % 2 == 0, i % 5 == 0 ? null : start.AddDays(i * 20))).ToList();
        var show = StoryShow.Order(slides, [], PersonLinks.None, AmbientOptions.Default, new Random(1), 1000);
        Assert.Equal(100, show.Select(s => s.Path).Distinct().Count());
    }

    [Fact]
    public void AFewPhotosAreJustShuffled()
    {
        var (slides, trips) = Library(5);
        var show = StoryShow.Order(slides, trips, PersonLinks.None, AmbientOptions.Default, new Random(1), 50);
        Assert.True(show.Count >= 50);
        Assert.All(show, s => Assert.Equal(0, s.Story));
        Assert.Empty(StoryShow.Order([], [], PersonLinks.None, AmbientOptions.Default, new Random(1)));
    }

    [Fact]
    public void ABigLibraryIsPlannedQuickly()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.True(Play(20000, EndlessShow.MinSlides).Count >= EndlessShow.MinSlides);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), clock.Elapsed.ToString());
    }
}
