using PhotoGallery.Core.Library;

namespace PhotoGallery.Core.Tests;

public sealed class FileHealthIndexTests : IDisposable
{
    private readonly TempFolder _data = new();
    private readonly PhotoIndex _index;

    public FileHealthIndexTests() => _index = new PhotoIndex(Path.Combine(_data.Path, "index.db"));

    public void Dispose()
    {
        _index.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        _data.Dispose();
    }

    private static IndexedPhoto Photo(string name, DateTime modified) =>
        new() { Path = $"/photos/{name}", Folder = "/photos", FileModifiedUtc = modified };

    [Fact]
    public void Damaged_photos_are_found_until_their_file_changes()
    {
        var then = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        _index.Upsert([Photo("a.jpg", then), Photo("b.jpg", then)]);
        Assert.Equal(2, _index.GetUnchecked(10).Count);

        _index.SaveCheck("/photos/a.jpg", FileHealth.CutOff, then);
        _index.SaveCheck("/photos/b.jpg", FileHealth.Whole, then);
        Assert.Empty(_index.GetUnchecked(10));
        Assert.Equal(1, _index.CountDamaged());
        Assert.Equal(["/photos/a.jpg"], _index.Search(new PhotoQuery { DamagedOnly = true }).Select(p => p.Path));

        // Repaired: the file changed, so it is checked again and no longer counts as damaged.
        _index.Upsert([Photo("a.jpg", then.AddHours(1))]);
        Assert.Equal(0, _index.CountDamaged());
        Assert.Equal(["/photos/a.jpg"], _index.GetUnchecked(10).Select(p => p.Path));
    }
    [Fact]
    public void Progress_of_the_file_checks_counts_photos_checked_for_the_file_as_it_is_now()
    {
        var then = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        _index.Upsert([Photo("a.jpg", then), Photo("b.jpg", then), Photo("c.jpg", then)]);
        Assert.Equal(new JobProgress(0, 3), _index.GetFileCheckProgress());

        _index.SaveCheck("/photos/a.jpg", FileHealth.Whole, then);
        _index.SaveCheck("/photos/b.jpg", FileHealth.CutOff, then);
        Assert.Equal(new JobProgress(2, 3), _index.GetFileCheckProgress());

        // Changed since: to be checked again, so no longer done.
        _index.Upsert([Photo("a.jpg", then.AddHours(1))]);
        Assert.Equal(new JobProgress(1, 3), _index.GetFileCheckProgress());
    }

    [Fact]
    public void Misnamed_photos_count_as_damaged_and_are_checked_again_once_renamed()
    {
        var then = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        _index.Upsert([Photo("a.jpg", then), Photo("b.png", then)]);
        _index.SaveCheck("/photos/a.jpg", FileHealth.CutOff, then);
        _index.SaveCheck("/photos/b.png", FileHealth.Misnamed, then);

        Assert.Equal(2, _index.CountDamaged());
        Assert.Equal(1, _index.CountMisnamed());
        Assert.Equal(["/photos/a.jpg", "/photos/b.png"], _index.Search(new PhotoQuery { DamagedOnly = true }).Select(p => p.Path).Order());
        Assert.Equal(["/photos/b.png"], _index.GetMisnamed().Select(p => p.Path));

        // Moved to another folder under the same name: what the check found still holds.
        var b = _index.GetMisnamed()[0];
        _index.Move(b, "/other/b.png");
        Assert.Equal(1, _index.CountMisnamed());

        // Given the right extension: checked again, and no longer misnamed.
        _index.Move(_index.GetMisnamed()[0], "/other/b.jpg");
        Assert.Equal(0, _index.CountMisnamed());
        Assert.Contains("/other/b.jpg", _index.GetUnchecked(10).Select(p => p.Path));
    }

    [Fact]
    public void A_damaged_photo_with_the_wrong_extension_counts_as_both()
    {
        var then = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        _index.Upsert([Photo("c.png", then)]);
        _index.SaveCheck("/photos/c.png", FileHealth.CutOff, then, misnamed: true);

        Assert.Equal(1, _index.CountDamaged());
        Assert.Equal(1, _index.CountMisnamed());
        Assert.Equal(["/photos/c.png"], _index.GetMisnamed().Select(p => p.Path));
    }


    [Fact]
    public void Broken_thumbnails_count_as_damaged_until_the_file_changes()
    {
        var then = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        _index.Upsert([Photo("a.jpg", then), Photo("b.jpg", then)]);
        _index.SaveCheck("/photos/a.jpg", FileHealth.Whole, then, preview: PreviewHealth.Turned);
        _index.SaveCheck("/photos/b.jpg", FileHealth.Whole, then);

        Assert.Equal(1, _index.CountDamaged());
        Assert.Equal(PreviewHealth.Turned, _index.GetPreviewHealth("/photos/a.jpg"));
        Assert.Equal(["/photos/a.jpg"], _index.Search(new PhotoQuery { DamagedOnly = true }).Select(p => p.Path));

        _index.Upsert([Photo("a.jpg", then.AddHours(1))]);
        Assert.Equal(0, _index.CountDamaged());
        Assert.Equal(PreviewHealth.Fine, _index.GetPreviewHealth("/photos/a.jpg"));
    }

    [Fact]
    public void Windows_lacking_a_thumbnail_is_kept_until_renewed_or_marked_fine()
    {
        var then = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        _index.Upsert([Photo("a.jpg", then), Photo("b.jpg", then)]);

        // Seen in the grid before the background check reached the photo: it is still checked.
        _index.NoteWindowsThumbnail("/photos/a.jpg", missing: true);
        Assert.Equal(PreviewHealth.NoWindowsThumbnail, _index.GetPreviewHealth("/photos/a.jpg"));
        Assert.Equal(2, _index.GetUnchecked(10).Count);
        Assert.Equal(1, _index.CountDamaged());

        // The check of the same file keeps the note; a broken preview in the file wins over it.
        _index.SaveCheck("/photos/a.jpg", FileHealth.Whole, then);
        Assert.Equal(PreviewHealth.NoWindowsThumbnail, _index.GetPreviewHealth("/photos/a.jpg"));
        _index.SaveCheck("/photos/a.jpg", FileHealth.Whole, then, preview: PreviewHealth.Broken);
        _index.NoteWindowsThumbnail("/photos/a.jpg", missing: true);
        Assert.Equal(PreviewHealth.Broken, _index.GetPreviewHealth("/photos/a.jpg"));

        _index.SaveCheck("/photos/a.jpg", FileHealth.Whole, then);
        _index.NoteWindowsThumbnail("/photos/a.jpg", missing: true);
        _index.NoteWindowsThumbnail("/photos/a.jpg", missing: false);
        Assert.Equal(PreviewHealth.Fine, _index.GetPreviewHealth("/photos/a.jpg"));

        // "The photo looks fine" takes the note off.
        _index.NoteWindowsThumbnail("/photos/a.jpg", missing: true);
        _index.SaveCheck("/photos/a.jpg", FileHealth.Whole, then, keepWindowsNote: false);
        Assert.Equal(0, _index.CountDamaged());
    }
}
