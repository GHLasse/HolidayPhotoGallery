using PhotoGallery.Core.Discover;
using PhotoGallery.Core.Faces;
using PhotoGallery.Core.Slideshow;

namespace PhotoGallery.Core.Tests;

/// <summary>Random picks for a long Discover play and the face-following banner (DS-1).</summary>
public sealed class DiscoverPlayTests
{
    private static IReadOnlyList<Slide> Slides(int n) => Enumerable.Range(0, n).Select(i => new Slide($"{i:D5}.jpg", false)).ToList();

    [Fact]
    public void Short_lists_play_whole()
    {
        var slides = Slides(30);
        var (picked, start) = SlideSampler.Sample(slides, 40, 7);
        Assert.Equal(slides, picked);
        Assert.Equal(7, start);
    }

    [Fact]
    public void Long_lists_play_the_wanted_count_in_order_spread_over_the_whole_list()
    {
        var slides = Slides(3000);
        var (picked, _) = SlideSampler.Sample(slides, 40, 0, new Random(1));
        Assert.Equal(40, picked.Count);
        var indices = picked.Select(s => int.Parse(s.Path[..5])).ToList();
        Assert.Equal(indices.Order().ToList(), indices);
        Assert.Equal(40, indices.Distinct().Count());
        for (var i = 0; i < 40; i++)
            Assert.InRange(indices[i], i * 75, i * 75 + 74); // one from each stretch
    }

    [Fact]
    public void Another_run_picks_other_photos()
    {
        var slides = Slides(3000);
        var a = SlideSampler.Sample(slides, 40, 0, new Random(1)).Slides.Select(s => s.Path);
        var b = SlideSampler.Sample(slides, 40, 0, new Random(2)).Slides.Select(s => s.Path);
        Assert.NotEqual(a, b);
    }

    [Fact]
    public void The_clicked_photo_is_always_in()
    {
        var slides = Slides(500);
        var (picked, start) = SlideSampler.Sample(slides, 20, 333, new Random(5));
        Assert.Equal(slides[333].Path, picked[start].Path);
    }

    [Fact]
    public void Count_stays_within_limits()
    {
        Assert.Equal(SlideSampler.MinCount, SlideSampler.ClampCount(0));
        Assert.Equal(SlideSampler.MaxCount, SlideSampler.ClampCount(100000));
    }

    [Fact]
    public void Banner_shows_the_band_with_the_faces()
    {
        // A portrait photo (2:3) in a 4:1 banner: only 1/6 of its height shows.
        var low = new[] { new FaceBox(0.4, 0.8, 0.1, 0.1) };
        var high = new[] { new FaceBox(0.4, 0.05, 0.1, 0.1) };
        Assert.True(FaceFocus.Alignment(low, 2.0 / 3, 4) > 0.9);
        Assert.True(FaceFocus.Alignment(high, 2.0 / 3, 4) < 0.1);
    }

    [Fact]
    public void Banner_takes_the_band_with_most_faces()
    {
        var faces = new[]
        {
            new FaceBox(0.1, 0.1, 0.05, 0.05),
            new FaceBox(0.4, 0.7, 0.05, 0.05), new FaceBox(0.5, 0.72, 0.05, 0.05), new FaceBox(0.6, 0.71, 0.05, 0.05),
        };
        Assert.True(FaceFocus.Alignment(faces, 2.0 / 3, 4) > 0.7);
    }

    [Fact]
    public void Banner_stays_centred_without_faces_or_without_cut()
    {
        Assert.Equal(FaceFocus.Centred, FaceFocus.Alignment([], 2.0 / 3, 4));
        Assert.Equal(FaceFocus.Centred, FaceFocus.Alignment([new FaceBox(0.4, 0.8, 0.1, 0.1)], 5, 4));
    }
}
