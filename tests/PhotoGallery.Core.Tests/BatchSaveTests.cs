using PhotoGallery.Core.ExifTool;
using PhotoGallery.Core.Library;
using PhotoGallery.Core.Metadata;

namespace PhotoGallery.Core.Tests;

/// <summary>
/// Saving many photos at once (Lasse 2026-12-07): ratings, flags, dates, places and people on 1,000+ photos are
/// written side by side in several ExifTool processes and read back a group at a time.
/// </summary>
public sealed class BatchSaveTests : IAsyncLifetime
{
    private ExifToolProcess? _exifTool;
    private readonly TempFolder _photos = new();
    private readonly TempFolder _data = new();
    private PhotoIndex? _index;

    public Task InitializeAsync()
    {
        _exifTool = ExifToolProcess.TryStart(3);
        _index = new PhotoIndex(Path.Combine(_data.Path, "index.db"));
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        _index?.Dispose();
        if (_exifTool is not null)
            await _exifTool.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        _photos.Dispose();
        _data.Dispose();
    }

    [ExifToolFact]
    public async Task Commands_run_side_by_side_and_a_second_process_starts_only_when_needed()
    {
        Assert.Equal(3, _exifTool!.Lanes);
        // One command after another needs one process.
        for (var i = 0; i < 3; i++)
            await _exifTool.RunAsync(["-ver"]);
        Assert.Equal(1, _exifTool.StartedForTest);

        var answers = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => _exifTool.RunAsync(["-ver"])));
        Assert.All(answers, a => Assert.Equal(answers[0].Output.Trim(), a.Output.Trim()));
        Assert.InRange(_exifTool.StartedForTest, 2, 3);
    }

    [ExifToolFact]
    public async Task Every_process_comes_back_after_dying()
    {
        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => _exifTool!.RunAsync(["-ver"])));
        var started = _exifTool!.StartedForTest;
        _exifTool.KillForTest();

        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => _exifTool.RunAsync(["-ver"])));
        Assert.InRange(_exifTool.Restarts, 1, started);
    }

    [ExifToolFact]
    public async Task Many_photos_are_written_side_by_side_and_read_back_in_groups()
    {
        var metadata = new PhotoMetadataService(_exifTool!);
        var indexer = new LibraryIndexer(_index!, metadata);
        var paths = Enumerable.Range(0, 20).Select(i => _photos.CopySample(".jpg", $"photo{i}")).ToList();
        await indexer.SyncFolderAsync(_photos.Path);
        metadata.BasisFor = _index!.GetPhoto;
        var readOnly = paths[7];
        File.SetAttributes(readOnly, File.GetAttributes(readOnly) | FileAttributes.ReadOnly);

        var results = new List<WriteResult>();
        await foreach (var group in BatchWriter.WriteAsync(metadata, indexer,
                           [.. paths.Select((p, i) => (p, new MetadataChanges { Rating = 1 + i % 5, Flagged = i % 2 == 0 }))], 2))
            results.AddRange(group);

        Assert.Equal(paths, results.Select(r => r.Path));
        var failed = Assert.Single(results, r => r.Error is not null);
        Assert.Equal(readOnly, failed.Path);
        Assert.Equal(0, failed.Photo!.Rating); // read back as it is: unchanged
        foreach (var (result, i) in results.Select((r, i) => (r, i)).Where(x => x.r.Error is null))
        {
            Assert.Equal((1 + i % 5, i % 2 == 0), (result.Photo!.Rating, result.Photo.Flagged));
            Assert.Equal(result.Photo.Rating, _index.GetPhoto(result.Path)!.Rating); // the index has it too
        }
        File.SetAttributes(readOnly, FileAttributes.Normal);
    }

    [ExifToolFact]
    public async Task Two_saves_of_the_same_file_at_once_both_land()
    {
        var metadata = new PhotoMetadataService(_exifTool!);
        var path = _photos.CopySample(".jpg", "both");

        await Task.WhenAll(
            metadata.WriteAsync(path, new MetadataChanges { Rating = 4 }),
            metadata.WriteAsync(path, new MetadataChanges { Caption = "Beach" }),
            metadata.WriteAsync(path, new MetadataChanges { Flagged = true }));

        var read = await metadata.ReadAsync(path);
        Assert.Equal((4, "Beach", true), (read.Rating, read.Caption, read.Flagged));
    }

    [ExifToolFact]
    public async Task Tag_trees_still_come_through_when_the_index_knows_them()
    {
        var metadata = new PhotoMetadataService(_exifTool!);
        var indexer = new LibraryIndexer(_index!, metadata);
        var path = _photos.CopySample(".jpg", "tree");
        await metadata.WriteAsync(path, new MetadataChanges { Tags = ["Animals/Birds/Seagull", "Beach"] });
        await indexer.SyncFolderAsync(_photos.Path);
        metadata.BasisFor = _index!.GetPhoto;

        // A tag list that only names the leaf keeps the file's tree, now taken from the index.
        await metadata.WriteAsync(path, new MetadataChanges { Tags = ["Seagull", "Beach", "Sunset"] });

        var read = await metadata.ReadAsync(path);
        Assert.Contains("Animals/Birds/Seagull", read.Tags);
        Assert.Contains("Sunset", read.Tags);
    }

    [ExifToolFact]
    public async Task A_reject_keeps_the_stars_known_to_the_index()
    {
        var metadata = new PhotoMetadataService(_exifTool!);
        var indexer = new LibraryIndexer(_index!, metadata);
        var path = _photos.CopySample(".jpg", "stars");
        await metadata.WriteAsync(path, new MetadataChanges { Rating = 3 });
        await indexer.SyncFolderAsync(_photos.Path);
        metadata.BasisFor = _index!.GetPhoto;

        await metadata.WriteAsync(path, new MetadataChanges { Rejected = true });
        await metadata.WriteAsync(path, new MetadataChanges { Rejected = false });

        var read = await metadata.ReadAsync(path);
        Assert.Equal((3, false), (read.Rating, read.Rejected));
    }

    [ExifToolFact]
    public async Task Refreshing_many_files_reads_them_once_and_drops_the_missing()
    {
        var metadata = new PhotoMetadataService(_exifTool!);
        var indexer = new LibraryIndexer(_index!, metadata);
        var kept = _photos.CopySample(".jpg", "kept");
        var gone = _photos.CopySample(".jpg", "gone");
        await indexer.SyncFolderAsync(_photos.Path);
        await metadata.WriteAsync(kept, new MetadataChanges { Rating = 5 });
        File.Delete(gone);

        var now = await indexer.RefreshFilesAsync([kept, gone]);

        Assert.Equal(5, now[kept]!.Rating);
        Assert.Null(now[gone]);
        Assert.Null(_index!.GetPhoto(gone));
        Assert.Equal(5, _index.GetPhoto(kept)!.Rating);
    }
}
