using PhotoGallery.Core.Library;

namespace PhotoGallery.Core.Tests;

public class IndexRunsTests
{
    [Fact]
    public void JoinsNeighboursIntoRuns() =>
        Assert.Equal([(0, 3), (5, 1), (7, 2)], IndexRuns.Of([7, 1, 0, 2, 5, 8]));

    [Fact]
    public void LeavesOutRepeatsAndMissingPositions() =>
        Assert.Equal([(2, 2)], IndexRuns.Of([3, -1, 2, 3, 2]));

    [Fact]
    public void NothingGivesNoRuns() => Assert.Empty(IndexRuns.Of([]));

    [Fact]
    public void ManyPhotosAreQuick()
    {
        // 31,000 photos of which every other block of 100 is selected: 155 runs, at once.
        var positions = Enumerable.Range(0, 31_000).Where(i => i / 100 % 2 == 0).ToList();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var runs = IndexRuns.Of(positions);
        Assert.Equal(155, runs.Count);
        Assert.All(runs, r => Assert.Equal(100, r.Length));
        Assert.True(watch.ElapsedMilliseconds < 1000);
    }
}
