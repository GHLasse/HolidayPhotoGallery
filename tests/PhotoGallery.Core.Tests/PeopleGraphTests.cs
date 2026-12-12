using PhotoGallery.Core.Discover;
using PhotoGallery.Core.Faces;
using PhotoGallery.Core.Library;
using PhotoGallery.Core.Metadata;

namespace PhotoGallery.Core.Tests;

/// <summary>The people graph (DS-3): who appears together, by Lasse's rules of 2026-12-12, and its gravity layout.</summary>
public sealed class PeopleGraphTests
{
    private static int s_count;
    private static readonly DateTime Noon = new(2025, 7, 14, 12, 0, 0);

    private static IndexedPhoto Photo(string folder, DateTime? taken, params string[] people) => Photo(folder, taken, false, people);

    private static IndexedPhoto Photo(string folder, DateTime? taken, bool rejected, params string[] people)
    {
        var n = ++s_count;
        return new IndexedPhoto
        {
            Path = $@"{folder}\{n:D5}.jpg",
            Folder = folder,
            DateTaken = taken is { } t ? new DateTaken(t, null) : null,
            Rejected = rejected,
            People = people.Select(name => new PersonTag(name, new FaceBox(0.1, 0.1, 0.2, 0.2))).ToList(),
        };
    }

    private static PeopleTie? Tie(PeopleGraphData graph, string a, string b) => graph.Ties.FirstOrDefault(t => t.Joins(a) && t.Joins(b));

    [Fact]
    public void PeopleInOnePhotoAreTied_AndMorePhotosMakeAStrongerTie()
    {
        var photos = new List<IndexedPhoto>
        {
            Photo(@"C:\Trip", Noon, "Anna", "Ben"),
            Photo(@"C:\Trip", Noon.AddDays(1), "Anna", "Ben"),
            Photo(@"C:\Trip", Noon.AddDays(2), "Anna", "Ben"),
            Photo(@"C:\Trip", Noon.AddDays(3), "Anna", "Cleo"),
        };
        var graph = PeopleGraph.Build(photos);

        Assert.Equal(3, Tie(graph, "Anna", "Ben")!.Together);
        Assert.Equal(1, Tie(graph, "Anna", "Cleo")!.Together);
        Assert.Null(Tie(graph, "Ben", "Cleo"));
        Assert.True(Tie(graph, "Anna", "Ben")!.Strength > Tie(graph, "Anna", "Cleo")!.Strength);
        Assert.Equal("Anna", graph.People[0].Name);
        Assert.Equal(4, graph.People[0].Photos);
        Assert.Equal(graph.Ties[0], Tie(graph, "Anna", "Ben"));
    }

    [Fact]
    public void SameFolderAloneDoesNotTie_OnlyCloseInTime()
    {
        var photos = new List<IndexedPhoto>
        {
            Photo(@"C:\Trip", Noon, "Anna"),
            Photo(@"C:\Trip", Noon.AddMinutes(5), "Ben"),     // close in time: near each other
            Photo(@"C:\Trip", Noon.AddDays(2), "Cleo"),       // same folder, other day: nothing
            Photo(@"C:\Other", Noon.AddMinutes(2), "Dora"),   // same time, other folder: nothing
        };
        var graph = PeopleGraph.Build(photos);

        var near = Tie(graph, "Anna", "Ben")!;
        Assert.Equal(0, near.Together);
        Assert.Equal(1, near.Nearby);
        Assert.Equal(PeopleGraph.NearbyWeight, near.Strength, 6);
        Assert.Equal(2, near.NearbyPhotos.Count);
        Assert.Null(Tie(graph, "Anna", "Cleo"));
        Assert.Null(Tie(graph, "Anna", "Dora"));
        Assert.Single(graph.Ties);
    }

    [Fact]
    public void AMomentEndsAfterAGap_AndNeverRunsPastAnHour()
    {
        var photos = new List<IndexedPhoto>
        {
            Photo(@"C:\Trip", Noon, "Anna"),
            Photo(@"C:\Trip", Noon.AddMinutes(20), "Ben"), // gap of 20 minutes: a new moment
        };
        Assert.Empty(PeopleGraph.Build(photos).Ties);

        // A photo every 10 minutes for two hours: Anna at the start and Ben at the end are not one moment.
        var day = Enumerable.Range(0, 13).Select(i => Photo(@"C:\Party", Noon.AddMinutes(10 * i), i == 0 ? ["Anna"] : i == 12 ? ["Ben"] : [])).ToList();
        Assert.Empty(PeopleGraph.Build(day).Ties);
    }

    [Fact]
    public void BeingInOnePhotoIsNotCountedAgainAsNearby()
    {
        var photos = new List<IndexedPhoto>
        {
            Photo(@"C:\Trip", Noon, "Anna", "Ben"),
            Photo(@"C:\Trip", Noon.AddMinutes(1), "Anna"),
            Photo(@"C:\Trip", Noon.AddMinutes(2), "Ben"),
        };
        var tie = Tie(PeopleGraph.Build(photos), "Anna", "Ben")!;
        Assert.Equal(1, tie.Together);
        Assert.Equal(0, tie.Nearby);
        Assert.Equal(1.0, tie.Strength, 6);
    }

    [Fact]
    public void ThePhotosOfOneAlbumAreOneGroup_EvenInSubfolders()
    {
        var photos = new List<IndexedPhoto>
        {
            Photo(@"C:\Photos\Italy\Day 1", Noon, "Anna"),
            Photo(@"C:\Photos\Italy\Day 1\Phone", Noon.AddMinutes(3), "Ben"),
        };
        Assert.Empty(PeopleGraph.Build(photos).Ties); // two folders, no album

        var albums = PeopleGraph.AlbumOrFolder([@"C:\Photos\Italy"]);
        Assert.Equal(@"C:\Photos\Italy", albums(photos[1]));
        Assert.Single(PeopleGraph.Build(photos, groupOf: albums).Ties);
    }

    [Fact]
    public void BigGroupPhotosCountLess()
    {
        var crowd = Enumerable.Range(1, 20).Select(i => $"Guest {i}").ToArray();
        var photos = new List<IndexedPhoto>
        {
            Photo(@"C:\Wedding", Noon, crowd),
            Photo(@"C:\Home", Noon.AddDays(10), "Guest 1", "Guest 2"),
        };
        var graph = PeopleGraph.Build(photos);

        Assert.Equal(1.0, PeopleGraph.GroupWeight(PeopleGraph.BigGroup));
        Assert.True(PeopleGraph.GroupWeight(20) < 0.5);
        Assert.Equal(PeopleGraph.GroupWeight(20), Tie(graph, "Guest 3", "Guest 4")!.Strength, 6);
        Assert.Equal(1 + PeopleGraph.GroupWeight(20), Tie(graph, "Guest 1", "Guest 2")!.Strength, 6);
    }

    [Fact]
    public void AStackOfSimilarShotsCountsOnce()
    {
        var burst = Enumerable.Range(0, 5).Select(i => Photo(@"C:\Trip", Noon.AddSeconds(i), "Anna", "Ben")).ToList();
        var graph = PeopleGraph.Build(burst, stackOf: _ => "stack");
        var tie = Tie(graph, "Anna", "Ben")!;
        Assert.Equal(1, tie.Together);
        Assert.Equal(1.0, tie.Strength, 6);
        Assert.Equal(5, tie.TogetherPhotos.Count); // all of them still play
    }

    [Fact]
    public void RejectsAndHiddenPeopleNeverCount_AndNamesMatchWhateverTheCase()
    {
        var photos = new List<IndexedPhoto>
        {
            Photo(@"C:\Trip", Noon, true, "Anna", "Ben"),
            Photo(@"C:\Trip", Noon.AddDays(1), "Anna", "ben "),
            Photo(@"C:\Trip", Noon.AddDays(2), "Anna", "Ex"),
        };
        var graph = PeopleGraph.Build(photos, hidden: ["ex"]);

        Assert.Equal(1, Tie(graph, "Anna", "Ben")!.Together);
        Assert.DoesNotContain(graph.People, p => p.Name == "Ex");
        Assert.DoesNotContain(graph.Ties, t => t.Joins("Ex"));
        Assert.Equal(2, graph.People.Single(p => p.Name == "Anna").Photos);
    }

    [Fact]
    public void LimitKeepsTheTopPeopleAndStrongTies_AndDropsLonePeople()
    {
        var photos = new List<IndexedPhoto>();
        for (var i = 0; i < 5; i++)
            photos.Add(Photo(@"C:\Trip", Noon.AddDays(i), "Anna", "Ben"));
        photos.Add(Photo(@"C:\Trip", Noon.AddDays(10), "Anna", "Cleo"));
        photos.Add(Photo(@"C:\Trip", Noon.AddDays(20), "Solo"));
        var graph = PeopleGraph.Build(photos);

        Assert.Contains(graph.People, p => p.Name == "Solo");
        var all = graph.Limit(150);
        Assert.Equal(["Anna", "Ben", "Cleo"], all.People.Select(p => p.Name));
        var strong = graph.Limit(150, minShared: 2);
        Assert.Equal(["Anna", "Ben"], strong.People.Select(p => p.Name));
        Assert.Single(strong.Ties);
        Assert.Equal(2, graph.Limit(2).People.Count);
        Assert.Equal(2, graph.LinkedCount(minShared: 2));
    }

    [Fact]
    public void SharedPhotosPlayInTimeOrder()
    {
        var late = Photo(@"C:\Trip", Noon.AddDays(3), "Anna", "Ben");
        var early = Photo(@"C:\Trip", Noon, "Anna", "Ben");
        var tie = Tie(PeopleGraph.Build([late, early]), "Anna", "Ben")!;
        Assert.Equal([early, late], tie.PhotosInTimeOrder);
    }

    [Fact]
    public void ManyPhotosAreQuick()
    {
        var names = Enumerable.Range(0, 400).Select(i => $"Person {i}").ToArray();
        var photos = new List<IndexedPhoto>();
        for (var i = 0; i < 20000; i++)
        {
            var who = new[] { names[i % 400], names[(i * 7 + 3) % 400], names[(i * 13 + 5) % 400] }.Distinct().ToArray();
            photos.Add(Photo($@"C:\Year\{i / 500}", Noon.AddMinutes(i * 3), who));
        }
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var graph = PeopleGraph.Build(photos);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"took {watch.Elapsed}");
        Assert.Equal(400, graph.People.Count);
    }

    [Fact]
    public void HiddenPeopleLeaveDiscoversFavouritePeopleToo()
    {
        var photos = new List<IndexedPhoto>
        {
            Photo(@"C:\Trip", Noon, "Anna", "Ex") with { Rating = 5 },
            Photo(@"C:\Trip", Noon.AddDays(1), "Ex") with { Rating = 5 },
        };
        var set = Highlights.Build(photos, Noon.AddDays(30), hiddenPeople: ["ex"]);
        Assert.Equal(["Anna"], set.People.Select(p => p.Name));
    }

    // ---- The layout ----

    private static ForceLayout Layout(int count, params (int A, int B, double Weight)[] links) =>
        new(Enumerable.Repeat(24.0, count).ToList(), links);

    private static double Distance(ForceLayout layout, int a, int b) =>
        Math.Sqrt(Math.Pow(layout.X[a] - layout.X[b], 2) + Math.Pow(layout.Y[a] - layout.Y[b], 2));

    [Fact]
    public void LayoutSettles_StrongTiesSitCloser_AndNothingOverlaps()
    {
        // 0-1 a strong tie, 2-3 a weak one, 1-2 a weak bridge; 4 and 5 a separate pair.
        var layout = Layout(6, (0, 1, 20), (2, 3, 1), (1, 2, 1), (4, 5, 3));
        layout.Settle();

        Assert.True(layout.IsSettled);
        Assert.All(layout.X.Concat(layout.Y), v => Assert.True(double.IsFinite(v)));
        Assert.True(Distance(layout, 0, 1) < Distance(layout, 2, 3));
        for (var i = 0; i < 6; i++)
        {
            for (var j = i + 1; j < 6; j++)
                Assert.True(Distance(layout, i, j) > 40, $"{i} and {j} overlap");
        }
        // The separate pair stays near rather than drifting away.
        var (left, top, right, bottom) = layout.Bounds();
        Assert.True(right - left < 2000 && bottom - top < 2000);
    }

    [Fact]
    public void LayoutIsTheSameEveryTime()
    {
        var links = new[] { (0, 1, 5.0), (1, 2, 1.0), (2, 0, 2.0), (3, 4, 1.0), (4, 0, 1.0) };
        var first = Layout(5, links);
        var second = Layout(5, links);
        first.Settle();
        second.Settle();
        Assert.Equal(first.X, second.X);
        Assert.Equal(first.Y, second.Y);
    }

    [Fact]
    public void LayoutStartsFromThePlacesGiven_AndAFixedDotStays()
    {
        var start = new (double X, double Y)?[] { (500, 500), null, null };
        var layout = new ForceLayout([24, 24, 24], [(0, 1, 1), (1, 2, 1)], start);
        Assert.Equal(500, layout.X[0]);
        layout.Fixed[0] = true;
        layout.Settle();
        Assert.Equal(500, layout.X[0]);
        Assert.Equal(500, layout.Y[0]);
        Assert.True(Distance(layout, 0, 1) < 400); // its neighbour came over
    }

    [Fact]
    public void HitTestsFindDotsAndLines()
    {
        var layout = new ForceLayout([10, 10], [], [(0, 0), (100, 0)]);
        Assert.Equal(1, layout.DotAt(105, 3));
        Assert.Equal(-1, layout.DotAt(50, 0));
        Assert.Equal(0, ForceLayout.LinkAt(50, 4, [(0, 0, 100, 0)], 6));
        Assert.Equal(-1, ForceLayout.LinkAt(50, 9, [(0, 0, 100, 0)], 6));
    }

    [Fact]
    public void ManyPeopleLayOutQuickly()
    {
        const int count = 600;
        var links = Enumerable.Range(0, count * 4).Select(i => (i % count, (i * 31 + 7) % count, 1.0 + i % 5)).Where(l => l.Item1 != l.Item2).ToArray();
        var layout = Layout(count, links);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        layout.Settle();
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(15), $"took {watch.Elapsed}");
        Assert.All(layout.X, v => Assert.True(double.IsFinite(v)));
    }
}
