using PhotoGallery.Core.Viewing;

namespace PhotoGallery.Core.Tests;

public sealed class FilmstripTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 0)]
    [InlineData(400, 399)]
    public void ShortListsAreHeldWhole(int count, int index)
    {
        Assert.Equal(0, Filmstrip.Start(count, index));
        Assert.Equal(count, Filmstrip.Length(count, 0));
    }

    [Fact]
    public void ALongStripNeverHoldsMoreThanItsSize()
    {
        // A whole library: 31,000 tiles would be far past the 2^21 pixels Windows can clip.
        for (var index = 0; index < 31_000; index += 997)
        {
            var start = Filmstrip.Start(31_000, index);
            Assert.InRange(index, start, start + Filmstrip.Length(31_000, start) - 1);
            Assert.Equal(Filmstrip.Size, Filmstrip.Length(31_000, start));
        }
    }

    [Fact]
    public void StripStaysWellBelowTheCompositorsLimitAtAnyScale()
    {
        // A tile is at most 100 + 8 + 4 px wide at 100 %; screens go up to 500 % scale.
        const double widestTile = (100 + 8 + 4) * 5.0;
        Assert.True(Filmstrip.Size * widestTile < 1 << 21);
    }

    [Fact]
    public void StretchCentresOnThePhotoAndStopsAtTheEnds()
    {
        Assert.Equal(4800, Filmstrip.Start(10_000, 5000));
        Assert.Equal(0, Filmstrip.Start(10_000, 3));
        Assert.Equal(10_000 - Filmstrip.Size, Filmstrip.Start(10_000, 9_999));
    }

    [Fact]
    public void SteppingInsideTheStretchKeepsIt()
    {
        var start = Filmstrip.Start(10_000, 5000);
        for (var index = start + Filmstrip.Margin; index < start + Filmstrip.Size - Filmstrip.Margin; index++)
            Assert.Equal(start, Filmstrip.Start(10_000, index, start));
    }

    [Fact]
    public void NearingAnEndOfTheStretchMovesItAlong()
    {
        var start = Filmstrip.Start(10_000, 5000);
        var next = Filmstrip.Start(10_000, start + Filmstrip.Size - Filmstrip.Margin, start);
        Assert.NotEqual(start, next);
        Assert.Equal(start + Filmstrip.Size - Filmstrip.Margin - Filmstrip.Size / 2, next);
        Assert.NotEqual(start, Filmstrip.Start(10_000, start + Filmstrip.Margin - 1, start));
    }

    [Fact]
    public void AtTheLibrarysEndsTheStretchStays()
    {
        var last = 10_000 - Filmstrip.Size;
        Assert.Equal(last, Filmstrip.Start(10_000, 9_999, last));
        Assert.Equal(0, Filmstrip.Start(10_000, 0, 0));
    }

    [Fact]
    public void AStaleStartIsReplaced()
    {
        // The list got shorter (photos deleted) or the photo jumped far away.
        Assert.Equal(0, Filmstrip.Start(300, 10, 5000));
        Assert.Equal(8000, Filmstrip.Start(10_000, 8200, 100));
    }

    [Theory]
    [InlineData(0, 0, false, false)]
    [InlineData(1, 0, false, false)]
    [InlineData(5, 0, false, true)]
    [InlineData(5, 2, true, true)]
    [InlineData(5, 4, true, false)]
    public void ArrowsHideAtTheEnds(int count, int index, bool previous, bool next)
    {
        Assert.Equal(previous, Filmstrip.ShowsPrevious(count, index));
        Assert.Equal(next, Filmstrip.ShowsNext(count, index));
    }
}
