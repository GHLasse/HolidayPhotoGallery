using PhotoGallery.Core.Slideshow;

namespace PhotoGallery.Core.Tests;

public sealed class AmbientTransitionTests
{
    /// <summary>A random source that gives the numbers it was handed, one after another (0 = the first of the options).</summary>
    private sealed class Picks(params int[] values) : Random
    {
        private int _next;

        public override int Next(int maxValue) => Math.Min(values[_next++ % values.Length], maxValue - 1);
    }

    private static WashingLineTransition Line(int skipped = 0, int before = 2, int after = 2)
    {
        var prints = Enumerable.Range(0, before + 2 + skipped + after).Select(i => new Slide($"p{i}.jpg", false)).ToList();
        return new WashingLineTransition(prints, before, before + 1 + skipped);
    }

    private static Slide Day(int day) => new($"d{day}.jpg", false, new DateTime(2024, 7, day, 12, 0, 0));

    [Theory]
    [InlineData(typeof(LightTableTransition))]
    [InlineData(typeof(PageTurnTransition))]
    [InlineData(typeof(WashingLineTransition))]
    public void MovesStartOnTheOutgoingPhotoAndEndExactlyFullScreen(Type type)
    {
        var move = type == typeof(WashingLineTransition) ? Line() : (ISlideTransition)Activator.CreateInstance(type)!;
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
    public void PhotosOfOneDayDissolveAndASpecialMoveBreaksThemEveryThreeToFive()
    {
        // Picks(0): the shortest gap (2 scene changes), and the first option of the pool, never the same twice in a row.
        var planner = new AmbientPlanner(random: new Picks(0));
        var same = new Slide("b.jpg", false, new DateTime(2024, 7, 1, 18, 0, 0));
        var keys = Enumerable.Range(0, 9).Select(_ => planner.Choose(Day(1), same, true, true).Key).ToList();
        Assert.Equal(["cut", "light-table", "cut", "washing-line", "cut", "light-table", "cut", "washing-line", "cut"], keys);
        // The longest gap (4).
        var slow = new AmbientPlanner(random: new Picks(2));
        Assert.Equal(["cut", "cut", "cut", "washing-line"], Enumerable.Range(0, 4).Select(_ => slow.Choose(Day(1), same, true, true).Key).ToList());
    }

    [Theory]
    [InlineData(AmbientOptions.Rarely, 4, 7)]
    [InlineData(AmbientOptions.Sometimes, 2, 4)]
    [InlineData(AmbientOptions.Often, 2, 2)]
    public void WhateverTheRandomNumbersTheGapStaysInItsRange(int often, int min, int max)
    {
        var planner = new AmbientPlanner(options: new AmbientOptions(null, often));
        var same = new Slide("b.jpg", false, new DateTime(2024, 7, 1, 18, 0, 0));
        var gaps = new List<int>();
        var run = 0;
        for (var i = 0; i < 400; i++)
        {
            run++;
            if (planner.Choose(Day(1), same, true, true).Key != "cut")
            {
                gaps.Add(run);
                run = 0;
            }
        }
        Assert.NotEmpty(gaps);
        Assert.All(gaps, gap => Assert.InRange(gap, min, max));
        Assert.True(gaps.Distinct().Count() > 1 || min == max);
    }

    [Fact]
    public void ANewDayBreaksTheRunButNeverTwiceInARow()
    {
        var planner = new AmbientPlanner(random: new Picks(0));
        var keys = new List<string>();
        for (var day = 1; day < 8; day++)
            keys.Add(planner.Choose(Day(day), Day(day + 1), true, true).Key);
        Assert.Equal(["page-turn", "cut", "washing-line", "cut", "page-turn", "cut", "washing-line"], keys);
    }

    [Fact]
    public void ThePhotoPileIsOnlyEverATimeChangeNeverARandomBreak()
    {
        Assert.DoesNotContain("photo-pile", AmbientPlanner.BreakPool);
        Assert.Contains("photo-pile", AmbientPlanner.TimeChangePool);
        var same = new Slide("b.jpg", false, new DateTime(2024, 7, 1, 18, 0, 0));
        foreach (var seed in Enumerable.Range(0, 20))
        {
            var planner = new AmbientPlanner(random: new Random(seed));
            Assert.DoesNotContain("photo-pile", Enumerable.Range(0, 60).Select(_ => planner.Choose(Day(1), same, true, true).Key));
        }
    }

    [Fact]
    public void AWashingLineWithinOneDayShowsTimesAndOnADateSwitchDates()
    {
        var a = new Slide("a.jpg", false, new DateTime(2024, 7, 1, 14, 35, 0));
        var b = new Slide("b.jpg", false, new DateTime(2024, 7, 1, 18, 5, 0));
        var planner = new AmbientPlanner(random: new Picks(0, 1), options: new AmbientOptions([AmbientOptions.LightTable]));
        var line = Assert.IsType<WashingLineTransition>(Enumerable.Range(0, 6).Select(_ => planner.Choose(a, b, true, true)).First(t => t.Key != "cut"));
        Assert.True(line.ShowTimes);
        Assert.Equal("14:35", line.LabelOf(a.Taken!.Value, System.Globalization.CultureInfo.GetCultureInfo("de-DE")));
        var days = new WashingLineTransition([Day(1), Day(2)], 0, 1);
        Assert.False(days.ShowTimes);
        Assert.Contains("Jul", days.LabelOf(new DateTime(2024, 7, 1), System.Globalization.CultureInfo.GetCultureInfo("en-US")));
    }

    [Fact]
    public void PhotosOfOneSceneNeverGetASpecialMoveAndDoNotCountTowardsTheGap()
    {
        // Twenty shots seconds apart, then a different scene an hour later: no special move inside the burst.
        var start = new DateTime(2024, 7, 1, 10, 0, 0);
        var planner = new AmbientPlanner(random: new Picks(0));
        var keys = new List<string>();
        for (var i = 0; i < 20; i++)
            keys.Add(planner.Choose(new Slide($"s{i}.jpg", false, start.AddSeconds(i * 5)), new Slide($"s{i + 1}.jpg", false, start.AddSeconds(i * 5 + 5)), true, true).Key);
        Assert.All(keys, k => Assert.Equal("cut", k));
        // Scene changes then count: the second one is already a special move (shortest gap 2).
        var a = new Slide("a.jpg", false, start.AddHours(1));
        var b = new Slide("b.jpg", false, start.AddHours(2));
        var c = new Slide("c.jpg", false, start.AddHours(3));
        Assert.Equal("cut", planner.Choose(a, b, true, true).Key);
        Assert.NotEqual("cut", planner.Choose(b, c, true, true).Key);
    }

    [Fact]
    public void ThePictureCheckIsLooserThanAStackAndTimeIsAHint()
    {
        Assert.False(SameScene.Alike(null, 0.99f, 0));                                     // no date: never
        Assert.False(SameScene.Alike(TimeSpan.FromMinutes(30), 0.99f, 0));                 // too far apart
        Assert.True(SameScene.Alike(TimeSpan.FromMinutes(5), 0.75f, null));                // not a stack (0.85) but one scene
        Assert.False(SameScene.Alike(TimeSpan.FromMinutes(5), 0.6f, null));
        Assert.True(SameScene.Alike(TimeSpan.FromSeconds(10), 0.62f, null));               // seconds apart: looser still
        Assert.True(SameScene.Alike(TimeSpan.FromSeconds(10), null, null));                // no picture data, seconds apart
        Assert.False(SameScene.Alike(TimeSpan.FromMinutes(5), null, null));
        Assert.True(SameScene.Alike(TimeSpan.FromMinutes(5), null, 24));
        Assert.False(SameScene.Alike(TimeSpan.FromMinutes(5), null, 30));
        // A check set by the app wins over time alone.
        var planner = new AmbientPlanner(random: new Picks(0)) { SceneCheck = (_, _) => true };
        var start = new DateTime(2024, 7, 1, 10, 0, 0);
        for (var i = 0; i < 10; i++)
            Assert.Equal("cut", planner.Choose(new Slide("x.jpg", false, start.AddHours(i)), new Slide("y.jpg", false, start.AddHours(i + 1)), true, true).Key);
    }

    [Fact]
    public void PlainStepsAreInstantByDefaultAndFadeWhenSettingsSayFade()
    {
        var same = new Slide("b.jpg", false, new DateTime(2024, 7, 1, 18, 0, 0));
        var instant = new AmbientPlanner(random: new Picks(2));
        Assert.IsType<CutTransition>(instant.Choose(Day(1), same, true, true));
        Assert.IsType<CutTransition>(instant.Choose(Day(1), new Slide("v.mp4", true), true, true));
        var fade = new AmbientPlanner(random: new Picks(2), options: new AmbientOptions(fadeBetween: true));
        Assert.Equal(SlideTransitions.FadeTime, fade.Choose(Day(1), same, true, true).Duration);
        Assert.Equal(SlideTransitions.FadeTime, fade.Choose(Day(2), Day(1), false, true).Duration);
        // Windows' animation effects off stay a short dissolve whatever the setting.
        Assert.Equal(AmbientPlanner.PlainFade, fade.Choose(Day(1), same, true, false).Duration);
        Assert.Equal(TimeSpan.Zero, AmbientOptions.Default.Plain(true).Duration);
        Assert.Equal(TimeSpan.Zero, new AmbientOptions(fadeBetween: true).Plain(false).Duration);
    }

    [Fact]
    public void MovesSwitchedOffInSettingsAreNeverPicked()
    {
        var same = new Slide("b.jpg", false, new DateTime(2024, 7, 1, 18, 0, 0));
        var onlyLine = new AmbientPlanner(random: new Picks(0), options: new AmbientOptions([AmbientOptions.LightTable, AmbientOptions.PhotoPile]));
        var keys = Enumerable.Range(0, 12).Select(_ => onlyLine.Choose(Day(1), same, true, true).Key).Where(k => k != "cut").ToList();
        Assert.Equal(Enumerable.Repeat("washing-line", 6).ToList(), keys);
        // A new day with every time change off, and a flight with travel off: just dissolves.
        var none = new AmbientPlanner(options: new AmbientOptions([AmbientOptions.PageTurn, AmbientOptions.WashingLine, AmbientOptions.PhotoPile, AmbientOptions.Travel, AmbientOptions.Trip, AmbientOptions.LightTable]));
        for (var day = 1; day < 12; day++)
            Assert.Equal("cut", none.Choose(Day(day), Day(day + 1), true, true).Key);
        var noTravel = new AmbientPlanner(options: new AmbientOptions([AmbientOptions.Travel]));
        Assert.NotEqual("travel", noTravel.Choose(At("A", 52.37, 4.9), At("B", 31.23, 121.47), true, true).Key);
    }

    [Fact]
    public void UnknownDatesDoNotCountAsANewDay()
    {
        var planner = new AmbientPlanner(random: new Picks(0));
        Assert.Equal("cut", planner.Choose(new Slide("x.jpg", false), Day(3), true, true).Key);
    }

    [Fact]
    public void VideosBackwardStepsAndNoAnimationsDissolve()
    {
        var planner = new AmbientPlanner();
        Assert.Equal("cut", planner.Choose(Day(1), new Slide("v.mp4", true), true, true).Key);
        Assert.Equal("cut", planner.Choose(Day(2), Day(1), false, true).Key);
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
        // A new place always breaks the run, with a dissolve between two flights.
        Assert.Equal("travel", planner.Choose(amsterdam, shanghai, true, true).Key);
        Assert.Equal("cut", planner.Choose(shanghai, amsterdam, true, true).Key);
        Assert.Equal("travel", planner.Choose(amsterdam, shanghai, true, true).Key);
        Assert.Equal("cut", planner.Choose(shanghai, amsterdam, true, true).Key);
        // Places a few kilometres to a hundred apart are a short trip (a car), the same spot is no trip: a new day gets the page turn.
        Assert.False(AmbientPlanner.IsFar(amsterdam, utrecht));
        Assert.Equal("trip-car", new AmbientPlanner().Choose(amsterdam, At("Utrecht", 52.09, 5.12, 3), true, true).Key);
        Assert.Equal("page-turn", new AmbientPlanner(random: new Picks(0)).Choose(amsterdam, At("Amsterdam centre", 52.371, 4.901, 3), true, true).Key);
    }

    [Fact]
    public void TravelTakesLongerForLongerDistancesAndGetsExtraRest()
    {
        var hop = new TravelTransition(new SlidePlace(52.37, 4.9), new SlidePlace(50.11, 8.68));
        var world = new TravelTransition(new SlidePlace(52.37, 4.9), new SlidePlace(31.23, 121.47));
        Assert.Equal(TimeSpan.FromSeconds(7), hop.Duration);
        Assert.Equal(TimeSpan.FromSeconds(10), world.Duration);
        Assert.Equal(TimeSpan.FromSeconds(10), AmbientPlanner.ExtraHold(world, TimeSpan.FromSeconds(5))); // the whole move: the photo then rests its full 5 s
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

        Slide At(SlidePlace p) => new("x.jpg", false, null, new SlidePlace(p.Latitude, p.Longitude, $"{p.Latitude},{p.Longitude}"));
        Assert.True(AmbientPlanner.IsShortTrip(At(drive), At(driveTo)));
        Assert.False(AmbientPlanner.IsShortTrip(At(drive), At(new SlidePlace(2.001, 2.001))));  // the same spot
        Assert.False(AmbientPlanner.IsShortTrip(At(drive), At(new SlidePlace(8, 8))));          // far: a plane
        // The same city name (even 45 km apart) is no trip; an unknown name is no change either.
        Slide Named(SlidePlace p, string? name) => new("x.jpg", false, null, new SlidePlace(p.Latitude, p.Longitude, name));
        Assert.False(AmbientPlanner.IsShortTrip(Named(drive, "Paris"), Named(driveTo, "paris")));
        Assert.False(AmbientPlanner.IsShortTrip(Named(drive, null), Named(driveTo, "Paris")));
        Assert.True(AmbientPlanner.IsShortTrip(Named(drive, "Paris"), Named(driveTo, "Versailles")));
        var planner = new AmbientPlanner(land);
        Assert.IsType<TripTransition>(planner.Choose(At(sea), At(seaTo), true, true));
        Assert.IsType<CutTransition>(planner.Choose(At(drive), At(driveTo), true, true));   // a dissolve between two trips
    }

    [Fact]
    public void WashingLineLastsThreeSecondsOrLongerWhenPhotosHangBetween()
    {
        Assert.Equal(TimeSpan.FromSeconds(3), Line().Duration);
        Assert.Equal(TimeSpan.FromSeconds(3.8), Line(skipped: 3).Duration);
        Assert.False(Line().SkipsAhead);
        Assert.True(Line(skipped: 1).SkipsAhead);
    }

    [Theory]
    [InlineData(0, 1.5, 1.5)]
    [InlineData(0, 0.75, 1.5)]
    [InlineData(3, 1.5, 0.67)]
    [InlineData(2, 2.0, 2.0)]
    public void WashingLineEndsOnTheNextPhotoWithNothingLeftOverAndNoSwayAtEitherEnd(int skipped, double aspectA, double aspectB)
    {
        var move = Line(skipped);
        var aspects = Enumerable.Repeat(1.5, move.Prints.Count).ToArray();
        aspects[move.From] = aspectA;
        aspects[move.To] = aspectB;
        move.Fit(aspects, 16.0 / 9);
        Assert.Equal(0, move.Angle(move.From, 0), 12);
        Assert.Equal(0, move.Angle(move.To, 1), 12);
        // Just before the end the incoming photo is as good as full screen and in place.
        var near = move.At(0.9999).Incoming;
        Assert.Equal(1, near.Scale, 3);
        Assert.Equal(0, near.OffsetX, 3);
        Assert.Equal(0, near.OffsetY, 3);
        var startCamera = move.Camera(0);
        Assert.Equal(move.Layout[move.From].X, startCamera.X, 12);
        Assert.Equal(move.Layout[move.From].CentreY, startCamera.Y, 12);
        var endCamera = move.Camera(1);
        Assert.Equal(move.Layout[move.To].X, endCamera.X, 12);
        Assert.Equal(move.Layout[move.To].CentreY, endCamera.Y, 12);
        Assert.Equal(0, WashingLineTransition.Props(0), 12);
        Assert.Equal(0, WashingLineTransition.Props(1), 12);
    }

    [Fact]
    public void WashingLinePullsBackWithoutOvershootAndShowsThePrintAt58PercentOfTheScreen()
    {
        var move = Line();
        var zoom = Enumerable.Range(0, 101).Select(i => move.Camera(i / 100.0).Zoom).ToList();
        Assert.Equal(WashingLineTransition.OverviewZoom, zoom.Min(), 6);
        Assert.Equal(1.0, zoom.Max(), 6); // the photo at rest is as high as the screen (3:2 on 16:9)
        Assert.Equal(WashingLineTransition.OverviewZoom, move.Camera(0.5).Zoom, 6);
        Assert.Equal(WashingLineTransition.SkipOverviewZoom, Line(skipped: 2).Camera(0.5).Zoom, 6);
        // Never pulled back past the overview nor in past the fitted photo: the glide stays at the overview size.
        Assert.All(Enumerable.Range(33, 38), i => Assert.Equal(WashingLineTransition.OverviewZoom, move.Camera(i / 100.0).Zoom, 6));
    }

    [Fact]
    public void WashingLinePrintsHangInOrderWithAGapAndTheCameraGlidesFromOneToTheOther()
    {
        var move = Line(skipped: 2);
        var x = move.Layout.Select(p => p.X).ToList();
        Assert.Equal(x.Order().ToList(), x);
        for (var i = 1; i < move.Layout.Count; i++)
            Assert.Equal(WashingLineTransition.Gap, move.Layout[i].X - move.Layout[i].HalfWidth - (move.Layout[i - 1].X + move.Layout[i - 1].HalfWidth), 9);
        var a = move.Camera(0.17);
        var b = move.Camera(0.80);
        Assert.Equal(move.Layout[move.From].X, a.X, 9);
        Assert.Equal(move.Layout[move.To].X, b.X, 9);
        // The two layers are on screen at the start (outgoing) and the end (incoming), and far apart mid-way.
        Assert.True(move.At(0.5).Outgoing.OffsetX < move.At(0.5).Incoming.OffsetX);
    }

    [Fact]
    public void WashingLinePlannerPicksFromThePoolAtRandomButNeverTheSameTwice()
    {
        // Picks come in pairs: the gap to the next special move, then the option of the pool (1 = second).
        var planner = new AmbientPlanner(random: new Picks(0, 1, 0, 0, 0, 0));
        var keys = new List<string>();
        for (var day = 1; day < 12; day++)
        {
            if (planner.Choose(Day(day), Day(day + 1), true, true) is { Key: not "cut" } move)
                keys.Add(move.Key);
        }
        Assert.Equal(["washing-line", "page-turn", "washing-line"], keys.Take(3));
        for (var i = 1; i < keys.Count; i++)
            Assert.NotEqual(keys[i - 1], keys[i]);
    }

    [Fact]
    public void WashingLinePlannerHangsTheSkippedPhotosAndTheNeighboursOnTheLine()
    {
        var planner = new AmbientPlanner(random: new Picks(1));
        var skipped = new[] { new Slide("s1.jpg", false), new Slide("s2.jpg", false) };
        var to = new Slide("b.jpg", false, new DateTime(2024, 7, 9), Skipped: skipped);
        var around = new AmbientPlanner.Neighbours(
            Enumerable.Range(0, 5).Select(i => new Slide($"before{i}.jpg", false)).ToList(),
            Enumerable.Range(0, 5).Select(i => new Slide($"after{i}.jpg", false)).ToList());
        var move = Assert.IsType<WashingLineTransition>(planner.Choose(Day(1), to, true, true, around));
        Assert.Equal(["before2.jpg", "before3.jpg", "before4.jpg", "d1.jpg", "s1.jpg", "s2.jpg", "b.jpg", "after0.jpg", "after1.jpg", "after2.jpg"], move.Prints.Select(p => p.Path));
        Assert.Equal("d1.jpg", move.Prints[move.From].Path);
        Assert.Equal("b.jpg", move.Prints[move.To].Path);
        Assert.True(move.SkipsAhead);
    }

    [Fact]
    public void WashingLineGetsExtraRestTime()
    {
        Assert.Equal(TimeSpan.Zero, AmbientPlanner.ExtraHold(Line(), TimeSpan.FromSeconds(5.5)));
        Assert.Equal(TimeSpan.FromMilliseconds(300), AmbientPlanner.ExtraHold(Line(skipped: 2), TimeSpan.FromSeconds(6)));
        Assert.Equal(TimeSpan.FromMilliseconds(1300), AmbientPlanner.ExtraHold(Line(skipped: 2), TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void SamplerKeepsAFewLeftOutPhotosOnEachSlide()
    {
        var all = Enumerable.Range(0, 400).Select(i => new Slide($"{i}.jpg", false)).ToList();
        var (slides, _) = SlideSampler.Sample(all, 20, 0, new Random(1));
        Assert.Null(slides[0].Skipped);
        Assert.All(slides.Skip(1), s => Assert.InRange(s.Skipped!.Count, 1, SlideSampler.MaxSkippedShown));
        var order = slides.Select(s => int.Parse(s.Path[..^4])).ToList();
        for (var i = 1; i < slides.Count; i++)
            Assert.All(slides[i].Skipped!, s => Assert.InRange(int.Parse(s.Path[..^4]), order[i - 1] + 1, order[i] - 1));
    }

    [Fact]
    public void AFlightNeedsFiveHundredKilometres()
    {
        Assert.Equal(500, TravelTransition.MinKm);
        var amsterdam = At("Amsterdam", 52.37, 4.9);
        Assert.False(AmbientPlanner.IsFar(amsterdam, At("Frankfurt", 50.11, 8.68)));   // about 360 km: a car
        Assert.True(AmbientPlanner.IsShortTrip(amsterdam, At("Frankfurt", 50.11, 8.68)));
        Assert.True(AmbientPlanner.IsFar(amsterdam, At("Berlin", 52.52, 13.4)));        // about 580 km
    }

    [Fact]
    public void ShowsNotInTimeOrderTriggerNothingFromDatePlaceOrScene()
    {
        var planner = new AmbientPlanner(random: new Picks(0)) { Chronological = false };
        var a = At("Amsterdam", 52.37, 4.9);
        var b = At("Utrecht", 52.09, 5.12, 9);   // another day and place: no trigger
        var gap = AmbientOptions.Default.Gap.Min;
        for (var i = 1; i < gap; i++)
            Assert.Equal("cut", planner.Choose(a, b, true, true).Key);
        // Every few photos a move that fits: here a car (the places differ), never a page turn.
        Assert.Equal("trip-car", planner.Choose(a, b, true, true).Key);
        for (var i = 1; i < gap; i++)
            Assert.Equal("cut", planner.Choose(a, At("Shanghai", 31.23, 121.47, 20), true, true).Key);
        Assert.Equal("travel", planner.Choose(a, At("Shanghai", 31.23, 121.47, 20), true, true).Key);
    }

    [Fact]
    public void ShowsNotInTimeOrderFallBackToTheLightTable()
    {
        var planner = new AmbientPlanner(random: new Picks(0)) { Chronological = false };
        var a = At("Amsterdam", 52.37, 4.9);
        var b = At("Amsterdam centre", 52.371, 4.901, 9);
        var keys = Enumerable.Range(0, AmbientOptions.Default.Gap.Min).Select(_ => planner.Choose(a, b, true, true).Key).ToList();
        Assert.Equal("light-table", keys[^1]);
        Assert.DoesNotContain("page-turn", keys);
    }
}
