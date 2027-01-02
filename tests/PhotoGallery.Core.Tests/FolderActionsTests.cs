using PhotoGallery.Core.Albums;
using PhotoGallery.Core.Cloud;
using PhotoGallery.Core.Library;

namespace PhotoGallery.Core.Tests;

public sealed class FolderActionsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("folders").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Make(params string[] parts)
    {
        var path = Path.Combine([_root, .. parts]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "x");
        return path;
    }

    [Theory]
    [InlineData("Rome", FolderNameProblem.None)]
    [InlineData("  ", FolderNameProblem.Empty)]
    [InlineData("a/b", FolderNameProblem.NotAllowed)]
    [InlineData("what?", FolderNameProblem.NotAllowed)]
    [InlineData("CON", FolderNameProblem.NotAllowed)]
    [InlineData(".originals", FolderNameProblem.NotAllowed)]
    [InlineData("ends.", FolderNameProblem.NotAllowed)]
    [InlineData("Taken", FolderNameProblem.Taken)]
    public void Names_are_checked(string name, FolderNameProblem expected)
    {
        Directory.CreateDirectory(Path.Combine(_root, "Taken"));
        Assert.Equal(expected, FolderActions.CheckName(_root, name));
    }

    [Fact]
    public void Rename_moves_everything_and_allows_a_change_of_case()
    {
        Make("trip", "a.jpg");
        Make("trip", ".originals", "a.0.jpg");

        var renamed = FolderActions.Rename(Path.Combine(_root, "trip"), "Trip");

        Assert.Equal("Trip", Path.GetFileName(renamed));
        Assert.True(File.Exists(Path.Combine(renamed, ".originals", "a.0.jpg")));
        Assert.Equal(["Trip"], Directory.GetDirectories(_root).Select(Path.GetFileName));
    }

    [Fact]
    public void Count_leaves_out_what_the_app_keeps_for_itself()
    {
        Make("trip", "a.jpg");
        Make("trip", "a.jpg.xmp");
        Make("trip", "day", "b.mp4");
        Make("trip", "day", "notes.txt");
        Make("trip", AlbumFile.FileName);
        Make("trip", ".originals", "a.0.jpg");

        Assert.Equal(new FolderContent(1, 1, 1, 1), FolderActions.Count(Path.Combine(_root, "trip")));
    }

    [Fact]
    public void Paths_follow_a_renamed_folder_but_not_its_neighbour()
    {
        var from = Path.Combine(_root, "a");
        var to = Path.Combine(_root, "b");

        Assert.Equal(Path.Combine(to, "x.jpg"), FolderActions.Moved(Path.Combine(from, "x.jpg"), from, to));
        Assert.Equal(Path.Combine(_root, "ab", "x.jpg"), FolderActions.Moved(Path.Combine(_root, "ab", "x.jpg"), from, to));
    }

    [Fact]
    public void Albums_above_and_single_uploads_follow_a_renamed_folder()
    {
        var album = Path.Combine(_root, "album");
        var day = Path.Combine(album, "day");
        Directory.CreateDirectory(day);
        var link = new CloudAlbumLink { AlbumId = "1", Items = new() { ["day/a.jpg"] = "id", ["b.jpg"] = "id2" } };
        AlbumFile.Write(album, new AlbumInfo { Cover = "day/a.jpg", Google = link });
        var uploads = Path.Combine(_root, "uploads.json");
        CloudUpload.SaveLooseUploads(uploads, new Dictionary<string, string> { [Path.Combine(day, "c.jpg")] = "id3" });

        var renamed = FolderActions.Rename(day, "Monday");
        AlbumFile.FollowFolder(day, renamed);
        CloudUpload.FollowFolder(uploads, day, renamed);

        var info = AlbumFile.Read(album)!;
        Assert.Equal("Monday/a.jpg", info.Cover);
        Assert.Equal(["Monday/a.jpg", "b.jpg"], info.Google!.Items.Keys.Order(StringComparer.Ordinal).OrderBy(k => k == "b.jpg"));
        Assert.Equal([Path.Combine(renamed, "c.jpg")], CloudUpload.LoadLooseUploads(uploads).Keys);
    }
}
