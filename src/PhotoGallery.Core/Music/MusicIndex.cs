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
            CREATE TABLE IF NOT EXISTS music_beats (
                path TEXT NOT NULL UNIQUE COLLATE NOCASE,
                file_size INTEGER NOT NULL,
                file_mtime INTEGER NOT NULL,
                beats TEXT NOT NULL,
                downbeats TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS music_moods (
                path TEXT NOT NULL UNIQUE COLLATE NOCASE,
                file_size INTEGER NOT NULL,
                file_mtime INTEGER NOT NULL,
                embedding BLOB NOT NULL
            );
            CREATE TABLE IF NOT EXISTS music_loudness (
                path TEXT NOT NULL UNIQUE COLLATE NOCASE,
                file_size INTEGER NOT NULL,
                file_mtime INTEGER NOT NULL,
                lufs REAL NOT NULL,
                peak REAL NOT NULL
            );
            CREATE TABLE IF NOT EXISTS music_flags (name TEXT NOT NULL UNIQUE);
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
                command.CommandText = "DELETE FROM music_tracks WHERE path = $path; DELETE FROM music_beats WHERE path = $path; DELETE FROM music_loudness WHERE path = $path;";
                command.Parameters.AddWithValue("$path", path);
                command.ExecuteNonQuery();
            }
            transaction.Commit();
        }
    }

    /// <summary>Forgets everything; the next scan reads every file again.</summary>
    public void Clear() => Execute("DELETE FROM music_tracks; DELETE FROM music_beats; DELETE FROM music_moods; DELETE FROM music_loudness;");

    /// <summary>
    /// Remembers where a song's beats lie (an empty grid when none were found, so it isn't tried again) and its tempo.
    /// The grid belongs to the file as it is now: when the file changes, it is found again.
    /// </summary>
    public void SaveBeats(MusicTrack track, BeatGrid grid)
    {
        static string Join(IReadOnlyList<double> times) =>
            string.Join(',', times.Select(t => t.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)));
        lock (_lock)
        {
            using var transaction = _connection.BeginTransaction();
            using (var command = _connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO music_beats (path, file_size, file_mtime, beats, downbeats) VALUES ($path, $size, $mtime, $beats, $downbeats)
                    ON CONFLICT(path) DO UPDATE SET file_size = $size, file_mtime = $mtime, beats = $beats, downbeats = $downbeats;
                    """;
                command.Parameters.AddWithValue("$path", track.Path);
                command.Parameters.AddWithValue("$size", track.FileSize);
                command.Parameters.AddWithValue("$mtime", track.FileModifiedTicks);
                command.Parameters.AddWithValue("$beats", Join(grid.Beats));
                command.Parameters.AddWithValue("$downbeats", Join(grid.Downbeats));
                command.ExecuteNonQuery();
            }
            if (grid.IsUsable)
            {
                using var command = _connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = "UPDATE music_tracks SET bpm = $bpm WHERE path = $path;";
                command.Parameters.AddWithValue("$bpm", (int)Math.Round(grid.Bpm));
                command.Parameters.AddWithValue("$path", track.Path);
                command.ExecuteNonQuery();
            }
            transaction.Commit();
        }
    }

    /// <summary>The beats found for a song, or null when none were looked for yet (or the file has changed since).</summary>
    public BeatGrid? GetBeats(string path)
    {
        lock (_lock)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = """
                SELECT b.beats, b.downbeats FROM music_beats b JOIN music_tracks t ON t.path = b.path
                WHERE b.path = $path AND b.file_size = t.file_size AND b.file_mtime = t.file_mtime;
                """;
            command.Parameters.AddWithValue("$path", path);
            using var reader = command.ExecuteReader();
            if (!reader.Read())
                return null;
            static double[] Split(string text) => text.Length == 0 ? [] :
                text.Split(',').Select(x => double.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            return new BeatGrid(Split(reader.GetString(0)), Split(reader.GetString(1)));
        }
    }

    /// <summary>
    /// Once per <paramref name="flag"/>: forgets the songs found without any beat, so they are looked at again (after the
    /// way of reading songs got better, those that could not be read have a second chance). Returns whether it ran.
    /// </summary>
    public bool ForgetEmptyBeatsOnce(string flag)
    {
        lock (_lock)
        {
            using var transaction = _connection.BeginTransaction();
            using var command = _connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "INSERT OR IGNORE INTO music_flags (name) VALUES ($flag);";
            command.Parameters.AddWithValue("$flag", flag);
            var fresh = command.ExecuteNonQuery() > 0;
            if (fresh)
            {
                command.CommandText = "DELETE FROM music_beats WHERE beats = '';";
                command.ExecuteNonQuery();
            }
            transaction.Commit();
            return fresh;
        }
    }

    /// <summary>Remembers a song's mood fingerprint (an empty one when it could not be read, so it isn't tried again until the file changes).</summary>
    public void SaveMood(MusicTrack track, float[] embedding)
    {
        var bytes = new byte[embedding.Length * 4];
        Buffer.BlockCopy(embedding, 0, bytes, 0, bytes.Length);
        lock (_lock)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = """
                INSERT INTO music_moods (path, file_size, file_mtime, embedding) VALUES ($path, $size, $mtime, $embedding)
                ON CONFLICT(path) DO UPDATE SET file_size = $size, file_mtime = $mtime, embedding = $embedding;
                """;
            command.Parameters.AddWithValue("$path", track.Path);
            command.Parameters.AddWithValue("$size", track.FileSize);
            command.Parameters.AddWithValue("$mtime", track.FileModifiedTicks);
            command.Parameters.AddWithValue("$embedding", bytes);
            command.ExecuteNonQuery();
        }
    }

    /// <summary>The fingerprints of all songs whose file is unchanged since (empty ones left out), by path.</summary>
    public Dictionary<string, float[]> GetMoods()
    {
        var found = new Dictionary<string, float[]>(StringComparer.OrdinalIgnoreCase);
        lock (_lock)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = """
                SELECT m.path, m.embedding FROM music_moods m JOIN music_tracks t ON t.path = m.path
                WHERE m.file_size = t.file_size AND m.file_mtime = t.file_mtime AND length(m.embedding) > 0;
                """;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var bytes = (byte[])reader[1];
                var vector = new float[bytes.Length / 4];
                Buffer.BlockCopy(bytes, 0, vector, 0, vector.Length * 4);
                found[reader.GetString(0)] = vector;
            }
        }
        return found;
    }

    /// <summary>The playable songs whose mood hasn't been looked at (or whose file changed since).</summary>
    public IReadOnlyList<MusicTrack> GetWithoutMood()
    {
        var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        lock (_lock)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = "SELECT t.path FROM music_tracks t JOIN music_moods m ON m.path = t.path AND m.file_size = t.file_size AND m.file_mtime = t.file_mtime;";
            using var reader = command.ExecuteReader();
            while (reader.Read())
                done.Add(reader.GetString(0));
        }
        return GetUsable().Where(t => !done.Contains(t.Path)).ToList();
    }

    /// <summary>The playable songs whose beats haven't been looked for (or whose file changed since).</summary>
    public IReadOnlyList<MusicTrack> GetWithoutBeats()
    {
        HashSet<string> done;
        lock (_lock)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = "SELECT t.path FROM music_tracks t JOIN music_beats b ON b.path = t.path AND b.file_size = t.file_size AND b.file_mtime = t.file_mtime;";
            using var reader = command.ExecuteReader();
            done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (reader.Read())
                done.Add(reader.GetString(0));
        }
        return GetUsable().Where(t => !done.Contains(t.Path)).ToList();
    }

    /// <summary>Remembers how loud a song is; it belongs to the file as it is now.</summary>
    public void SaveLoudness(MusicTrack track, SongLoudness loudness)
    {
        lock (_lock)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = """
                INSERT INTO music_loudness (path, file_size, file_mtime, lufs, peak) VALUES ($path, $size, $mtime, $lufs, $peak)
                ON CONFLICT(path) DO UPDATE SET file_size = $size, file_mtime = $mtime, lufs = $lufs, peak = $peak;
                """;
            command.Parameters.AddWithValue("$path", track.Path);
            command.Parameters.AddWithValue("$size", track.FileSize);
            command.Parameters.AddWithValue("$mtime", track.FileModifiedTicks);
            command.Parameters.AddWithValue("$lufs", loudness.Lufs);
            command.Parameters.AddWithValue("$peak", loudness.PeakDb);
            command.ExecuteNonQuery();
        }
    }

    /// <summary>A song's loudness, or null when it wasn't measured yet (or the file has changed since).</summary>
    public SongLoudness? GetLoudness(string path)
    {
        lock (_lock)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = """
                SELECT l.lufs, l.peak FROM music_loudness l JOIN music_tracks t ON t.path = l.path
                WHERE l.path = $path AND l.file_size = t.file_size AND l.file_mtime = t.file_mtime;
                """;
            command.Parameters.AddWithValue("$path", path);
            using var reader = command.ExecuteReader();
            return reader.Read() ? new SongLoudness(reader.GetDouble(0), reader.GetDouble(1)) : null;
        }
    }

    /// <summary>The playable songs whose loudness hasn't been measured (or whose file changed since).</summary>
    public IReadOnlyList<MusicTrack> GetWithoutLoudness() => GetUsable().Where(t => GetLoudness(t.Path) is null).ToList();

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
