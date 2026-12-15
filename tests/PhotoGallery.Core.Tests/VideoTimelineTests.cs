using PhotoGallery.Core.Video;
using Xunit;

namespace PhotoGallery.Core.Tests;

public class VideoTimelineTests
{
    [Fact]
    public void Formats_have_even_sizes_and_the_agreed_frame_rates()
    {
        foreach (var f in VideoFormat.All)
        {
            Assert.Equal(0, f.Width % 2);
            Assert.Equal(0, f.Height % 2);
        }
        Assert.Equal(60, VideoFormat.Hd.Fps);
        Assert.Equal(60, VideoFormat.FourK.Fps);
        Assert.Equal(30, VideoFormat.Mobile.Fps);
        Assert.True(VideoFormat.Mobile.IsPortrait);
        Assert.False(VideoFormat.Hd.IsPortrait);
    }

    [Fact]
    public void Frame_count_and_time_match_the_frame_rate()
    {
        Assert.Equal(1200, VideoFormat.Hd.FrameCount(TimeSpan.FromSeconds(20)));
        Assert.Equal(600, VideoFormat.Mobile.FrameCount(TimeSpan.FromSeconds(20)));
        Assert.Equal(TimeSpan.FromSeconds(1), VideoFormat.Hd.FrameTime(60));
        Assert.Equal(TimeSpan.Zero, VideoFormat.Hd.FrameTime(0));
    }

    [Fact]
    public void Bit_rate_grows_with_the_size_and_stays_in_range()
    {
        Assert.True(VideoFormat.FourK.BitRate > VideoFormat.Hd.BitRate);
        Assert.All(VideoFormat.All, f => Assert.InRange(f.BitRate, 4_000_000u, 80_000_000u));
    }

    [Theory]
    [InlineData(0, TestVideoPart.Fade, 0)]
    [InlineData(2.5, TestVideoPart.Fade, 0.5)]
    [InlineData(5, TestVideoPart.LightTable, 0)]
    [InlineData(11, TestVideoPart.Globe, 0)]
    [InlineData(15.5, TestVideoPart.Globe, 0.5)]
    [InlineData(20, TestVideoPart.Globe, 1)]
    [InlineData(99, TestVideoPart.Globe, 1)]
    public void Timeline_maps_time_to_part_and_progress(double seconds, TestVideoPart part, double progress)
    {
        var (p, t) = TestVideoTimeline.At(TimeSpan.FromSeconds(seconds));
        Assert.Equal(part, p);
        Assert.Equal(progress, t, 6);
    }

    [Fact]
    public void Part_lengths_add_up_to_the_video()
    {
        var sum = Enum.GetValues<TestVideoPart>().Sum(TestVideoTimeline.Seconds);
        Assert.Equal(TestVideoTimeline.Length.TotalSeconds, sum, 6);
    }
}
