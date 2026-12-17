using PhotoGallery.Core.Music;
using PhotoGallery.Core.Slideshow;

namespace PhotoGallery.Core.Tests;

public sealed class BeatTests
{
    /// <summary>A steady song: a beat every half second (120 bpm), a bar start every 2 s, 100 s long.</summary>
    private static BeatGrid Steady() => new(
        Enumerable.Range(0, 200).Select(i => i * 0.5).ToList(),
        Enumerable.Range(0, 50).Select(i => i * 2.0).ToList());

    private sealed class FakeClock(BeatGrid? grid) : IBeatClock
    {
        public BeatGrid? Grid { get; set; } = grid;
        public TimeSpan? Position { get; set; } = TimeSpan.Zero;
        public int Generation { get; set; }
    }

    private static IReadOnlyList<Slide> Slides(int n) => Enumerable.Range(0, n).Select(i => new Slide($"{i}.jpg", false)).ToList();

    [Fact]
    public void PhraseEndIsTheNextFourBarEndAfterTheMinimum()
    {
        var grid = Steady(); // bars every 2 s, phrases of 4 bars = 8 s
        Assert.Equal(8.0, grid.PhraseEnd(1.0, 2.5, 14));
        Assert.Equal(16.0, grid.PhraseEnd(6.0, 2.5, 14));
        Assert.Equal(8.0, grid.PhraseEnd(5.4, 2.5, 14)); // 5.4 + 2.5 = 7.9: still before 8
    }

    [Fact]
    public void PhraseEndFallsBackToABarEndThenTheBeat()
    {
        var grid = Steady();
        Assert.Equal(10.0, grid.PhraseEnd(7.0, 2.5, 4.0)); // no phrase end within 4 s, a bar end is
        Assert.Null(new BeatGrid([0, 1, 2], [0]).PhraseEnd(1, 2.5, 14)); // not usable
    }

    [Fact]
    public void SnapPrefersBarStartsThenMiddleOfBarThenAnyBeat()
    {
        var grid = Steady(); // beats every 0.5 s, bars of 2 s
        Assert.Equal(4.0, grid.Snap(0, 3.5)); // the bar start at 4 is near enough: a main beat
        Assert.Equal(3.0, grid.Snap(0, 3.0)); // the middle of the bar on the plain time beats a bar start 1 s away
        Assert.Equal(1.0, grid.Snap(0, 1.2)); // only beats lie in reach
        Assert.Equal(5.0, grid.Snap(1.0, 4.0)); // a photo that came up on a half bar: next change on the plain time, a half bar
        Assert.Equal(6.0, grid.Snap(2.0, 3.7)); // bar start preferred to the beat at 5.5 (0.2 s further off)
    }

    [Fact]
    public void ChangesMostlyOnBarStartsAndPhotosVaryInLength()
    {
        var grid = Steady();
        var t = 0.0;
        var changes = new List<double>();
        for (var i = 0; i < 20; i++)
        {
            t = grid.Snap(t, 3.5);
            changes.Add(t);
        }
        Assert.True(changes.Count(grid.IsBarStart) >= 17, "most changes are on a main beat");
        var stays = changes.Zip(changes.Skip(1), (a, b) => b - a).ToList();
        Assert.All(stays, d => Assert.InRange(d, 0.5 * 3.5, 1.6 * 3.5));
    }

    [Fact]
    public void ShortBeatsFollowTheBeatWhenNoBarFitsTheTime()
    {
        // 1 s photos in bars of 2 s: bar starts only every second photo, the others on the beat between
        var grid = Steady();
        var t = 0.0;
        var starts = 0;
        for (var i = 0; i < 20; i++)
        {
            t = grid.Snap(t, 1.0);
            if (grid.IsBarStart(t))
                starts++;
        }
        Assert.InRange(starts, 8, 12);
    }

    [Fact]
    public void SongWithoutSteadyPulseIsNotUsed()
    {
        Assert.False(new BeatGrid([0, 1, 2], []).IsUsable); // too few beats
        var rubato = new BeatGrid(Enumerable.Range(0, 40).Select(i => i * 0.5 + (i % 2 == 0 ? 0 : 0.3)).ToList(), []);
        Assert.False(rubato.IsUsable);
        var slow = new BeatGrid(Enumerable.Range(0, 40).Select(i => i * 3.0).ToList(), []);
        Assert.False(slow.IsUsable);
        Assert.True(Steady().IsUsable);
        Assert.Equal(120, Steady().Bpm, 3);
    }

    [Fact]
    public void CatalogueReadsBeatsJsonAndSkipsUnusableSongs()
    {
        var beats = string.Join(",", Enumerable.Range(0, 40).Select(i => (i * 0.5).ToString(System.Globalization.CultureInfo.InvariantCulture)));
        var json = "{\"a\":{\"beats\":[" + beats + "],\"downbeats\":[0,2]},\"b\":{\"beats\":[1,2],\"downbeats\":[]}}";
        var catalogue = BeatCatalogue.Parse(json);
        Assert.NotNull(catalogue.GridOf("a"));
        Assert.Null(catalogue.GridOf("b"));
        Assert.Null(catalogue.GridOf("missing"));
        Assert.Null(BeatCatalogue.Load(Path.Combine(Path.GetTempPath(), "no-such-folder-" + Guid.NewGuid())).GridOf("a"));
    }

    [Fact]
    public void PhotoChangesOnTheNearestBarStart()
    {
        // 5 s per photo, first tick at song time 0.3 s: the plain time is 5.3 s, the bar start nearby is 6.0 s
        var clock = new FakeClock(Steady()) { Position = TimeSpan.FromSeconds(0.3) };
        var session = new SlideshowSession(Slides(3), TimeSpan.FromSeconds(5)) { Beats = clock };
        var moved = TimeSpan.Zero;
        for (var ms = 0; ms < 8000; ms += 50)
        {
            clock.Position = TimeSpan.FromSeconds(0.3 + ms / 1000.0);
            if (session.Tick(TimeSpan.FromMilliseconds(50)) == SlideStep.Moved)
            {
                moved = clock.Position.Value;
                break;
            }
        }
        Assert.Equal(1, session.Index);
        Assert.InRange(moved.TotalSeconds, 6.0 - SlideshowSession.BeatLead - 0.001, 6.0 - SlideshowSession.BeatLead + 0.06);
    }

    [Fact]
    public void WithoutGridPhotosKeepThePlainTime()
    {
        var clock = new FakeClock(null);
        var session = new SlideshowSession(Slides(2), TimeSpan.FromSeconds(5)) { Beats = clock };
        Assert.Equal(SlideStep.Stay, session.Tick(TimeSpan.FromSeconds(4.9)));
        Assert.Equal(SlideStep.Moved, session.Tick(TimeSpan.FromSeconds(0.2)));
    }

    [Fact]
    public void StandingSongClockCannotHoldAPhotoForever()
    {
        var clock = new FakeClock(Steady()) { Position = TimeSpan.FromSeconds(10) }; // never moves
        var session = new SlideshowSession(Slides(2), TimeSpan.FromSeconds(5)) { Beats = clock };
        var steps = 0;
        while (session.Tick(TimeSpan.FromMilliseconds(100)) != SlideStep.Moved && steps++ < 1000) { }
        Assert.Equal(1, session.Index);
        Assert.InRange(steps * 0.1, 8.4, 8.6); // longest stay + half a second: the safety net
    }

    [Fact]
    public void NewSongPlansAgainAndPauseKeepsTheMoment()
    {
        var clock = new FakeClock(Steady()) { Position = TimeSpan.FromSeconds(1) };
        var session = new SlideshowSession(Slides(3), TimeSpan.FromSeconds(5)) { Beats = clock };
        session.Tick(TimeSpan.FromSeconds(0.1)); // planned for song time ~ 6.0
        clock.Generation++;
        clock.Position = TimeSpan.FromSeconds(0.2); // the next song starts
        Assert.Equal(SlideStep.Stay, session.Tick(TimeSpan.FromSeconds(0.1)));
        session.Pause();
        clock.Position = TimeSpan.FromSeconds(50);
        Assert.Equal(SlideStep.Stay, session.Tick(TimeSpan.FromSeconds(10)));
        session.Resume();
        clock.Position = TimeSpan.FromSeconds(0.6);
        Assert.Equal(SlideStep.Stay, session.Tick(TimeSpan.FromSeconds(0.1)));
    }

    [Fact]
    public void NextAndBackStillMoveAtOnce()
    {
        var clock = new FakeClock(Steady());
        var session = new SlideshowSession(Slides(3), TimeSpan.FromSeconds(5)) { Beats = clock };
        Assert.Equal(SlideStep.Moved, session.Next());
        Assert.Equal(SlideStep.Moved, session.Back());
        Assert.Equal(0, session.Index);
    }

    [Fact]
    public void ShippedBeatsJsonIsReadable()
    {
        var folder = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "PhotoGallery.App", "Assets", "music"));
        var catalogue = BeatCatalogue.Load(folder);
        var songs = MusicCatalogue.Load(folder).Tracks.Where(t => t.File is not null && !t.Pending).ToList();
        Assert.NotEmpty(songs);
        var withBeats = songs.Count(t => catalogue.GridOf(t.Id) is not null);
        Assert.True(withBeats >= songs.Count * 0.8, $"{withBeats} of {songs.Count} songs have a usable grid");
    }

    private static SlidePlace Far() => new(52.37, 4.9, "Amsterdam");

    private static IEnumerable<IStretchableMove> Moves()
    {
        yield return new LightTableTransition();
        yield return new PageTurnTransition();
        yield return new TravelTransition(Far(), new SlidePlace(31.2, 121.5, "Shanghai"));
        yield return new TripTransition(Far(), new SlidePlace(52.4, 5.0, "Zaandam"), TripVehicle.Car);
    }

    [Fact]
    public void MovesEndOnABeatAndStayWithinTheirSpeedLimits()
    {
        var grid = Steady(); // beats every 0.5 s, bars of 2 s
        foreach (var move in Moves())
        {
            foreach (var start in new[] { 0.0, 1.0, 3.5, 10.5 })
            {
                var length = MoveTiming.Fit(move, grid, start);
                var natural = move.NaturalDuration.TotalSeconds;
                var (min, max) = move.StretchRange;
                Assert.InRange(length.TotalSeconds, min * natural - 0.001, max * natural + 0.001);
                Assert.True(grid.Beats.Any(b => Math.Abs(b - (start + length.TotalSeconds)) < 0.001), $"{move.Key} from {start} ends on a beat");
            }
        }
    }

    [Fact]
    public void MovesPreferToEndOnBarStarts()
    {
        var grid = Steady();
        var bars = 0;
        var total = 0;
        foreach (var move in Moves())
            foreach (var start in new[] { 0.0, 2.0, 4.0, 6.0 }) // starts on bar starts
            {
                total++;
                if (grid.IsBarStart(start + MoveTiming.Fit(move, grid, start).TotalSeconds))
                    bars++;
            }
        Assert.True(bars >= total - 2, $"{bars} of {total} moves end on a bar start");
    }

    [Fact]
    public void MoveStaysAsDesignedWithoutBeats()
    {
        var move = new LightTableTransition();
        Assert.Equal(move.NaturalDuration, MoveTiming.Fit(move, null, 3));
        Assert.Equal(move.NaturalDuration, MoveTiming.Fit(move, new BeatGrid([0, 1], []), 3));
        Assert.Equal(1, move.Stretch);
    }

    [Fact]
    public void StretchedMoveFramesStillStartAndEndAtRest()
    {
        var move = new LightTableTransition { Stretch = 1.4 };
        Assert.Equal(2.8, move.Duration.TotalSeconds, 3);
        var end = move.At(1);
        Assert.Equal(0, end.Outgoing.Opacity);
        Assert.Equal(LayerFrame.Shown, end.Incoming);
    }

    [Fact]
    public void SessionKnowsHowLongEachSlideReallyStayed()
    {
        var session = new SlideshowSession(Slides(3), TimeSpan.FromSeconds(5));
        session.Tick(TimeSpan.FromSeconds(2));
        session.Hold(TimeSpan.FromSeconds(3)); // a hold changes when the slide goes, not how long it was on show
        session.Pause();
        session.Tick(TimeSpan.FromSeconds(10)); // paused time does not count
        session.Resume();
        Assert.Equal(TimeSpan.FromSeconds(2), session.Stay);
        session.Next();
        Assert.Equal(TimeSpan.FromSeconds(2), session.LastStay);
        Assert.Equal(TimeSpan.Zero, session.Stay);
        session.Tick(TimeSpan.FromSeconds(1.5));
        session.End();
        Assert.Equal(TimeSpan.FromSeconds(1.5), session.LastStay);
    }

    [Fact]
    public void RecordedScriptHoldsWhatReallyHappened()
    {
        var recorder = new PhotoGallery.Core.Video.ShowRecorder();
        var slides = Slides(2);
        recorder.Step(slides[0], SlideTransitions.Cut, TimeSpan.FromSeconds(5));
        recorder.CloseStep(TimeSpan.FromSeconds(3.2)); // changed on a beat earlier than planned
        recorder.Step(slides[1], new LightTableTransition { Stretch = 1.5 }, TimeSpan.FromSeconds(5));
        recorder.CloseStep(TimeSpan.FromSeconds(1)); // stepped past: never shorter than its move
        var script = recorder.Finish();
        Assert.Equal(TimeSpan.FromSeconds(3.2), script.Steps[0].Hold);
        Assert.Equal(TimeSpan.FromSeconds(3), script.Steps[1].Hold);
    }

    [Fact]
    public void LoadingAndFlyingDoNotUseUpThePhotosTime()
    {
        var session = new SlideshowSession(Slides(3), TimeSpan.FromSeconds(4));
        session.Next();
        var token = session.BeginMove();
        for (var i = 0; i < 20; i++)
            Assert.Equal(SlideStep.Stay, session.Tick(TimeSpan.FromSeconds(1))); // 20 s of page loading and flight
        session.MoveSettled(token, TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(2.5)); // the flight took 8 s
        Assert.Equal(2.5, session.RemainingSeconds(), 3); // it then rests the minimum, not 0
        Assert.Equal(SlideStep.Stay, session.Tick(TimeSpan.FromSeconds(2.4)));
        Assert.Equal(SlideStep.Moved, session.Tick(TimeSpan.FromSeconds(0.2)));
    }

    [Fact]
    public void ShortMoveCountsTowardsThePhotosTime()
    {
        var session = new SlideshowSession(Slides(3), TimeSpan.FromSeconds(6));
        session.Next();
        var token = session.BeginMove();
        session.MoveSettled(token, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2.5));
        Assert.Equal(4.0, session.RemainingSeconds(), 3); // 6 s minus the 2 s the move took
    }

    [Fact]
    public void MoveSteppedPastDoesNotSettleTheNextPhoto()
    {
        var session = new SlideshowSession(Slides(4), TimeSpan.FromSeconds(4));
        session.Next();
        var old = session.BeginMove();
        session.Next(); // a key during the move
        session.MoveSettled(old, TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(2.5));
        Assert.Equal(4.0, session.RemainingSeconds(), 3);
        var token = session.BeginMove();
        session.Tick(TimeSpan.FromSeconds(SlideshowSession.MaxMove.TotalSeconds + 1)); // a move that never reports back
        Assert.True(session.RemainingSeconds() > 0);
        Assert.Equal(SlideStep.Stay, session.Tick(TimeSpan.FromSeconds(1)));
        session.MoveSettled(token, TimeSpan.Zero, TimeSpan.Zero); // late report: ignored
    }

    [Fact]
    public void PhotoAfterAMoveRestsEvenWhenTheBeatWouldChangeItEarly()
    {
        var clock = new FakeClock(Steady());
        var session = new SlideshowSession(Slides(3), TimeSpan.FromSeconds(4)) { Beats = clock };
        session.Next();
        var token = session.BeginMove();
        session.MoveSettled(token, TimeSpan.FromSeconds(7), TimeSpan.FromSeconds(3.5));
        var settled = 40.0; // song position when the move ended
        var shown = 0.0;
        while (shown < 20)
        {
            clock.Position = TimeSpan.FromSeconds(settled + shown);
            if (session.Tick(TimeSpan.FromSeconds(0.05)) == SlideStep.Moved)
                break;
            shown += 0.05;
        }
        Assert.InRange(shown, 3.4, 6); // never before the rest (3.5 s) is over, on a beat soon after
        var off = (settled + shown + SlideshowSession.BeatLead) % 0.5;
        Assert.True(off < 0.1 || off > 0.4, $"changed {off:0.00} s from a beat");
    }

    [Fact]
    public void RemainingTimeFollowsTheBeatTheSlideWillChangeOn()
    {
        var clock = new FakeClock(Steady()) { Position = TimeSpan.FromSeconds(40) };
        var session = new SlideshowSession(Slides(3), TimeSpan.FromSeconds(3.5)) { Beats = clock };
        var left = session.RemainingSeconds();
        Assert.InRange(left, 1.7, 5.6);
        Assert.Equal(0.0, (40 + left + SlideshowSession.BeatLead) % 0.5, 2);
    }

    [Fact]
    public void MoveStillRunningIsNeverCutOff()
    {
        var session = new SlideshowSession(Slides(3), TimeSpan.FromSeconds(3.5));
        session.Next();
        var token = session.BeginMove();
        var move = TimeSpan.FromSeconds(3.8); // longer than the photo's time, starts running now
        session.MoveSettled(token, move, TimeSpan.FromSeconds(2.5), move);
        var shown = 0.0;
        while (session.Tick(TimeSpan.FromSeconds(0.1)) != SlideStep.Moved && shown < 20)
            shown += 0.1;
        Assert.InRange(shown, 3.8 + 2.5 - 0.15, 3.8 + 2.5 + 0.15); // the move plays fully, then the photo rests
    }
}
