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
    public void SnapPrefersBarStartThenBeatThenPlainTime()
    {
        var grid = Steady();
        Assert.Equal(6.0, grid.Snap(5.3, 1.5)); // the bar start at 6 is within 1.5 s
        Assert.Equal(5.5, grid.Snap(5.4, 0.2)); // the bar is out of reach, the beat at 5.5 is not
        Assert.Equal(5.3, grid.Snap(5.3, 0.1)); // nothing close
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
        Assert.InRange(steps * 0.1, 6.4, 6.6); // plain time + the window (1.5 s) - the safety net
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
}
