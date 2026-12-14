using PhotoGallery.Core.Slideshow;

namespace PhotoGallery.Core.Tests;

public sealed class PhotoPileTransitionTests
{
    private sealed class Picks(params int[] values) : Random
    {
        private int _next;

        public override int Next(int maxValue) => Math.Min(values[_next++ % values.Length], maxValue - 1);
    }

    private static readonly Slide A = new("a.jpg", false, new DateTime(2024, 7, 1, 12, 0, 0));
    private static readonly Slide B = new("b.jpg", false, new DateTime(2024, 7, 2, 12, 0, 0));

    private static PhotoPileTransition Pile(double aspectA = 1.5, double aspectB = 1.5, double screen = 16.0 / 9, int depth = PhotoPileTransition.Depth, int fillers = 4, int seed = 7)
    {
        var others = Enumerable.Range(0, fillers).Select(i => new Slide($"f{i}.jpg", false)).ToList();
        var pile = new PhotoPileTransition(A, B, others, depth, seed);
        var aspects = Enumerable.Repeat(1.5, pile.Count).ToArray();
        aspects[0] = aspectA;
        aspects[pile.Picked] = aspectB;
        pile.Fit(aspects, screen);
        return pile;
    }

    // Where the photo's corners are when it rests full screen: fitted and centred, in screen heights.
    private static void AssertRests(PhotoPileTransition pile, int m, double t, double aspect, double screen)
    {
        var height = Math.Min(1, screen / aspect);
        var matrix = pile.PrintToScreen(m, t);
        foreach (var (x, y) in new[] { (-aspect / 2, -0.5), (aspect / 2, -0.5), (aspect / 2, 0.5), (-aspect / 2, 0.5), (0.0, 0.0) })
        {
            var (sx, sy) = PhotoPileTransition.Apply(matrix, x, y);
            Assert.Equal(screen / 2 + x * height, sx, 4);
            Assert.Equal(0.5 + y * height, sy, 4);
        }
    }

    [Theory]
    [InlineData(1.5, 1.5, 16.0 / 9)]
    [InlineData(0.75, 1.5, 16.0 / 9)]
    [InlineData(1.5, 0.66, 16.0 / 9)]
    [InlineData(3.2, 1.0, 16.0 / 10)]
    [InlineData(1.33, 1.78, 4.0 / 3)]
    public void StartsOnTheOutgoingPhotoAndEndsExactlyOnTheNextOneFullScreen(double aspectA, double aspectB, double screen)
    {
        var pile = Pile(aspectA, aspectB, screen);
        AssertRests(pile, 0, 0, aspectA, screen);
        AssertRests(pile, pile.Picked, 1, aspectB, screen);
        Assert.Equal(new TransitionFrame(LayerFrame.Shown, LayerFrame.Hidden), pile.At(0));
        Assert.Equal(new TransitionFrame(LayerFrame.Hidden, LayerFrame.Shown), pile.At(1));
        // Nothing else shows at either end: the pile, the borders and the table are faded out.
        Assert.Equal(0, PhotoPileTransition.Props(0));
        Assert.Equal(0, PhotoPileTransition.Props(1));
        Assert.Equal(1, pile.PhotoOpacity(0, 0));
        Assert.Equal(0, pile.PhotoOpacity(0, 1));
        for (var m = 1; m < pile.Count; m++)
        {
            Assert.Equal(0, pile.PhotoOpacity(m, 0));
            Assert.Equal(0, pile.PhotoOpacity(m, 1));
        }
    }

    [Fact]
    public void LastsThreePointSixSecondsAndGetsExtraRest()
    {
        var pile = Pile();
        Assert.Equal("photo-pile", pile.Key);
        Assert.Equal(TimeSpan.FromSeconds(3.6), pile.Duration);
        Assert.Equal(TimeSpan.FromMilliseconds(1100), AmbientPlanner.ExtraHold(pile, TimeSpan.FromSeconds(5)));
        Assert.Equal(TimeSpan.Zero, AmbientPlanner.ExtraHold(pile, TimeSpan.FromSeconds(7)));
    }

    [Theory]
    [InlineData(1.5, 1.5, PhotoPileTransition.Depth)]
    [InlineData(0.66, 3.0, PhotoPileTransition.Depth)]
    [InlineData(3.0, 0.66, PhotoPileTransition.DeepDepth)]
    public void NeverOvershootsTheScreenJumpsOrGoesBehindTheCamera(double aspectA, double aspectB, int depth)
    {
        var pile = Pile(aspectA, aspectB, depth: depth);
        var previous = new Dictionary<int, (double, double)>();
        for (var i = 0; i <= 1000; i++)
        {
            var t = i / 1000.0;
            var frame = pile.At(t);
            // No overshoot past the full-screen size (a thousandth is a tenth of a pixel).
            Assert.True(frame.Outgoing.Scale <= 1 + 1e-3, $"out {frame.Outgoing.Scale} at {t}");
            Assert.True(frame.Incoming.Scale <= 1 + 1e-3, $"in {frame.Incoming.Scale} at {t}");
            for (var m = 0; m < pile.Count; m++)
            {
                var matrix = pile.PrintToScreen(m, t);
                var half = pile.Aspect(m) / 2 + pile.Border(m);
                var halfHeight = 0.5 + pile.Border(m);
                foreach (var (x, y) in new[] { (-half, -halfHeight), (half, -halfHeight), (half, halfHeight), (-half, halfHeight) })
                {
                    var w = System.Numerics.Vector4.Transform(new System.Numerics.Vector4((float)x, (float)y, 0, 1), matrix).W;
                    Assert.True(w > 0.05, $"print {m} goes behind the camera at t = {t}");
                }
                // The centre moves without jumps: never more than 4% of the screen's height in a thousandth of the move (3.6 ms).
                var centre = PhotoPileTransition.Apply(matrix, 0, 0);
                if (previous.TryGetValue(m, out var before))
                    Assert.True(Math.Abs(centre.X - before.Item1) + Math.Abs(centre.Y - before.Item2) < 0.04, $"print {m} jumps at t = {t}");
                previous[m] = centre;
            }
        }
    }

    [Fact]
    public void ThePhotoIsLaidOnTopOfThePileAndStaysThereWhileThePickedPrintComesFromDeeperDown()
    {
        var pile = Pile(depth: PhotoPileTransition.Depth);
        Assert.Equal(PhotoPileTransition.Depth + PhotoPileTransition.Below + 1, pile.Count);
        Assert.Equal(PhotoPileTransition.Depth, pile.Picked);
        Assert.Same(A, pile.Prints[0]);
        Assert.Same(B, pile.Prints[pile.Picked]);
        // The top print ends lying on top of every other print.
        var top = pile.Pose(0, 1).Centre;
        for (var m = 1; m < pile.Count; m++)
            Assert.True(pile.Rest(m).Centre.Z < top.Z);
        Assert.Equal(top, pile.Pose(0, 0.5).Centre);
        Assert.Equal(top.Z, pile.Rest(0).Centre.Z, 9);
        // The picked print lies deep in the pile until it slides out.
        Assert.Equal(pile.Rest(pile.Picked).Centre, pile.Pose(pile.Picked, 0.4).Centre);
        Assert.True(pile.Rest(pile.Picked).Centre.Z < pile.Rest(1).Centre.Z);
        // Lower prints are darker, the picked one is as bright as the photo once its layer takes over.
        for (var m = 2; m < pile.Count; m++)
        {
            if (m != pile.Picked)
                Assert.True(pile.Shade(m, 0.5) < pile.Shade(m - 1, 0.5));
        }
        Assert.True(pile.Shade(pile.Picked, 0.4) < 1);
        Assert.Equal(1, pile.Shade(pile.Picked, PhotoPileTransition.SwapTime), 9);
        // The copy in the pile shows until the swap, the photo layer from then on.
        Assert.Equal(1, pile.PhotoOpacity(pile.Picked, PhotoPileTransition.SwapTime - 0.01), 9);
        Assert.Equal(0, pile.PhotoOpacity(pile.Picked, PhotoPileTransition.SwapTime));
        Assert.Equal(0, pile.At(PhotoPileTransition.SwapTime - 0.01).Incoming.Opacity);
        Assert.Equal(1, pile.At(PhotoPileTransition.SwapTime).Incoming.Opacity);
    }

    [Fact]
    public void ThePickedPrintHasSlidOutFromUnderThePrintsAboveBeforeItsLayerTakesOver()
    {
        foreach (var aspect in new[] { 0.66, 1.0, 1.5, 3.0 })
        {
            var pile = Pile(aspectB: aspect);
            var rest = pile.Rest(pile.Picked).Centre;
            var slid = pile.Pose(pile.Picked, PhotoPileTransition.SwapTime).Centre;
            var moved = Math.Sqrt(Math.Pow(slid.X - rest.X, 2) + Math.Pow(slid.Y - rest.Y, 2));
            Assert.True(moved >= aspect / 2 + 0.75 + 0.25, $"aspect {aspect}: moved {moved}");
        }
    }

    [Fact]
    public void FillersAreUsedInTurnAndAnEmptyListGivesPlainPrints()
    {
        var pile = Pile(fillers: 3);
        var others = Enumerable.Range(1, pile.Count - 1).Where(m => m != pile.Picked).Select(m => pile.Prints[m]!.Path).ToList();
        Assert.Equal(["f0.jpg", "f1.jpg", "f2.jpg", "f0.jpg", "f1.jpg"], others.Take(5));
        var plain = new PhotoPileTransition(A, B, []);
        Assert.All(Enumerable.Range(1, plain.Count - 1).Where(m => m != plain.Picked), m => Assert.Null(plain.Prints[m]));
        Assert.Equal(new PhotoPileTransition(A, B, [], seed: 3).Rest(4), new PhotoPileTransition(A, B, [], seed: 3).Rest(4));
    }

    [Fact]
    public void PlannerPutsThePhotoPileInTheTimeChangePool()
    {
        Assert.Contains("photo-pile", AmbientPlanner.TimeChangePool);
        // Pick the third option (the photo pile) for the first time change.
        var planner = new AmbientPlanner(random: new Picks(2));
        var skipped = new[] { new Slide("s1.jpg", false), new Slide("v.mp4", true) };
        var to = B with { Skipped = skipped };
        var around = new AmbientPlanner.Neighbours(
            [new Slide("before0.jpg", false), new Slide("before1.jpg", false)],
            [new Slide("after0.jpg", false), new Slide("after1.jpg", false), new Slide("after2.jpg", false)]);
        var move = Assert.IsType<PhotoPileTransition>(planner.Choose(A, to, true, true, around));
        Assert.Equal(PhotoPileTransition.Depth, move.Picked);
        var fillers = Enumerable.Range(1, 6).Where(m => m != move.Picked).Select(m => move.Prints[m]!.Path).ToList();
        // Skipped photos first (no videos), then the neighbours, nearest first.
        Assert.Equal(["s1.jpg", "before1.jpg", "after0.jpg", "before0.jpg", "after1.jpg", "after2.jpg"], fillers);
    }

    [Fact]
    public void PlannerDigsDeeperForAYearOrMoreAndNeverPicksThePileTwiceInARow()
    {
        var planner = new AmbientPlanner(random: new Picks(2, 1));
        var later = new Slide("c.jpg", false, new DateTime(2025, 8, 1));
        var move = Assert.IsType<PhotoPileTransition>(planner.Choose(A, later, true, true));
        Assert.Equal(PhotoPileTransition.DeepDepth, move.Picked);
        var keys = new List<string>();
        for (var day = 3; day < 20; day++)
        {
            var key = planner.Choose(new Slide($"{day}.jpg", false, new DateTime(2024, 7, day)), new Slide($"{day + 1}.jpg", false, new DateTime(2024, 7, day + 1)), true, true).Key;
            if (key != "light-table")
                keys.Add(key);
        }
        Assert.NotEqual("photo-pile", keys[0]);
        for (var i = 1; i < keys.Count; i++)
            Assert.NotEqual(keys[i - 1], keys[i]);
        Assert.Contains("photo-pile", keys);
        Assert.Equal(AmbientPlanner.PlainFade, Assert.IsType<FadeTransition>(new AmbientPlanner().Choose(A, B, true, false)).Duration);
    }
}
