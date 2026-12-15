using PhotoGallery.Core.Discover;

namespace PhotoGallery.Core.Tests;

public class EndlessShowTests
{
    [Fact]
    public void EveryPhotoComesOncePerRoundAndNeverTwiceInARow()
    {
        var items = Enumerable.Range(0, 7).Select(i => $"p{i}").ToList();
        var order = EndlessShow.Order(items, new Random(3), 100);
        Assert.True(order.Count >= 100);
        for (var r = 0; r + 7 <= order.Count; r += 7)
            Assert.Equal(items.OrderBy(x => x), order.Skip(r).Take(7).OrderBy(x => x));
        for (var i = 1; i < order.Count; i++)
            Assert.NotEqual(order[i - 1], order[i]);
    }

    [Fact]
    public void NothingGivesAnEmptyShow() => Assert.Empty(EndlessShow.Order(Array.Empty<string>(), new Random(1), 10));
}
