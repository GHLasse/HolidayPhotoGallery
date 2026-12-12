using PhotoGallery.Core.Discover;

namespace PhotoGallery.Core.Tests;

/// <summary>Hubs, the strongest-links backbone, friend groups and the readable layout of the people graph (DS-3).</summary>
public sealed class GraphStructureTests
{
    // A library like Lasse's: one owner (0) in photos with everybody, and friend groups of different sizes
    // whose members are tied to each other, with a few weak bridges between groups.
    internal static (int Count, List<(int A, int B, double Weight)> Links, int[] Photos) Library(int[] groupSizes, int bridges = 6)
    {
        var links = new List<(int, int, double)>();
        var photos = new List<int> { 400 };
        var first = new List<int>();
        var next = 1;
        var rng = new Random(7);
        foreach (var size in groupSizes)
        {
            first.Add(next);
            for (var i = 0; i < size; i++)
                photos.Add(5 + rng.Next(80));
            for (var i = 0; i < size; i++)
            {
                for (var j = i + 1; j < size; j++)
                {
                    if (rng.NextDouble() < 0.35)
                        links.Add((next + i, next + j, 1 + rng.Next(12)));
                }
                links.Add((next + i, next + (i + 1) % size, 1 + rng.Next(6))); // a ring: every group is connected
            }
            next += size;
        }
        for (var b = 0; b < bridges; b++)
            links.Add((first[b % first.Count] + b, first[(b + 1) % first.Count] + b + 1, 1));
        for (var i = 1; i < next; i++)
            links.Add((0, i, 10 + rng.Next(40)));
        return (next, links.Where(l => l.Item1 != l.Item2).ToList(), photos.ToArray());
    }

    [Fact]
    public void AHubIsLinkedToNearlyEveryone_NotJustPopular()
    {
        var (count, links, _) = Library([20, 15, 12, 8]);
        var hubs = GraphStructure.Hubs(count, links);
        Assert.True(hubs[0]);
        Assert.Equal(1, hubs.Count(h => h));
        // Everybody tied to everybody in a tiny graph is not a hub.
        Assert.DoesNotContain(true, GraphStructure.Hubs(4, [(0, 1, 1), (0, 2, 1), (0, 3, 1), (1, 2, 1)]));
    }

    [Fact]
    public void TheBackboneKeepsTheStrongestLinks_AndNobodyIsCutOff()
    {
        var (count, links, _) = Library([20, 15, 12, 8]);
        var hubs = GraphStructure.Hubs(count, links);
        var keep = GraphStructure.Backbone(count, links, hubs);

        Assert.True(keep.Count(k => k) < links.Count(l => !hubs[l.A] && !hubs[l.B]) * 0.7, "many links are left out by default");
        for (var k = 0; k < links.Count; k++)
        {
            if (hubs[links[k].A] || hubs[links[k].B])
                Assert.False(keep[k], "a hub's links are not drawn");
        }
        var linked = new HashSet<int>();
        for (var k = 0; k < links.Count; k++)
        {
            if (keep[k])
            {
                linked.Add(links[k].A);
                linked.Add(links[k].B);
            }
        }
        for (var i = 1; i < count; i++)
            Assert.Contains(i, linked);
    }

    [Fact]
    public void BackboneKeepsEachPersonsTopThree()
    {
        // 0 is tied to 1..5 with falling strength; 4 and 5 are in nobody's top three except... their own strongest.
        var links = new List<(int, int, double)> { (0, 1, 100), (0, 2, 50), (0, 3, 40), (0, 4, 3), (0, 5, 2) };
        var keep = GraphStructure.Backbone(6, links, perPerson: 3, share: 0.9);
        // 4 and 5 keep their only (strongest) link, so nobody is cut off.
        Assert.All(keep, Assert.True);
        keep = GraphStructure.Backbone(6, [(0, 1, 100), (0, 2, 50), (0, 3, 40), (0, 4, 3), (1, 2, 1), (2, 3, 1), (3, 4, 1), (1, 3, 1)], perPerson: 1, share: 0.9);
        Assert.True(keep[0]);
        Assert.False(keep[7]); // 1-3 is nobody's strongest
    }

    [Fact]
    public void FriendGroupsAreFound_AndTheSameEveryTime()
    {
        var (count, links, _) = Library([20, 15, 12, 8]);
        var hubs = GraphStructure.Hubs(count, links);
        var groups = GraphStructure.Communities(count, links, hubs);
        Assert.Equal(-1, groups[0]);
        Assert.Equal(groups, GraphStructure.Communities(count, links, hubs));
        // Members of one built group mostly land together, and the four groups are told apart.
        int Majority(int from, int to) => groups.Skip(from).Take(to - from).GroupBy(g => g).OrderByDescending(g => g.Count()).First().Key;
        var found = new[] { Majority(1, 21), Majority(21, 36), Majority(36, 48), Majority(48, 56) };
        Assert.Equal(4, found.Distinct().Count());
        Assert.True(groups.Skip(1).Take(20).Count(g => g == found[0]) >= 17);
        Assert.True(groups.Skip(1).All(g => g >= 0));
        // Someone with no links belongs to no group.
        Assert.Equal(-1, GraphStructure.Communities(3, [(0, 1, 1)])[2]);
    }

    [Fact]
    public void TheLayoutIsReadable_FacesBigInTheirPictureAndTheShapeOfThePane()
    {
        var (count, links, photos) = Library([30, 25, 20, 15, 12, 10, 8, 6, 5]);
        var hubs = GraphStructure.Hubs(count, links);
        var keep = GraphStructure.Backbone(count, links, hubs);
        var groups = GraphStructure.Communities(count, links, hubs);
        var most = photos.Skip(1).Max();
        var radii = Enumerable.Range(0, count).Select(i => 12 + 22 * Math.Sqrt((double)(hubs[i] ? most : photos[i]) / most)).ToList();
        var layout = new ForceLayout(radii, links.Where((_, k) => keep[k]).ToList(), null, groups, hubs) { Aspect = 2 };
        layout.Settle();
        layout.PlaceExcluded();

        var (left, top, right, bottom) = layout.Bounds();
        var width = right - left;
        var height = bottom - top;
        // Squeezed to a 1000 px wide pane the average face must still be a face, not a pin head (it was 5 px).
        var average = radii.Average() * 2;
        var zoom = Math.Min(1000 / width, 500 / height);
        Assert.True(average * zoom >= 14, $"faces would be {average * zoom:F1} px (picture {width:F0} x {height:F0})");
        Assert.True(width > height * 1.2, $"a wide pane should get a wide picture ({width:F0} x {height:F0})");
        Assert.All(layout.X.Concat(layout.Y), v => Assert.True(double.IsFinite(v)));
        // The hub sits outside the cloud, top-left, and nothing overlaps.
        Assert.True(layout.X[0] < layout.X.Skip(1).Min() && layout.Y[0] < layout.Y.Skip(1).Min());
        for (var i = 1; i < count; i++)
        {
            for (var j = i + 1; j < count; j++)
            {
                var d = Math.Sqrt(Math.Pow(layout.X[i] - layout.X[j], 2) + Math.Pow(layout.Y[i] - layout.Y[j], 2));
                Assert.True(d > (radii[i] + radii[j]) * 0.7, $"{i} and {j} overlap");
            }
        }
        // The same every time.
        var again = new ForceLayout(radii, links.Where((_, k) => keep[k]).ToList(), null, groups, hubs) { Aspect = 2 };
        again.Settle();
        Assert.Equal(layout.X.Skip(1), again.X.Skip(1));

        if (Environment.GetEnvironmentVariable("DUMP_GRAPH") is { Length: > 0 } path)
            File.WriteAllLines(path, Enumerable.Range(0, count).Select(i => $"{layout.X[i]:F1},{layout.Y[i]:F1},{radii[i]:F1},{groups[i]}"));
    }

    [Fact]
    public void StrongestKeepsAHubsTiesForCountingButCutsTheRestDown()
    {
        var (count, links, photos) = Library([20, 15, 12, 8]);
        var people = Enumerable.Range(0, count).Select(i => new PersonNode($"P{i}", photos[i])).ToList();
        var ties = links.Select(l => new PeopleTie($"P{l.A}", $"P{l.B}", (int)l.Weight, 0, l.Weight, [], [])).ToList();
        var graph = new PeopleGraphData(people, ties);
        var strongest = graph.Strongest();
        Assert.True(strongest.Ties.Count < graph.Ties.Count);
        Assert.Equal(count - 1, strongest.Ties.Count(t => t.Joins("P0"))); // the hub's, to be counted not drawn
    }

    [Fact]
    public void GroupColours_FollowTheAccentHue_AndBiggestGroupsComeFirst()
    {
        Assert.InRange(GraphColours.HueOf(255, 0, 0), -0.1, 0.1);
        Assert.InRange(GraphColours.HueOf(0, 0, 255), 239.9, 240.1);
        Assert.Equal(210, GraphColours.HueOf(128, 128, 128));
        Assert.Equal((255, 0, 0), GraphColours.FromHsl(0, 1, 0.5));
        Assert.Equal((0, 0, 255), GraphColours.FromHsl(240, 1, 0.5));
        Assert.Equal(GraphColours.GroupHue(0, 200) + 30, GraphColours.GroupHue(1, 200));
        var (rd, gd, bd) = GraphColours.Group(0, 200, dark: true);
        var (rl, gl, bl) = GraphColours.Group(0, 200, dark: false);
        Assert.True(rd + gd + bd > rl + gl + bl); // lighter on a dark window

        // Groups: 7 has three people, 2 has two, 5 has one, 3 is nobody's.
        var colours = GraphColours.ColourOf([7, 2, 7, -1, 5, 7, 2]);
        Assert.Equal([0, 1, 0, -1, -1, 0, 1], colours);
    }
}
