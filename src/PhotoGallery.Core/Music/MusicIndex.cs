using Microsoft.Data.Sqlite;

namespace PhotoGallery.Core.Music;

/// <summary>
/// The music index: what the scan found in the user's music folders, in its own small database next to the photo
/// index. Only a cache: the files stay the source of truth, and deleting the database just makes the next scan
/// read everything again. Music files are never changed.
/// </summary>
public sealed class MusicIndex : IDisposable
{
    private const int SchemaVersion = 1;
    private readonly SqliteConnection _connection;
    private readonly object _lock = new();

    public MusicIndex(string databasePath)
    {
        if (Path.GetDirectoryName(databasePath) is { Length: > 0 } folder)
            Directory.CreateDirectory(folder);
        _connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = databasePath, Pooling = false }.ToString());
        _connection.Open();
        EnsureSchema();
    }

    private void EnsureSchema()
    {
        var version = Scalar("PRAGMA user_version;");
        if (version != SchemaVersion)
            Execute("DROP TABLE IF EXISTS music_tracks;"); // a cache: rebuilt by the next scan
        Execute($"""
            PRAGMA journal_mode = WAL;
            CREATE TABLE IF NOT EXISTS music_tracks (
                path TEXT NOT NULL UNIQUE COLLATE NOCASE,
                root TEXT NOT NULL,
                file_size INTEGER NOT NULL,
                file_mtime INTEGER NOT NULL,
                title TEXT NOT NULL,
                artist TEXT NOT NULL,
                album TEXT NOT NULL,
                genre TEXT NOT NULL,
                year INTEGER,
                seconds INTEGER NOT NULL,
                rating INTEGER NOT NULL,
                bpm INTEGER,
                skip INTEGER NOT NULL
            );
            PRAGMA user_version = {SchemaVersion};
            """);
    }

    /// <summary>Adds a file or replaces its entry.</summary>
    public void Save(MusicTrack track)
    {
        lock (_lock)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = """
                INSERT INTO music_tracks (path, root, file_size, file_mtime, title, artist, album, genre, year, seconds, rating, bpm, skip)
                VALUES ($path, $root, $size, $mtime, $title, $artist, $album, $genre, $year, $seconds, $rating, $bpm, $skip)
                ON CONFLICT(path) DO UPDATE SET root = $root, file_size = $size, file_mtime = $mtime, title = $title, artist = $artist,
                    album = $album, genre = $genre, year = $year, seconds = $seconds, rating = $rating, bpm = $bpm, skip = $skip;
                """;
            command.Parameters.AddWithValue("$path", track.Path);
            command.Parameters.AddWithValue("$root", track.Root);
            command.Parameters.AddWithValue("$size", track.FileSize);
            command.Parameters.AddWithValue("$mtime", track.FileModifiedTicks);
            command.Parameters.AddWithValue("$title", track.Title);
            command.Parameters.AddWithValue("$artist", track.Artist);
            command.Parameters.AddWithValue("$album", track.Album);
            command.Parameters.AddWithValue("$genre", track.Genre);
            command.Parameters.AddWithValue("$year", (object?)track.Year ?? DBNull.Value);
            command.Parameters.AddWithValue("$seconds", track.Seconds);
            command.Parameters.AddWithValue("$rating", track.Rating);
            command.Parameters.AddWithValue("$bpm", (object?)track.Bpm ?? DBNull.Value);
            command.Parameters.AddWithValue("$skip", (int)track.Skip);
            command.ExecuteNonQuery();
        }
    }

    /// <summary>Takes files out of the index (they are gone, or their folder is no longer chosen).</summary>
    public void Remove(IEnumerable<string> paths)
    {
        lock (_lock)
        {
            using var transaction = _connection.BeginTransaction();
            foreach (var path in paths)
            {
                using var command = _connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = "DELETE FROM music_tracks WHERE path = $path;";
                command.Parameters.AddWithValue("$path", path);
                command.ExecuteNonQuery();
            }
            transaction.Commit();
        }
    }

    /// <summary>Forgets everything; the next scan reads every file again.</summary>
    public void Clear() => Execute("DELETE FROM music_tracks;");

    /// <summary>Size, date and folder of every indexed file, to see which ones changed.</summary>
    public Dictionary<string, (long Size, long Ticks, string Root)> GetKnown()
    {
        var known = new Dictionary<string, (long, long, string)>(StringComparer.OrdinalIgnoreCase);
        lock (_lock)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = "SELECT path, file_size, file_mtime, root FROM music_tracks;";
            using var reader = command.ExecuteReader();
            while (reader.Read())
                known[reader.GetString(0)] = (reader.GetInt64(1), reader.GetInt64(2), reader.GetString(3));
        }
        return known;
    }

    /// <summary>The songs that can be played, in artist, album, title order.</summary>
    public IReadOnlyList<MusicTrack> GetUsable() => Query("WHERE skip = 0");

    /// <summary>Every indexed file, played or not.</summary>
    public IReadOnlyList<MusicTrack> GetAll() => Query("");

    /// <summary>How many songs can be played, how many files were left out, and how many files there are.</summary>
    public (int Usable, int LeftOut, int Total) GetCounts()
    {
        lock (_lock)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = "SELECT COALESCE(SUM(skip = 0), 0), COALESCE(SUM(skip <> 0), 0), COUNT(*) FROM music_tracks;";
            using var reader = command.ExecuteReader();
            reader.Read();
            return (reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2));
        }
    }

    private List<MusicTrack> Query(string where)
    {
        var tracks = new List<MusicTrack>();
        lock (_lock)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = $"""
                SELECT path, root, file_size, file_mtime, title, artist, album, genre, year, seconds, rating, bpm, skip
                FROM music_tracks {where} ORDER BY artist COLLATE NOCASE, album COLLATE NOCASE, title COLLATE NOCASE, path;
                """;
            using var reader = command.ExecuteReader();
            while (reader.Read())
                tracks.Add(new MusicTrack(reader.GetString(0), reader.GetString(1), reader.GetInt64(2), reader.GetInt64(3),
                    reader.GetString(4), reader.GetString(5), reader.GetString(6), reader.GetString(7),
                    reader.IsDBNull(8) ? null : reader.GetInt32(8), reader.GetInt32(9), reader.GetInt32(10),
                    reader.IsDBNull(11) ? null : reader.GetInt32(11), (MusicSkip)reader.GetInt32(12)));
        }
        return tracks;
    }

    private long Scalar(string sql)
    {
        lock (_lock)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = sql;
            return Convert.ToInt64(command.ExecuteScalar() ?? 0L);
        }
    }

    private void Execute(string sql)
    {
        lock (_lock)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }
    }

    public void Dispose()
    {
        lock (_lock)
            _connection.Dispose();
    }
}

/// <summary>The slideshow music from the user's own folders: the playable songs of the music index.</summary>
public sealed class MusicLibrarySource(MusicIndex index) : IMusicSource
{
    public string Name => "Your music";

    public IReadOnlyList<MusicTrack> GetTracks() => index.GetUsable();
}
