using PhotoGallery.Core.Slideshow;

namespace PhotoGallery.Core.Tests;

public sealed class SlideshowTests
{
    private static SlideCandidate Photo(string name, int rating = 0) => new($"{name}.jpg", false, rating);

    private static string[] Names(IReadOnlyList<Slide> slides) => slides.Select(s => Path.GetFileNameWithoutExtension(s.Path)).ToArray();

    [Fact]
    public void RejectedPhotosAreNeverShown()
    {
        var slides = SlidePlaylist.Build([Photo("a"), Photo("b") with { Rejected = true }, Photo("c")]);
        Assert.Equal(["a", "c"], Names(slides));
    }

    [Fact]
    public void PrivatePhotosOnlyInPrivateMode()
    {
        SlideCandidate[] photos = [Photo("a"), Photo("b") with { IsPrivate = true }];
        Assert.Equal(["a"], Names(SlidePlaylist.Build(photos)));
        Assert.Equal(["a", "b"], Names(SlidePlaylist.Build(photos, showPrivate: true)));
    }

    [Fact]
    public void MinimumRatingKeepsPhotosAndVideosWithEnoughStars()
    {
        SlideCandidate[] photos = [Photo("a", 2), Photo("b", 4), new("v.mp4", true, 5), Photo("c")];
        Assert.Equal(["b", "v"], Names(SlidePlaylist.Build(photos, minRating: 4)));
        Assert.Equal(4, SlidePlaylist.Build(photos, minRating: 0).Count);
        Assert.True(SlidePlaylist.Build(photos, minRating: 4)[1].IsVideo);
    }

    [Fact]
    public void AStackIsShownOnceByItsCover()
    {
        var slides = SlidePlaylist.Build(
        [
            Photo("a"),
            Photo("s1") with { StackKey = "s" },
            Photo("s2") with { StackKey = "s", IsStackBest = true },
            Photo("s3") with { StackKey = "s" },
            Photo("b"),
        ]);
        Assert.Equal(["a", "s2", "b"], Names(slides));
    }

    [Fact]
    public void AStackWithoutItsCoverIsShownByItsFirstPhoto()
    {
        // e.g. the cover is rejected, or only some shots of the stack were selected
        var slides = SlidePlaylist.Build(
        [
            Photo("s1") with { StackKey = "s" },
            Photo("s2") with { StackKey = "s", IsStackBest = true, Rejected = true },
            Photo("s3") with { StackKey = "s" },
        ]);
        Assert.Equal(["s1"], Names(slides));
    }

    [Fact]
    public void TheSamePhotoIsShownOnce()
    {
        Assert.Single(SlidePlaylist.Build([Photo("a"), Photo("a")]));
    }

    private static SlideshowSession Session(params Slide[] slides) => new(slides, TimeSpan.FromSeconds(5));

    private static readonly Slide A = new("a.jpg", false), B = new("b.jpg", false), V = new("v.mp4", true);

    [Fact]
    public void APhotoStaysForTheTimePerPhoto()
    {
        var show = Session(A, B);
        Assert.Equal(SlideStep.Stay, show.Tick(TimeSpan.FromSeconds(4.9)));
        Assert.Equal(0.98, show.Progress, 3);
        Assert.Equal(SlideStep.Moved, show.Tick(TimeSpan.FromSeconds(0.2)));
        Assert.Same(B, show.Current);
        Assert.Equal(0, show.Progress);
    }

    [Fact]
    public void TheShowFinishesAfterTheLastSlide()
    {
        var show = Session(A);
        Assert.Equal(SlideStep.Finished, show.Tick(TimeSpan.FromSeconds(5)));
        Assert.True(show.IsFinished);
        Assert.Equal(SlideStep.Stay, show.Tick(TimeSpan.FromSeconds(5)));
        Assert.Equal(SlideStep.Stay, show.Next());
    }

    [Fact]
    public void PausedTheTimeStandsStillButNextAndBackStillMove()
    {
        var show = Session(A, B);
        show.TogglePause();
        Assert.Equal(SlideStep.Stay, show.Tick(TimeSpan.FromMinutes(1)));
        Assert.Same(A, show.Current);
        Assert.Equal(SlideStep.Moved, show.Next());
        Assert.True(show.IsPaused);
        Assert.Equal(SlideStep.Moved, show.Back());
        Assert.Same(A, show.Current);
        show.TogglePause();
        Assert.Equal(SlideStep.Moved, show.Tick(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void BackOnTheFirstSlideStartsItsTimeAgain()
    {
        var show = Session(A, B);
        show.Tick(TimeSpan.FromSeconds(4));
        Assert.Equal(SlideStep.Moved, show.Back());
        Assert.Same(A, show.Current);
        Assert.Equal(SlideStep.Stay, show.Tick(TimeSpan.FromSeconds(4)));
    }

    [Fact]
    public void NextAndBackStartTheTimeAgain()
    {
        var show = Session(A, B, A);
        show.Tick(TimeSpan.FromSeconds(4));
        show.Next();
        Assert.Equal(SlideStep.Stay, show.Tick(TimeSpan.FromSeconds(4)));
    }

    [Fact]
    public void AVideoPlaysToItsEnd()
    {
        var show = Session(V, A);
        Assert.True(show.WaitsForVideo);
        Assert.Equal(SlideStep.Stay, show.Tick(TimeSpan.FromMinutes(10)));
        Assert.Equal(SlideStep.Moved, show.VideoEnded());
        Assert.Same(A, show.Current);
        Assert.Equal(SlideStep.Stay, show.VideoEnded()); // a late end of the video before doesn't skip the photo
    }

    [Fact]
    public void AVideoThatCannotPlayStaysLikeAPhoto()
    {
        var show = Session(V, A);
        show.VideoFailed();
        Assert.False(show.WaitsForVideo);
        Assert.Equal(SlideStep.Moved, show.Tick(TimeSpan.FromSeconds(5)));
        Assert.True(show.WaitsForVideo == false && show.Current == A);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(5, 5)]
    [InlineData(600, 60)]
    public void TheTimePerPhotoStaysSensible(int seconds, int expected) =>
        Assert.Equal(TimeSpan.FromSeconds(expected), SlideshowSession.PhotoTimeOf(seconds));

    [Fact]
    public void TheShowCanStartAtAnySlide()
    {
        Assert.Same(B, new SlideshowSession([A, B], TimeSpan.FromSeconds(3), startAt: 1).Current);
        Assert.Same(B, new SlideshowSession([A, B], TimeSpan.FromSeconds(3), startAt: 9).Current);
        Assert.Throws<ArgumentException>(() => new SlideshowSession([], TimeSpan.FromSeconds(3)));
    }

    [Fact]
    public void Remaining_is_the_time_the_photo_still_stays_including_a_hold()
    {
        var session = new SlideshowSession([A, B], TimeSpan.FromSeconds(5));
        Assert.Equal(TimeSpan.FromSeconds(5), session.Remaining);
        session.Tick(TimeSpan.FromSeconds(2));
        Assert.Equal(TimeSpan.FromSeconds(3), session.Remaining);
        session.Hold(TimeSpan.FromSeconds(4)); // a long move: the photo gets its time back after it
        Assert.Equal(TimeSpan.FromSeconds(7), session.Remaining);
        session.Tick(TimeSpan.FromSeconds(8));
        Assert.Same(B, session.Current);
        Assert.Equal(TimeSpan.FromSeconds(5), session.Remaining);
    }

    [Fact]
    public void EndingFinishesOnce()
    {
        var show = Session(A, B);
        show.Pause();
        Assert.Equal(SlideStep.Finished, show.End());
        Assert.False(show.IsPaused);
        Assert.Equal(SlideStep.Stay, show.End());
    }

    [Fact]
    public void WithAnimationsOffSlidesCut()
    {
        Assert.Equal(TimeSpan.Zero, SlideTransitions.Between(false).Duration);
        Assert.Equal(TimeSpan.Zero, SlideTransitions.Opening(false).Duration);
        Assert.Equal(TimeSpan.Zero, SlideTransitions.Closing(false).Duration);
        Assert.Equal(new TransitionFrame(LayerFrame.Hidden, LayerFrame.Shown), Assert.Single(SlideTransitions.Sample(SlideTransitions.Cut)).Frame);
    }

    [Fact]
    public void TheFadeDissolvesTheNextSlideOverTheOneBefore()
    {
        var fade = SlideTransitions.Between(true);
        Assert.Equal("fade", fade.Key);
        Assert.Equal(0, fade.At(0).Incoming.Opacity, 6);
        Assert.Equal(1, fade.At(0).Outgoing.Opacity, 6);
        Assert.Equal(0.5, fade.At(0.5).Incoming.Opacity, 6);
        Assert.Equal(0.75, fade.At(0.5).Outgoing.Opacity, 6); // a little behind: the overlap hardly dims
        Assert.Equal(new TransitionFrame(LayerFrame.Hidden, LayerFrame.Shown), fade.At(1));
    }

    [Fact]
    public void TheSlideGoingOutFadesSmoothlyToTheEnd()
    {
        // A landscape's sides beside a portrait coming in must fade, not vanish at the end (Lasse 2026-12-12).
        var frames = SlideTransitions.Sample(SlideTransitions.Between(true), 41).Select(f => f.Frame.Outgoing.Opacity).ToList();
        Assert.True(frames.Zip(frames.Skip(1)).All(p => p.Second <= p.First));
        Assert.True(frames.Zip(frames.Skip(1)).Max(p => p.First - p.Second) < 0.1); // no jump between any two moments
        Assert.Equal(0, frames[^1], 6);
    }

    [Fact]
    public void TheShowFadesInFromAndOutToBlack()
    {
        var open = SlideTransitions.Opening(true);
        Assert.Equal(0, open.At(0).Incoming.Opacity, 6);
        Assert.Equal(1, open.At(1).Incoming.Opacity, 6);
        var close = SlideTransitions.Closing(true);
        Assert.Equal(1, close.At(0).Outgoing.Opacity, 6);
        Assert.Equal(0, close.At(1).Outgoing.Opacity, 6);
        Assert.Equal(0, close.At(0.5).Incoming.Opacity);
    }

    [Fact]
    public void SamplesRunEvenlyFromStartToEnd()
    {
        var frames = SlideTransitions.Sample(SlideTransitions.Between(true), 5);
        Assert.Equal([0, 0.25, 0.5, 0.75, 1], frames.Select(f => f.T).ToArray());
        Assert.True(frames.Zip(frames.Skip(1)).All(p => p.Second.Frame.Incoming.Opacity >= p.First.Frame.Incoming.Opacity));
    }

    [Fact]
    public void EasingsRunFromZeroToOne()
    {
        foreach (var ease in new Func<double, double>[] { Easing.Linear, Easing.SineInOut, Easing.CubicIn, Easing.CubicOut })
        {
            Assert.Equal(0, ease(0), 6);
            Assert.Equal(1, ease(1), 6);
            Assert.Equal(1, ease(2), 6);
        }
    }

    [Fact]
    public void LayersBlendInBetween()
    {
        var mid = LayerFrame.Lerp(new LayerFrame(0, 1, 0, 0), new LayerFrame(1, 2, 0.5, -0.5), 0.5);
        Assert.Equal(new LayerFrame(0.5, 1.5, 0.25, -0.25), mid);
    }
}
