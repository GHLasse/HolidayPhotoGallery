using PhotoGallery.Core.Viewing;

namespace PhotoGallery.Core.Tests;

public sealed class PhotoOnShowTests
{
    private static readonly string[] Before = [@"E:\a.jpg", @"E:\b.png", @"E:\c.jpg", @"E:\d.jpg"];

    [Fact]
    public void APhotoStillListedNeedsNoPlace() =>
        Assert.Equal(-1, PhotoOnShow.InsertAt(Before, Before, @"E:\B.PNG"));

    [Fact]
    public void APhotoThatLeftTheFilterGoesBackWhereItWas()
    {
        // b was repaired and left "Damaged files": it stays between a and c while the viewer shows it.
        Assert.Equal(1, PhotoOnShow.InsertAt(Before, [@"E:\a.jpg", @"E:\c.jpg", @"E:\d.jpg"], @"E:\b.png"));
    }

    [Fact]
    public void ItGoesInFrontOfTheNextPhotoStillListed()
    {
        // c left the filter too: b goes in front of d.
        Assert.Equal(1, PhotoOnShow.InsertAt(Before, [@"E:\a.jpg", @"E:\d.jpg"], @"E:\b.png"));
    }

    [Fact]
    public void TheLastPhotoGoesAfterTheOneBeforeIt() =>
        Assert.Equal(2, PhotoOnShow.InsertAt(Before, [@"E:\a.jpg", @"E:\b.png", @"E:\x.jpg"], @"E:\d.jpg"));

    [Fact]
    public void WithNothingAroundItItGoesAtTheEnd()
    {
        Assert.Equal(0, PhotoOnShow.InsertAt(Before, [], @"E:\b.png"));
        Assert.Equal(1, PhotoOnShow.InsertAt([], [@"E:\a.jpg"], @"E:\new.jpg"));
    }

    [Fact]
    public void ARenamedPhotoKeepsItsPlaceUnderItsNewName()
    {
        // b.png was given its right extension (Repair) and left the filter: the old list knows it by its new name
        // once the rename is followed.
        var renamed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [@"E:\b.png"] = @"E:\b.jpg" };
        var before = Before.Select(p => PhotoOnShow.Now(p, renamed)).ToList();
        Assert.Equal(@"E:\b.jpg", before[1]);
        Assert.Equal(1, PhotoOnShow.InsertAt(before, [@"E:\a.jpg", @"E:\c.jpg", @"E:\d.jpg"], PhotoOnShow.Now(@"E:\B.png", renamed)));
    }

    [Fact]
    public void APathNotRenamedStaysAsItWas()
    {
        Assert.Equal(@"E:\a.jpg", PhotoOnShow.Now(@"E:\a.jpg", null));
        Assert.Equal(@"E:\a.jpg", PhotoOnShow.Now(@"E:\a.jpg", new Dictionary<string, string>()));
    }
}
