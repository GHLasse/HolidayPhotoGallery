using PhotoGallery.Core.Slideshow;

namespace PhotoGallery.Core.Tests;

public sealed class AmbientTransitionTests
{
    private static Slide Day(int day) => new($"d{day}.jpg", false, new DateTime(2024, 7, day, 12, 0, 0));

    [Theory]
    [InlineData(typeof(LightTableTransition))]
    [InlineData(typeof(PageTurnTransition))]
    public void MovesStartOnTheOutgoingPhotoAndEndExactlyFullScreen(Type type)
    {
        var move = (ISlideTransition)Activator.CreateInstance(type)!;
        var start = move.At(0);
        var end = move.At(1);
        Assert.Equal(1, start.Outgoing.Opacity);
        Assert.Equal(1, start.Outgoing.Scale);
        Assert.Equal(0, start.Incoming.Opacity);
        Assert.Equal(0, end.Outgoing.Opacity);
        Assert.Equal(new LayerFrame(1, 1, 0, 0), end.Incoming);
    }

    [Fact]
    public void LightTableDoesNotOvershoot()
    {
        var move = new LightTableTransition();
        for (var t = 0.0; t <= 1; t += 0.01)
        {
            var frame = move.At(t);
            Assert.InRange(frame.Incoming.Scale, LightTableTransition.PrintScale - 1e-9, 1 + 1e-9);
            Assert.InRange(frame.Outgoing.Scale, LightTableTransition.PrintScale - 1e-9, 1 + 1e-9);
        }
        Assert.Equal(TimeSpan.FromSeconds(2), move.Duration);
        Assert.Equal(TimeSpan.FromSeconds(4.8), new PageTurnTransition().Duration);
    }

    [Fact]
    public void PlannerUsesLightTableAndAFlightForANewDayAtMostEveryThirdMove()
    {
        var planner = new AmbientPlanner();
        var keys = new List<string>();
        for (var day = 1; day < 8; day++)
            keys.Add(planner.Choose(Day(day), Day(day + 1), true, true).Key);
        Assert.Equal(["page-turn", "light-table", "light-table", "page-turn", "light-table", "light-table", "page-turn"], keys);
    }

    [Fact]
    public void SameDayOrUnknownDatesStayCalm()
    {
        var planner = new AmbientPlanner();
        var sameDay = new Slide("b.jpg", false, new DateTime(2024, 7, 1, 18, 0, 0));
        for (var i = 0; i < 5; i++)
            Assert.Equal("light-table", planner.Choose(Day(1), sameDay, true, true).Key);
        Assert.Equal("light-table", planner.Choose(new Slide("x.jpg", false), Day(3), true, true).Key);
    }

    [Fact]
    public void VideosBackwardStepsAndNoAnimationsDissolve()
    {
        var planner = new AmbientPlanner();
        Assert.Equal("fade", planner.Choose(Day(1), new Slide("v.mp4", true), true, true).Key);
        Assert.Equal("fade", planner.Choose(Day(2), Day(1), false, true).Key);
        var off = planner.Choose(Day(1), Day(2), true, false);
        Assert.Equal("fade", off.Key);
        Assert.Equal(TimeSpan.FromMilliseconds(300), off.Duration);
    }

    [Fact]
    public void LongMovesGetExtraTimeSoThePhotoRests()
    {
        var five = TimeSpan.FromSeconds(5);
        Assert.Equal(TimeSpan.Zero, AmbientPlanner.ExtraHold(new LightTableTransition(), five));
        Assert.Equal(TimeSpan.FromMilliseconds(2300), AmbientPlanner.ExtraHold(new PageTurnTransition(), five));
        Assert.Equal(TimeSpan.Zero, AmbientPlanner.ExtraHold(new FadeTransition(TimeSpan.FromSeconds(1)), TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public void HoldKeepsASlideLonger()
    {
        var session = new SlideshowSession([new Slide("a.jpg", false), new Slide("b.jpg", false)], TimeSpan.FromSeconds(5));
        session.Hold(TimeSpan.FromSeconds(3));
        Assert.Equal(SlideStep.Stay, session.Tick(TimeSpan.FromSeconds(7)));
        Assert.Equal(SlideStep.Moved, session.Tick(TimeSpan.FromSeconds(1.5)));
    }

    private static Slide At(string name, double lat, double lon, int day = 1) =>
        new($"{name}.jpg", false, new DateTime(2024, 7, day, 12, 0, 0), new SlidePlace(lat, lon, name));

    [Fact]
    public void PlannerFliesAPlaneBetweenFarPlacesAndOtherwiseKeepsToTheRules()
    {
        var planner = new AmbientPlanner();
        var amsterdam = At("Amsterdam", 52.37, 4.9);
        var shanghai = At("Shanghai", 31.23, 121.47, 2);
        var utrecht = At("Utrecht", 52.09, 5.12);
        // Calm moves come first (two between flights), then a travel move, then calm again.
        Assert.Equal("travel", planner.Choose(amsterdam, shanghai, true, true).Key);
        Assert.Equal("light-table", planner.Choose(shanghai, amsterdam, true, true).Key);
        Assert.Equal("light-table", planner.Choose(amsterdam, shanghai, true, true).Key);
        Assert.Equal("travel", planner.Choose(shanghai, amsterdam, true, true).Key);
        // Close places are no journey: a new day still gets the page turn.
        Assert.False(AmbientPlanner.IsFar(amsterdam, utrecht));
        var calm = new AmbientPlanner();
        Assert.Equal("page-turn", calm.Choose(amsterdam, At("Utrecht", 52.09, 5.12, 3), true, true).Key);
    }

    [Fact]
    public void TravelTakesLongerForLongerDistancesAndGetsExtraRest()
    {
        var hop = new TravelTransition(new SlidePlace(52.37, 4.9), new SlidePlace(50.11, 8.68));
        var world = new TravelTransition(new SlidePlace(52.37, 4.9), new SlidePlace(31.23, 121.47));
        Assert.Equal(TimeSpan.FromSeconds(7), hop.Duration);
        Assert.Equal(TimeSpan.FromSeconds(10), world.Duration);
        Assert.Equal(TimeSpan.FromMilliseconds(7500), AmbientPlanner.ExtraHold(world, TimeSpan.FromSeconds(5)));
        Assert.Equal(new LayerFrame(1, 1, 0, 0), world.At(1).Incoming);
    }
}
