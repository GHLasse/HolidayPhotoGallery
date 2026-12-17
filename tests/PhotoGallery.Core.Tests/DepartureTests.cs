using PhotoGallery.Core.Slideshow;

namespace PhotoGallery.Core.Tests;

public sealed class DepartureTests
{
    private static readonly SlidePlace Hamburg = new(53.55, 9.99, "Hamburg");
    private static readonly SlidePlace Lisbon = new(38.72, -9.14, "Lisbon");
    private static readonly SlidePlace Lubeck = new(53.87, 10.69, "Lübeck");

    private static List<Slide> Show(SlidePlace? firstPlace, bool video = false) =>
        [new Slide("a.jpg", video, new DateTime(2024, 5, 3), firstPlace), new Slide("b.jpg", false, new DateTime(2024, 5, 4), firstPlace)];

    [Fact]
    public void ATripShowStartsWithTheFlightFromHome()
    {
        var move = Departure.Plan(Hamburg, Show(Lisbon), 0, chronological: true);
        Assert.NotNull(move);
        Assert.Equal(Hamburg, move!.From);
        Assert.Equal(Lisbon, move.To);
    }

    [Fact]
    public void NoHomeNoFlight() => Assert.Null(Departure.Plan(null, Show(Lisbon), 0, true));

    [Fact]
    public void ANearbyFirstPhotoNeedsNoFlight() => Assert.Null(Departure.Plan(Hamburg, Show(Lubeck), 0, true));

    [Fact]
    public void AFirstPhotoWithoutPositionOrAVideoNeedsNoFlight()
    {
        Assert.Null(Departure.Plan(Hamburg, Show(null), 0, true));
        Assert.Null(Departure.Plan(Hamburg, Show(Lisbon, video: true), 0, true));
    }

    [Fact]
    public void OnlyAShowThatStartsAtItsBeginningInTimeOrderHasOne()
    {
        Assert.Null(Departure.Plan(Hamburg, Show(Lisbon), 1, true));
        Assert.Null(Departure.Plan(Hamburg, Show(Lisbon), 0, chronological: false));
        Assert.Null(Departure.Plan(Hamburg, [], 0, true));
    }

    [Fact]
    public void TheWaitCountsTheFadeAndTheFlight()
    {
        var move = Departure.Plan(Hamburg, Show(Lisbon), 0, true);
        Assert.Equal(0, Departure.Seconds(null));
        Assert.Equal(Departure.FadeInSeconds + move!.NaturalDuration.TotalSeconds, Departure.Seconds(move));
    }

    [Fact]
    public void HomeTypedInSettingsBeatsTheOneFoundFromThePhotos()
    {
        Assert.Equal(new SlidePlace(48.14, 11.58, "Munich"), Departure.Home(48.14, 11.58, " Munich ", Hamburg));
        Assert.Equal(Hamburg, Departure.Home(null, null, null, Hamburg));
        Assert.Equal(Hamburg, Departure.Home(120, 11.58, "x", Hamburg)); // not a position
        Assert.Null(Departure.Home(null, 5, null, null));
    }

    [Fact]
    public void MusicFitCountsTheFlightToo()
    {
        var slides = Show(Lisbon);
        Assert.Equal(PhotoGallery.Core.Music.MusicFit.TargetSeconds(slides, true) + 8, PhotoGallery.Core.Music.MusicFit.TargetSeconds(slides, true, 8));
    }
}
