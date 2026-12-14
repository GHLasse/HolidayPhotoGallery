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
        // Places a few kilometres to a hundred apart are a short trip (a car), the same spot is no trip: a new day gets the page turn.
        Assert.False(AmbientPlanner.IsFar(amsterdam, utrecht));
        Assert.Equal("trip-car", new AmbientPlanner().Choose(amsterdam, At("Utrecht", 52.09, 5.12, 3), true, true).Key);
        Assert.Equal("page-turn", new AmbientPlanner().Choose(amsterdam, At("Amsterdam centre", 52.371, 4.901, 3), true, true).Key);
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

    // A square island from 0..10 degrees, sea everywhere else.
    private static LandMask Island() => LandMask.FromRings([[[(0, 0), (10, 0), (10, 10), (0, 10), (0, 0)]]]);

    [Fact]
    public void LandMaskTellsLandFromWaterAndCountsTheWaterAlongAWay()
    {
        var land = Island();
        Assert.True(land.IsLand(5, 5));
        Assert.False(land.IsLand(15, 5));
        Assert.Equal(0, land.WaterShare(2, 2, 8, 8));
        Assert.Equal(1, land.WaterShare(20, 2, 20, 8));
        Assert.InRange(land.WaterShare(5, 5, 5, 15), 0.4, 0.6);
    }

    [Fact]
    public void LandMaskReadsTheWorldMapAndMakesHolesWater()
    {
        var json = """{"features":[{"properties":{"kind":"land"},"geometry":{"type":"Polygon","coordinates":[[[0,0],[10,0],[10,10],[0,10],[0,0]],[[4,4],[6,4],[6,6],[4,6],[4,4]]]}},{"properties":{"kind":"border"},"geometry":{"type":"MultiLineString","coordinates":[[[0,0],[1,1]]]}}]}""";
        var land = LandMask.FromGeoJson(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json)));
        Assert.True(land.IsLand(2, 2));
        Assert.False(land.IsLand(5, 5)); // a lake in the island
        Assert.False(land.IsLand(20, 20));
    }

    [Fact]
    public void TripsAreCarsBoatsOrNothingByDistance()
    {
        var land = Island();
        var drive = new SlidePlace(2, 2);
        var driveTo = new SlidePlace(2.3, 2.3);   // about 45 km, all on land
        var sea = new SlidePlace(20, 2);
        var seaTo = new SlidePlace(20, 2.5);      // about 55 km, all water
        Assert.Equal(TripVehicle.Car, TripTransition.VehicleFor(drive, driveTo, land));
        Assert.Equal(TripVehicle.Boat, TripTransition.VehicleFor(sea, seaTo, land));
        Assert.Equal(TripVehicle.Car, TripTransition.VehicleFor(sea, seaTo, null));
        Assert.Equal("trip-boat", new TripTransition(sea, seaTo, TripVehicle.Boat).Key);

        Slide At(SlidePlace p) => new("x.jpg", false, null, p);
        Assert.True(AmbientPlanner.IsShortTrip(At(drive), At(driveTo)));
        Assert.False(AmbientPlanner.IsShortTrip(At(drive), At(new SlidePlace(2.001, 2.001))));  // the same spot
        Assert.False(AmbientPlanner.IsShortTrip(At(drive), At(new SlidePlace(8, 8))));          // far: a plane
        var planner = new AmbientPlanner(land);
        Assert.IsType<TripTransition>(planner.Choose(At(sea), At(seaTo), true, true));
        Assert.IsType<LightTableTransition>(planner.Choose(At(drive), At(driveTo), true, true));   // two calm moves between trips
    }
}
