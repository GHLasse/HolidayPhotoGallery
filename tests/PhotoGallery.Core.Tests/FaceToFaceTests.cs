using PhotoGallery.Core.Discover;
using PhotoGallery.Core.Faces;
using PhotoGallery.Core.Slideshow;

namespace PhotoGallery.Core.Tests;

public sealed class FaceToFaceTests
{
    private static SlideFace Face(string name, double x = 0.4, double y = 0.3, double size = 0.2) => new(name, new FaceBox(x, y, size * 0.75, size));

    private static Slide Photo(string name, params SlideFace[] faces) => new($"{name}.jpg", false, new DateTime(2024, 7, 1), Faces: faces);

    private static PeopleTie Tie(string a, string b) => new(a, b, 3, 0, 3, [], []);

    private static PersonLinks Links(params (string, string)[] pairs) =>
        new(new PeopleGraphData([], pairs.Select(p => Tie(p.Item1, p.Item2)).ToList()));

    private static FaceToFaceTransition Move(double aspectA = 1.5, double aspectB = 0.75, bool graph = false, int others = 3)
    {
        var a = Photo("a", Face("Mia"));
        var b = Photo("b", Face("Tom", 0.3, 0.2, 0.25));
        var people = Enumerable.Range(0, others).Select(i => new FacePerson($"P{i}", $"p{i}.jpg", new FaceBox(0.4, 0.3, 0.15, 0.2))).ToList();
        var move = new FaceToFaceTransition(a, a.Faces![0], b, b.Faces![0], people, [(0, 2), (2, 3), (1, 3)], graph);
        move.Fit(aspectA, aspectB, 16.0 / 9);
        return move;
    }

    [Fact]
    public void LastsFourPointTwoSecondsOrALittleLongerInGraphMode()
    {
        Assert.Equal(TimeSpan.FromSeconds(4.2), Move().Duration);
        Assert.Equal(TimeSpan.FromSeconds(4.6), Move(graph: true).Duration);
    }

    [Theory]
    [InlineData(1.5, 0.75)]
    [InlineData(0.75, 1.5)]
    [InlineData(1.78, 1.0)]
    [InlineData(3.0, 1.5)]
    public void StartsOnTheFirstPhotoAndEndsExactlyOnTheSecondFullScreen(double aspectA, double aspectB)
    {
        var move = Move(aspectA, aspectB);
        Assert.Equal(new TransitionFrame(LayerFrame.Shown, LayerFrame.Hidden), move.At(0));
        Assert.Equal(new TransitionFrame(LayerFrame.Hidden, LayerFrame.Shown), move.At(1));
        // Just before the ends the layers are as good as at rest.
        var start = move.At(0.0001);
        Assert.Equal(1, start.Outgoing.Scale, 2);
        Assert.Equal(0, start.Outgoing.OffsetX, 2);
        var end = move.At(0.9999).Incoming;
        Assert.Equal(1, end.Scale, 2);
        Assert.Equal(0, end.OffsetX, 2);
        Assert.Equal(0, end.OffsetY, 2);
        Assert.Equal(0, FaceToFaceTransition.Background(0), 12);
        Assert.Equal(0, FaceToFaceTransition.Background(1), 12);
        // At the end the second photo is no longer cut to a circle: the circle reaches past every corner.
        Assert.True(move.CutRadiusB(1) > move.RingRadius);
    }

    [Fact]
    public void CameraZoomsSoTheRingIsAboutAThirdOfTheScreenHeightsTenthAndNeverOvershoots()
    {
        var a = Photo("a", Face("Mia", size: 0.1));
        var b = Photo("b", Face("Tom"));
        var move = new FaceToFaceTransition(a, a.Faces![0], b, b.Faces![0], [], []);
        move.Fit(1.5, 0.75, 16.0 / 9);
        var zoomed = move.Camera(0.36); // the zoom has arrived, the slow drift has not started
        Assert.Equal(FaceToFaceTransition.RingScreenHeight, move.RingRadius * zoomed.Zoom, 3);
        var zooms = Enumerable.Range(0, 101).Select(i => move.Camera(i / 100.0).Zoom).ToList();
        Assert.True(zooms.Max() < 4);
        Assert.All(zooms, z => Assert.True(z > 0.5));
        Assert.Equal(1, zooms[0], 9);
    }

    [Fact]
    public void FacesPopInOneAfterAnotherAndLeaveBeforeTheSecondPhotoOpens()
    {
        var move = Move();
        Assert.Equal(0, FaceToFaceTransition.Appear(0, 0.27), 9);
        Assert.Equal(1, FaceToFaceTransition.Appear(0, 0.4), 9);
        Assert.True(FaceToFaceTransition.Appear(0, 0.32) > FaceToFaceTransition.Appear(1, 0.32));
        Assert.Equal(0, FaceToFaceTransition.Gone(0.8), 9);
        Assert.Equal(1, FaceToFaceTransition.Gone(0.6), 9);
        Assert.Equal(0, FaceToFaceTransition.ShowB(0.2), 9);
        Assert.Equal(1, FaceToFaceTransition.ShowB(0.5), 9);
        Assert.Equal(1, FaceToFaceTransition.LineProgress(0.6), 9);
        Assert.Equal(0, FaceToFaceTransition.LineProgress(0.4), 9);
        // The other faces lie apart from the two main faces.
        var spot = move.OtherPlace(0);
        Assert.True(Math.Abs(spot.X - move.FaceAPosition.X) + Math.Abs(spot.Y - move.FaceAPosition.Y) > 0);
        Assert.True(spot.Radius > 0 && spot.Radius < move.RingRadius);
    }

    [Fact]
    public void TheSecondFaceLandsOnTheSideOfTheFirstFaceThatHasRoom()
    {
        var left = Move();
        Assert.True(left.FaceBPosition.X > left.FaceAPosition.X || left.FaceBPosition.X < left.FaceAPosition.X);
        var a = Photo("a", Face("Mia", 0.7)); // the face right of the middle: the other face goes left
        var b = Photo("b", Face("Tom"));
        var move = new FaceToFaceTransition(a, a.Faces![0], b, b.Faces![0], [], []);
        move.Fit(1.5, 1.5, 16.0 / 9);
        Assert.True(move.FaceBPosition.X < move.FaceAPosition.X);
    }

    [Fact]
    public void FacesOfAPhotoAreUprightNamedAndWithoutHiddenPeople()
    {
        var people = new[]
        {
            new PersonTag("Mia", new FaceBox(0.1, 0.2, 0.2, 0.3)),
            new PersonTag("Tom", new FaceBox(0.5, 0.2, 0.2, 0.3)),
            new PersonTag("", new FaceBox(0.7, 0.2, 0.1, 0.1)),
        };
        var faces = SlideFaces.Of(people, 1, ["tom"]);
        Assert.Equal(["Mia"], faces.Select(f => f.Name));
        // Turned a quarter, the box moves to where the face is on the upright photo.
        var turned = SlideFaces.Of([people[0]], 6);
        Assert.NotEqual(people[0].Box, turned[0].Box);
    }

    [Fact]
    public void TheMainFaceIsTheLargestOneAndNeedsSixPercentOfTheHeight()
    {
        var big = Photo("a", Face("Small", 0.1, 0.1, 0.1), Face("Big", 0.5, 0.2, 0.3));
        Assert.Equal("Big", SlideFaces.Main(big)!.Name);
        Assert.Null(SlideFaces.Main(Photo("b", Face("Tiny", size: 0.05))));
        Assert.Null(SlideFaces.Main(Photo("c")));
        Assert.Null(SlideFaces.Main(new Slide("d.jpg", false)));
    }

    [Fact]
    public void PlannerChoosesFaceToFaceWhenTheMainPersonChangesToALinkedOne()
    {
        var mia = Photo("a", Face("Mia"));
        var tom = Photo("b", Face("Tom"));
        var ann = Photo("c", Face("Ann"));
        var show = new[] { mia, tom, ann };
        var around = new AmbientPlanner.Neighbours([], [], show);
        var planner = new AmbientPlanner(links: Links(("Mia", "Tom"), ("Tom", "Ann")));
        // Mia -> Tom are linked; Mia -> Ann are not.
        Assert.Equal("light-table", planner.Choose(mia, ann, true, true, around).Key);
        var move = Assert.IsType<FaceToFaceTransition>(new AmbientPlanner(links: Links(("Mia", "Tom"), ("Tom", "Ann"))).Choose(mia, tom, true, true, around));
        Assert.Equal("Mia", move.FaceA.Name);
        Assert.Equal("Tom", move.FaceB.Name);
        Assert.Equal(["Ann"], move.Others.Select(o => o.Name));
        // Ann is tied to Tom (node 1), so she is linked to him and nobody else.
        Assert.Contains((1, 2), move.Links);
        // Two calm moves between stories, the same person twice or videos never.
        var again = new AmbientPlanner(links: Links(("Mia", "Tom")));
        Assert.Equal("face-to-face", again.Choose(mia, tom, true, true, around).Key);
        Assert.Equal("light-table", again.Choose(mia, tom, true, true, around).Key);
        Assert.Equal("light-table", new AmbientPlanner(links: Links(("Mia", "Tom"))).Choose(mia, Photo("e", Face("Mia")), true, true, around).Key);
        Assert.Equal("fade", new AmbientPlanner(links: Links(("Mia", "Tom"))).Choose(mia, tom, false, true, around).Key);
    }

    [Fact]
    public void WithoutThePeopleGraphThereIsNoFaceToFace()
    {
        var mia = Photo("a", Face("Mia"));
        var tom = Photo("b", Face("Tom"));
        Assert.Equal("light-table", new AmbientPlanner().Choose(mia, tom, true, true).Key);
        var planner = new AmbientPlanner { Links = Links(("Mia", "Tom")) };
        Assert.Equal("face-to-face", planner.Choose(mia, tom, true, true).Key);
    }

    [Fact]
    public void FaceToFaceGetsRestTime()
    {
        Assert.Equal(TimeSpan.FromMilliseconds(1700), AmbientPlanner.ExtraHold(Move(), TimeSpan.FromSeconds(5)));
        Assert.Equal(TimeSpan.Zero, AmbientPlanner.ExtraHold(Move(), TimeSpan.FromSeconds(7)));
    }
}
