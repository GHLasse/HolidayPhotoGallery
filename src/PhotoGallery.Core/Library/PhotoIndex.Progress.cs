namespace PhotoGallery.Core.Library;

/// <summary>How far the background jobs have got through the library, for Settings to show.</summary>
public readonly record struct JobProgress(int Done, int Total)
{
    /// <summary>Done in whole per cent, rounded down so 100 % means really all.</summary>
    public int Percent => Total == 0 ? 100 : (int)Math.Floor(100.0 * Done / Total);

    /// <summary>The photo being worked on now, counted from 1, as progress texts show it (<see cref="ProgressLabel"/>).</summary>
    public int Next => Math.Min(Done + 1, Total);

    /// <summary>
    /// For a job that only knows what is still waiting (a queue that new work can join): <paramref name="done"/>
    /// finished since it started, of those plus the <paramref name="left"/> still waiting (the one worked on now included).
    /// </summary>
    public static JobProgress FromLeft(int done, int left) => new(Math.Max(0, done), Math.Max(0, done) + Math.Max(0, left));
}

public sealed partial class PhotoIndex
{
    /// <summary>Photos and videos with a picture vector (search in your own words, auto-tagging), of all.</summary>
    public JobProgress GetVectorProgress() => Progress(
        "SELECT COUNT(*) FROM main.photos p WHERE EXISTS (SELECT 1 FROM picture_vectors v WHERE v.photo_id = p.id);",
        "SELECT COUNT(*) FROM main.photos;");

    /// <summary>Photos looked at for faces, of all photos (videos aren't).</summary>
    public JobProgress GetFaceScanProgress() => Progress(
        "SELECT COUNT(*) FROM main.photos p WHERE p.video = 0 AND EXISTS (SELECT 1 FROM face_scans s WHERE s.photo_id = p.id);",
        "SELECT COUNT(*) FROM main.photos WHERE video = 0;");

    /// <summary>
    /// Photos measured for quality hints, of all photos. One waiting to be measured again (see
    /// <see cref="GetNotQualityChecked"/>) isn't done yet, so the count goes up while it is.
    /// </summary>
    public JobProgress GetQualityProgress() => Progress(
        """
        SELECT COUNT(*) FROM main.photos p WHERE p.video = 0 AND EXISTS (SELECT 1 FROM shot_quality q WHERE q.photo_id = p.id
            AND NOT (q.middle_sharpness IS NULL AND q.ignored = 0 AND q.hints = 0));
        """,
        "SELECT COUNT(*) FROM main.photos WHERE video = 0;");

    /// <summary>
    /// Photos and videos with a fingerprint for the file as it is now (finding duplicates, stacking similar shots),
    /// of all. One that changed since its fingerprint was taken isn't done, like in <see cref="GetNotPictureHashed"/>.
    /// </summary>
    public JobProgress GetPictureHashProgress() => Progress(
        "SELECT COUNT(*) FROM main.photos p WHERE EXISTS (SELECT 1 FROM picture_hashes h WHERE h.photo_id = p.id AND h.file_mtime = p.file_mtime);",
        "SELECT COUNT(*) FROM main.photos;");

    /// <summary>Photos checked for damage at the current depth of check, for the file as it is now, of all photos (videos aren't).</summary>
    public JobProgress GetFileCheckProgress() => Progress(
        $"SELECT COUNT(*) FROM main.photos p WHERE p.video = 0 AND EXISTS (SELECT 1 FROM file_checks c WHERE c.photo_id = p.id AND c.file_mtime = p.file_mtime AND c.level >= {FileCheck.Level});",
        "SELECT COUNT(*) FROM main.photos WHERE video = 0;");

    private JobProgress Progress(string doneSql, string totalSql)
    {
        lock (_lock)
        {
            using var done = _connection.CreateCommand();
            done.CommandText = doneSql;
            using var total = _connection.CreateCommand();
            total.CommandText = totalSql;
            return new JobProgress(Convert.ToInt32(done.ExecuteScalar()), Convert.ToInt32(total.ExecuteScalar()));
        }
    }
}
