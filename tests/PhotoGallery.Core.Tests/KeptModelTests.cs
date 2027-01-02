using PhotoGallery.Core.Housekeeping;

namespace PhotoGallery.Core.Tests;

public sealed class KeptModelTests
{
    private sealed class FakeModel : IDisposable
    {
        public bool Disposed { get; private set; }
        public void Dispose() => Disposed = true;
    }

    private long _now;
    private int _loads;

    private KeptModel<FakeModel> NewKept() => new("test", () => _now);

    private FakeModel Load()
    {
        _loads++;
        return new FakeModel();
    }

    [Fact]
    public void LoadsOnceAndReusesTheModel()
    {
        using var kept = NewKept();
        Assert.False(kept.IsLoaded);
        using (var a = kept.Use(Load))
        using (var b = kept.Use(Load))
            Assert.Same(a.Model, b.Model);
        Assert.True(kept.IsLoaded);
        Assert.Equal(1, _loads);
    }

    [Fact]
    public void LetsGoOnlyAfterBeingUnusedLongEnough()
    {
        using var kept = NewKept();
        FakeModel model;
        using (var lease = kept.Use(Load))
            model = lease.Model;
        _now += 60_000;
        Assert.False(kept.ReleaseIfUnused(TimeSpan.FromMinutes(5)));
        Assert.True(kept.IsLoaded);
        _now += 4 * 60_000;
        Assert.True(kept.ReleaseIfUnused(TimeSpan.FromMinutes(5)));
        Assert.True(model.Disposed);
        Assert.False(kept.IsLoaded);
    }

    [Fact]
    public void NeverLetsGoWhileInUse()
    {
        using var kept = NewKept();
        var lease = kept.Use(Load);
        _now += 60 * 60_000; // a run of an hour
        Assert.False(kept.ReleaseIfUnused(TimeSpan.FromMinutes(5)));
        Assert.False(lease.Model.Disposed);
        lease.Dispose();
        // The time counts from the end of the run, not its start.
        Assert.False(kept.ReleaseIfUnused(TimeSpan.FromMinutes(5)));
        _now += 5 * 60_000;
        Assert.True(kept.ReleaseIfUnused(TimeSpan.FromMinutes(5)));
    }

    [Fact]
    public void LoadsAgainAfterBeingLetGo()
    {
        using var kept = NewKept();
        kept.Use(Load).Dispose();
        _now += 5 * 60_000;
        kept.ReleaseIfUnused(TimeSpan.FromMinutes(5));
        using (var lease = kept.Use(Load))
            Assert.False(lease.Model.Disposed);
        Assert.Equal(2, _loads);
    }

    [Fact]
    public void DropWaitsForTheLastUser()
    {
        using var kept = NewKept();
        var lease = kept.Use(Load);
        kept.Drop();
        Assert.False(lease.Model.Disposed);
        lease.Dispose();
        Assert.True(lease.Model.Disposed);
        Assert.False(kept.IsLoaded);
    }

    [Fact]
    public void DisposingALeaseTwiceCountsOnce()
    {
        using var kept = NewKept();
        var first = kept.Use(Load);
        var second = kept.Use(Load);
        first.Dispose();
        first.Dispose();
        _now += 10 * 60_000;
        Assert.False(kept.ReleaseIfUnused(TimeSpan.FromMinutes(5))); // second still holds it
        second.Dispose();
        _now += 10 * 60_000;
        Assert.True(kept.ReleaseIfUnused(TimeSpan.FromMinutes(5)));
    }

    [Fact]
    public void AFailedLoadLeavesNothingBehind()
    {
        using var kept = NewKept();
        Assert.Throws<IOException>(() => kept.Use(() => throw new IOException("missing")));
        Assert.False(kept.IsLoaded);
        using (kept.Use(Load))
            Assert.True(kept.IsLoaded);
    }

    [Theory]
    [InlineData(6, false, false, true)]
    [InlineData(4, false, false, false)]  // the user was here a moment ago
    [InlineData(6, true, false, false)]   // a background job or the user's own job is running
    [InlineData(6, false, true, false)]   // done already since the user was last active
    public void TidiesOnlyWhenQuiet(int minutesAway, bool working, bool tidied, bool expected) =>
        Assert.Equal(expected, MemoryPolicy.TimeToTidy(TimeSpan.FromMinutes(minutesAway), working, tidied));

    [Theory]
    [InlineData(2_000, 6, true)]
    [InlineData(2_000, 2, false)]  // a moment ago
    [InlineData(800, 60, false)]   // not much in use
    public void CollectsWhileInUseOnlyWithALotOfMemory(long megabytes, int minutesSince, bool expected) =>
        Assert.Equal(expected, MemoryPolicy.TimeToCollect(megabytes * 1024 * 1024, TimeSpan.FromMinutes(minutesSince)));

    [Theory]
    [InlineData(1_000, 1_100, false)]
    [InlineData(1_400, 1_100, true)]
    [InlineData(800, 1_100, true)]
    public void LogsMemoryOnlyAfterABigChange(long now, long logged, bool expected) =>
        Assert.Equal(expected, MemoryPolicy.ShouldLog(now * 1024 * 1024, logged * 1024 * 1024));

    [Fact]
    public void MemoryLineReadsInMegabytes()
    {
        var line = new MemoryUse(1_500L * 1024 * 1024, 900L * 1024 * 1024, 200L * 1024 * 1024).ToString();
        Assert.Equal("1,500 MB private, 900 MB in RAM, 200 MB .NET", line);
        Assert.True(MemoryUse.Now().PrivateBytes > 0);
    }
}
