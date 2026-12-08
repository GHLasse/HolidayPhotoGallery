using PhotoGallery.Core.Albums;
using PhotoGallery.Core.Editing;
using PhotoGallery.Core.Library;

namespace PhotoGallery.Core.Tests;

public class NewAlbumTests
{
    [Theory]
    [InlineData("Paris 2026", "Paris 2026")]
    [InlineData("  Paris: day 1?  ", "Paris day 1")]
    [InlineData("Trip <best> \"of\" | all*", "Trip best of  all")]
    [InlineData("Summer...", "Summer")]
    [InlineData("...hidden", "hidden")]
    [InlineData("a/b\\c", "abc")]
    [InlineData("CON", "CON album")]
    [InlineData("lpt1.txt", "lpt1.txt album")]
    [InlineData("Console", "Console")]
    [InlineData("???", "")]
    [InlineData("   ", "")]
    [InlineData(null, "")]
    public void Folder_names_are_ones_Windows_accepts(string? typed, string expected) =>
        Assert.Equal(expected, NewAlbum.FolderName(typed));

    [Fact]
    public void Long_names_are_cut_without_ending_in_a_space_or_dot()
    {
        var name = NewAlbum.FolderName(new string('x', NewAlbum.MaxFolderName - 1) + " yyyy");
        Assert.True(name.Length <= NewAlbum.MaxFolderName);
        Assert.False(name.EndsWith(' '));
    }

    [Fact]
    public void A_taken_name_gets_a_number()
    {
        using var temp = new TempFolder();
        Directory.CreateDirectory(Path.Combine(temp.Path, "Paris"));
        File.WriteAllBytes(Path.Combine(temp.Path, "Paris (2)"), [1]); // a file of that name counts too

        Assert.Equal(Path.Combine(temp.Path, "Paris (3)"), NewAlbum.FreeFolder(temp.Path, "Paris"));
        Assert.Equal(Path.Combine(temp.Path, "Rome"), NewAlbum.FreeFolder(temp.Path, "Rome"));
        Assert.Null(NewAlbum.FreeFolder(temp.Path, ":?"));
    }

    [Fact]
    public void Create_makes_an_album_and_keeps_the_typed_name_when_the_folder_differs()
    {
        using var temp = new TempFolder();

        var plain = NewAlbum.Create(temp.Path, "Rome");
        var odd = NewAlbum.Create(temp.Path, "Paris: day 1");
        var again = NewAlbum.Create(temp.Path, "Rome");

        Assert.Equal(Path.Combine(temp.Path, "Rome"), plain);
        Assert.True(AlbumFile.IsAlbum(plain));
        Assert.Null(AlbumFile.Read(plain)!.Name);
        Assert.Equal(Path.Combine(temp.Path, "Paris day 1"), odd);
        Assert.Equal("Paris: day 1", AlbumFile.Read(odd)!.Name);
        Assert.Equal(Path.Combine(temp.Path, "Rome (2)"), again);
        Assert.Equal("Rome", AlbumFile.Read(again)!.Name);
        Assert.Throws<ArgumentException>(() => NewAlbum.Create(temp.Path, "***"));
    }

    [Fact]
    public void Photos_moved_into_a_new_album_take_everything_along_and_undo_removes_it()
    {
        using var temp = new TempFolder();
        var trip = Directory.CreateDirectory(Path.Combine(temp.Path, "Trip")).FullName;
        var photo = Path.Combine(trip, "a.jpg");
        File.WriteAllBytes(photo, [1]);
        EditHistory.BackUp(photo);
        File.WriteAllBytes(photo, [2]);
        File.WriteAllBytes(Path.Combine(trip, "a.jpg.xmp"), [3]);
        File.WriteAllBytes(Path.Combine(trip, "a.aae"), [4]);

        var album = NewAlbum.Create(trip, "Best");
        var moved = PhotoMover.Transfer(photo, album, copy: false);

        Assert.Equal(Path.Combine(album, "a.jpg"), moved);
        Assert.True(File.Exists(Path.Combine(album, "a.jpg.xmp")));
        Assert.True(File.Exists(Path.Combine(album, "a.aae")));
        Assert.False(File.Exists(Path.Combine(trip, "a.jpg.xmp")));
        Assert.Equal(1, EditHistory.EditCount(moved));
        Assert.Equal(album, AlbumFile.AlbumOf(moved));
        Assert.False(NewAlbum.RemoveIfEmpty(album)); // the photo is still in it

        var back = PhotoMover.Transfer(moved, trip, copy: false);

        Assert.Equal(photo, back);
        Assert.True(File.Exists(Path.Combine(trip, "a.aae")));
        Assert.Equal(1, EditHistory.EditCount(back));
        Assert.True(NewAlbum.RemoveIfEmpty(album));
        Assert.False(Directory.Exists(album));
    }

    [Fact]
    public void Undo_keeps_the_folder_when_something_else_was_put_into_it()
    {
        using var temp = new TempFolder();
        var album = NewAlbum.Create(temp.Path, "Best");
        File.WriteAllBytes(Path.Combine(album, "other.jpg"), [1]);

        Assert.False(NewAlbum.RemoveIfEmpty(album));
        Assert.True(AlbumFile.IsAlbum(album));
    }
}
