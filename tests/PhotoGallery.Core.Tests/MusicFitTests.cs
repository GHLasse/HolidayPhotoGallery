using PhotoGallery.Core.Music;
using PhotoGallery.Core.Slideshow;

namespace PhotoGallery.Core.Tests;

public sealed class MusicFitTests
{
    private static Song Track(string id, double seconds, string? role = null) =>
        new(id, MusicSources.Lyria, id + ".mp3", id, id, "x", "x", seconds, [], [], [], role);

    private static List<Slide> Photos(int n, int videos = 0) =>
        Enumerable.Range(0, n).Select(i => new Slide($"p{i}.jpg", i < videos)).ToList();

    private static MusicPlan Plan(params Song[] songs) => new(songs, MusicReason.Scenery);

    [Fact]
    public void TargetUsesTheAimedTimePerPhoto()
    {
        Assert.Equal(100 * 3.5, MusicFit.TargetSeconds(Photos(100), false), 6);
        Assert.Equal(5 + 98 * 3.5 + 2 * 10, MusicFit.TargetSeconds(Photos(100, 2), true), 6);
    }

    [Fact]
    public void LastSongIsPickedForTheBestLength()
    {
        // 60 photos want 210 s: 180 s is not enough; 300 s would leave a long tail.
        var plan = Plan(Track("a", 180), Track("b", 300), Track("c", 100), Track("d", 40)); // c is the first that ends the show within a minute of the shortest
        var fit = MusicFit.Fit(Photos(60), plan, false, false);
        Assert.Equal(["a", "c"], fit.Songs.Select(s => s.Id));
        Assert.Equal(280, fit.SongSeconds);
    }

    [Fact]
    public void ASongThatCoversTheShowKeepsItsPlaceInTheOrder()
    {
        // 60 photos want 210 s: the first song in the order covers that, though a shorter one would too.
        var fit = MusicFit.Fit(Photos(60), Plan(Track("a", 300), Track("b", 220)), false, false);
        Assert.Equal(["a"], fit.Songs.Select(s => s.Id));
    }

    [Fact]
    public void OnlyTheSameKindOfSongIsPickedForLength()
    {
        var plan = Plan(Track("a", 100), Track("c", 130), Track("b", 111, MusicRoles.Party));
        var fit = MusicFit.Fit(Photos(60), plan, false, false); // wants 210 s: c ends it, the party song is another kind
        Assert.Equal(["a", "c"], fit.Songs.Select(s => s.Id));
    }

    [Fact]
    public void ThePickedSongPlaysFirstAndStays()
    {
        var plan = Plan(Track("mine", 60), Track("a", 100), Track("b", 150));
        var fit = MusicFit.Fit(Photos(60), plan, true, false); // wants 210 s
        Assert.Equal("mine", fit.Songs[0].Id);
        Assert.Equal(["mine", "a", "b"], fit.Songs.Select(s => s.Id));
    }

    [Fact]
    public void ShortPoolStartsOverInsteadOfGoingSilent()
    {
        var fit = MusicFit.Fit(Photos(200), Plan(Track("a", 120), Track("b", 120)), false, false); // wants 700 s
        Assert.True(fit.SongSeconds >= 700);
        Assert.Equal("a", fit.Songs[2].Id);
    }

    [Fact]
    public void NoSongsMeansNoFit()
    {
        Assert.False(MusicFit.Fit(Photos(5), MusicPlan.None, false, false).HasMusic);
    }

    [Theory]
    [InlineData(100, 20, 0, 5)]   // plenty of time: 5 s each
    [InlineData(70, 20, 0, 3.5)]
    [InlineData(10, 20, 0, 2)]    // too little: the shortest time
    [InlineData(1000, 10, 0, 8)]  // too few photos: at most 8 s
    [InlineData(100, 10, 1, 8)]
    [InlineData(60, 10, 1, 5)]
    public void PhotoTimeIsSpreadOverWhatIsLeft(double left, int photos, int videos, double expected) =>
        Assert.Equal(expected, MusicFit.PhotoSeconds(left, photos, videos), 6);

    [Fact]
    public void FittedSessionEndsWithTheBudget()
    {
        var slides = Photos(20);
        var session = new SlideshowSession(slides, TimeSpan.FromSeconds(5));
        session.FitTo(TimeSpan.FromSeconds(70)); // 3.5 s each
        Assert.True(session.IsFitted);
        Assert.Equal(3.5, session.PhotoTime.TotalSeconds, 6);
        var total = TimeSpan.Zero;
        var step = TimeSpan.FromMilliseconds(100);
        while (!session.IsFinished && total < TimeSpan.FromMinutes(5))
        {
            session.Tick(step);
            total += step;
        }
        Assert.True(session.IsFinished);
        Assert.InRange(total.TotalSeconds, 69.5, 70.5);
    }

    [Fact]
    public void SkippingSpreadsTheRestOverTheRemainingTime()
    {
        var session = new SlideshowSession(Photos(10), TimeSpan.FromSeconds(5));
        session.FitTo(TimeSpan.FromSeconds(40)); // 4 s each
        Assert.Equal(4, session.PhotoTime.TotalSeconds, 6);
        session.Tick(TimeSpan.FromSeconds(3));
        for (var i = 0; i < 5; i++)
            session.Next(); // skipped five photos after 3 s: 37 s left for 5 photos, at most 8 s each
        Assert.Equal(7.4, session.PhotoTime.TotalSeconds, 6);
    }

    [Fact]
    public void LongVideosAreCutToThirtySeconds()
    {
        var slides = new List<Slide> { new("v.mp4", true), new("p.jpg", false) };
        var session = new SlideshowSession(slides, TimeSpan.FromSeconds(5));
        session.FitTo(TimeSpan.FromSeconds(100));
        Assert.True(session.WaitsForVideo);
        Assert.Equal(SlideStep.Stay, session.Tick(TimeSpan.FromSeconds(29)));
        Assert.Equal(SlideStep.Moved, session.Tick(TimeSpan.FromSeconds(1.5)));
        Assert.Equal(1, session.Index);
    }

    [Fact]
    public void VideosPlayToTheirEndWithoutFitting()
    {
        var session = new SlideshowSession([new Slide("v.mp4", true), new Slide("p.jpg", false)], TimeSpan.FromSeconds(5));
        Assert.Equal(SlideStep.Stay, session.Tick(TimeSpan.FromSeconds(100)));
        Assert.False(session.IsFitted);
        Assert.Equal(5, session.PhotoTime.TotalSeconds);
    }

    [Fact]
    public void PausedTimeDoesNotUseUpTheBudget()
    {
        var session = new SlideshowSession(Photos(10), TimeSpan.FromSeconds(5));
        session.FitTo(TimeSpan.FromSeconds(40));
        session.Pause();
        session.Tick(TimeSpan.FromSeconds(60));
        session.Resume();
        session.Next();
        Assert.Equal(40.0 / 9, session.PhotoTime.TotalSeconds, 5);
    }

    [Fact]
    public void A_show_that_runs_past_its_songs_takes_one_not_heard_yet()
    {
        var a = Track("a", 150);
        var b = Track("b", 160);
        Assert.Equal(b, MusicFit.NextSong([a], [a, b]));
        Assert.Equal(a, MusicFit.NextSong([a, b], [a, b]));
        Assert.Equal(a, MusicFit.NextSong([a], [a]));
    }

    [Fact]
    public void The_session_knows_how_long_the_show_still_has_to_run()
    {
        var session = new SlideshowSession(Photos(10), TimeSpan.FromSeconds(4));
        Assert.Equal(40, session.SecondsStillToShow, 3);
        session.Tick(TimeSpan.FromSeconds(1));
        Assert.Equal(39, session.SecondsStillToShow, 3);
        session.End();
        Assert.Equal(0, session.SecondsStillToShow);
    }
}
