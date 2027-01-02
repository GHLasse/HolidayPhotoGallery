using PhotoGallery.Core.Library;

namespace PhotoGallery.Core.Tests;

public sealed class BusyFileTests
{
    private static IOException InUse() => new("in use", unchecked((int)0x80070020));

    [Fact]
    public async Task Tries_again_while_the_file_is_in_use()
    {
        var tries = 0;
        await BusyFile.RetryAsync(() =>
        {
            if (++tries < 3)
                throw InUse();
        });
        Assert.Equal(3, tries);
    }

    [Fact]
    public async Task Other_failures_are_not_tried_again()
    {
        var tries = 0;
        await Assert.ThrowsAsync<IOException>(() => BusyFile.RetryAsync(() =>
        {
            tries++;
            throw new IOException("disk full");
        }));
        Assert.Equal(1, tries);
    }

    [Fact]
    public async Task Clearing_up_never_throws()
    {
        await BusyFile.DeleteTemporaryAsync(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "gone.jpg"));
    }
}
