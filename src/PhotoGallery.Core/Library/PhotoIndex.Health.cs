namespace PhotoGallery.Core.Library;

/// <summary>The results of the quick file check (<see cref="FileCheck"/>), kept per photo.</summary>
public sealed partial class PhotoIndex
{
    /// <summary>Photos not checked yet, or changed since they were, newest first.</summary>
    public IReadOnlyList<(string Path, DateTime FileModifiedUtc)> GetUnchecked(int limit)
    {
        lock (_lock)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT p.path, p.file_mtime FROM main.photos p
                WHERE p.video = 0 AND NOT EXISTS (SELECT 1 FROM file_checks c WHERE c.photo_id = p.id AND c.file_mtime = p.file_mtime AND c.level >= $level)
                ORDER BY p.id DESC LIMIT $limit;
                """;
            cmd.Parameters.AddWithValue("$limit", limit);
            cmd.Parameters.AddWithValue("$level", FileCheck.Level);
            var result = new List<(string, DateTime)>();
            using var r = cmd.ExecuteReader();
            while (r.Read())
                result.Add((r.GetString(0), new DateTime(r.GetInt64(1), DateTimeKind.Utc)));
            return result;
        }
    }

    /// <summary>
    /// Notes what the check found for the file as it was at <paramref name="fileModifiedUtc"/>. A damaged file
    /// can be <paramref name="misnamed"/> too; that is kept beside its damage, and so is what is wrong with its
    /// thumbnail (<paramref name="preview"/>). Windows failing to make a thumbnail is seen in the grid, not in the
    /// file, so a check of the same file keeps that note (<see cref="NoteWindowsThumbnail"/>).
    /// </summary>
    public void SaveCheck(string path, FileHealth health, DateTime fileModifiedUtc, bool misnamed = false,
                          PreviewHealth preview = PreviewHealth.Fine, bool keepWindowsNote = true)
    {
        lock (_lock)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = $"""
                INSERT INTO file_checks (photo_id, health, file_mtime, level, misnamed, preview)
                SELECT id, $health, $mtime, $level, $misnamed, $preview FROM main.photos WHERE path = $path
                ON CONFLICT (photo_id) DO UPDATE SET health = excluded.health, file_mtime = excluded.file_mtime, level = excluded.level,
                    misnamed = excluded.misnamed,
                    preview = CASE WHEN $keep = 1 AND excluded.preview = 0 AND file_checks.preview = {(int)PreviewHealth.NoWindowsThumbnail}
                                        AND file_checks.file_mtime = excluded.file_mtime
                                   THEN file_checks.preview ELSE excluded.preview END;
                """;
            cmd.Parameters.AddWithValue("$misnamed", misnamed || health == FileHealth.Misnamed ? 1 : 0);
            cmd.Parameters.AddWithValue("$path", path);
            cmd.Parameters.AddWithValue("$health", (int)health);
            cmd.Parameters.AddWithValue("$mtime", fileModifiedUtc.Ticks);
            cmd.Parameters.AddWithValue("$level", FileCheck.Level);
            cmd.Parameters.AddWithValue("$preview", (int)preview);
            cmd.Parameters.AddWithValue("$keep", keepWindowsNote ? 1 : 0);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// Notes that Windows gave only the file-type icon for the photo instead of a thumbnail (<paramref name="missing"/>),
    /// or that it makes one again. Kept for the file as it is now: once it changes, the grid finds out again. A photo
    /// not checked yet gets a row the background check fills in later. A thumbnail found broken in the file wins.
    /// </summary>
    public void NoteWindowsThumbnail(string path, bool missing)
    {
        lock (_lock)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = missing
                ? $"""
                  INSERT INTO file_checks (photo_id, health, file_mtime, level, misnamed, preview)
                  SELECT id, 0, file_mtime, 0, 0, {(int)PreviewHealth.NoWindowsThumbnail} FROM main.photos WHERE path = $path
                  ON CONFLICT (photo_id) DO UPDATE SET preview = {(int)PreviewHealth.NoWindowsThumbnail}
                  WHERE file_checks.preview = 0 AND file_checks.file_mtime = excluded.file_mtime;
                  """
                : $"""
                  UPDATE file_checks SET preview = 0
                  WHERE preview = {(int)PreviewHealth.NoWindowsThumbnail} AND photo_id = (SELECT id FROM main.photos WHERE path = $path);
                  """;
            cmd.Parameters.AddWithValue("$path", path);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>What the check last found in the photo's file (and the file not changed since); Whole when not checked.</summary>
    public FileHealth GetHealth(string path)
    {
        lock (_lock)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT c.health FROM file_checks c JOIN main.photos p ON p.id = c.photo_id
                WHERE p.path = $path AND c.file_mtime = p.file_mtime;
                """;
            cmd.Parameters.AddWithValue("$path", path);
            return cmd.ExecuteScalar() is long value ? (FileHealth)value : FileHealth.Whole;
        }
    }

    /// <summary>What is wrong with the photo's thumbnail, as last found (and the file not changed since).</summary>
    public PreviewHealth GetPreviewHealth(string path)
    {
        lock (_lock)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT c.preview FROM file_checks c JOIN main.photos p ON p.id = c.photo_id
                WHERE p.path = $path AND c.file_mtime = p.file_mtime;
                """;
            cmd.Parameters.AddWithValue("$path", path);
            return cmd.ExecuteScalar() is long value ? (PreviewHealth)value : PreviewHealth.Fine;
        }
    }

    /// <summary>How many photos the check found damaged (and not changed since); a wrong extension and a broken thumbnail count too.</summary>
    public int CountDamaged()
    {
        lock (_lock)
            return Convert.ToInt32(Scalar($"""
                SELECT COUNT(*) FROM file_checks c JOIN photos p ON p.id = c.photo_id
                WHERE (c.health <> 0 OR c.preview <> 0) AND c.file_mtime = p.file_mtime;
                """));
    }

    /// <summary>How many photos have a broken or missing thumbnail (and not changed since), whatever else is wrong with them.</summary>
    public int CountPreviewProblems()
    {
        lock (_lock)
            return Convert.ToInt32(Scalar($"""
                SELECT COUNT(*) FROM file_checks c JOIN photos p ON p.id = c.photo_id
                WHERE c.preview <> 0 AND c.file_mtime = p.file_mtime;
                """));
    }

    /// <summary>The photos whose name claims the wrong format (and not changed since), with their index entries.</summary>
    public IReadOnlyList<IndexedPhoto> GetMisnamed() =>
        Search(new PhotoQuery { MisnamedOnly = true });

    /// <summary>How many photos have a name claiming the wrong format.</summary>
    public int CountMisnamed()
    {
        lock (_lock)
            return Convert.ToInt32(Scalar($"""
                SELECT COUNT(*) FROM file_checks c JOIN photos p ON p.id = c.photo_id
                WHERE (c.health = {(int)FileHealth.Misnamed} OR c.misnamed = 1) AND c.file_mtime = p.file_mtime;
                """));
    }

    /// <summary>Other photos in the library with this file name: maybe copies of a damaged one.</summary>
    public IReadOnlyList<string> FindByFileName(string fileName, string except)
    {
        lock (_lock)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT path FROM photos WHERE file_name = $name AND path <> $except ORDER BY path LIMIT 20;";
            cmd.Parameters.AddWithValue("$name", fileName);
            cmd.Parameters.AddWithValue("$except", except);
            var result = new List<string>();
            using var r = cmd.ExecuteReader();
            while (r.Read())
                result.Add(r.GetString(0));
            return result;
        }
    }
}
