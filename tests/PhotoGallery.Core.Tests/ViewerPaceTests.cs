using PhotoGallery.Core.Viewing;

namespace PhotoGallery.Core.Tests;

public sealed class ViewerPaceTests
{
    [Theory]
    [InlineData(null, false)]   // the first step
    [InlineData(33.0, true)]    // key repeat (about 30 a second)
    [InlineData(249.0, true)]
    [InlineData(250.0, false)]  // calm stepping
    [InlineData(2000.0, false)]
    [InlineData(-5.0, false)]   // a clock that went back is not a rapid run
    public void RapidStepsAreThoseCloseTogether(double? since, bool rapid) =>
        Assert.Equal(rapid, ViewerPace.IsRapid(since));

    [Fact]
    public void ASingleStepShowsItsPhotoAtOnce()
    {
        Assert.True(ViewerPace.ShowsAtOnce(rapid: false, sinceLastShownMs: 0));
        Assert.True(ViewerPace.ShowsAtOnce(rapid: false, sinceLastShownMs: null));
    }

    [Fact]
    public void AHeldKeyShowsAPhotoOnlyEverySoOften()
    {
        Assert.False(ViewerPace.ShowsAtOnce(rapid: true, sinceLastShownMs: 33));
        Assert.False(ViewerPace.ShowsAtOnce(rapid: true, sinceLastShownMs: ViewerPace.MaxLagMs - 1));
        Assert.True(ViewerPace.ShowsAtOnce(rapid: true, sinceLastShownMs: ViewerPace.MaxLagMs));
        Assert.True(ViewerPace.ShowsAtOnce(rapid: true, sinceLastShownMs: null));
    }

    [Fact]
    public void HoldingAKeyForSecondsShowsBoundedWork()
    {
        // 300 photos at 30 steps a second: the viewer shows a photo at most every MaxLag, not 300 times.
        double? lastShown = null;
        var shows = 0;
        for (var step = 0; step < 300; step++)
        {
            var now = step * 33.0;
            if (ViewerPace.ShowsAtOnce(rapid: step > 0, lastShown is { } t ? now - t : null))
            {
                shows++;
                lastShown = now;
            }
        }
        // At most one show per MaxLag, at least one per MaxLag plus a key repeat: the photo still moves along.
        Assert.InRange(shows, 300 * 33 / (ViewerPace.MaxLagMs + 33), 300 * 33 / ViewerPace.MaxLagMs + 1);
    }

    [Fact]
    public void TheStripGlidesOnlyForSingleStepsWithAnimationsOn()
    {
        Assert.True(ViewerPace.StripGlides(rapid: false, animationsOn: true));
        Assert.False(ViewerPace.StripGlides(rapid: true, animationsOn: true));
        Assert.False(ViewerPace.StripGlides(rapid: false, animationsOn: false));
    }

    [Fact]
    public void TheViewerNeverLagsLongerThanARapidGap() =>
        Assert.True(ViewerPace.MaxLagMs < ViewerPace.RapidMs);
}
