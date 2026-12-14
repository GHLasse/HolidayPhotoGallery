using ATL;

namespace PhotoGallery.Core.Music;

/// <summary>Reads the tags and length of one music file (title, artist, album, genre, year, rating, tempo). The file is only read.</summary>
public static class MusicTagReader
{
    /// <summary>
    /// The index entry for a file found below <paramref name="root"/>. A file whose details can't be read gets
    /// <see cref="MusicSkip.Unreadable"/>, so it isn't tried again until it changes.
    /// </summary>
    public static MusicTrack Read(string path, string root)
    {
        var info = new FileInfo(path);
        var relativeFolder = RelativeFolder(path, root);
        var fallbackTitle = System.IO.Path.GetFileNameWithoutExtension(path);
        try
        {
            if (MusicFilter.ProtectedExtensions.Contains(info.Extension, StringComparer.OrdinalIgnoreCase))
                return Make(info, root, fallbackTitle, "", "", "", null, 0, 0, null, MusicSkip.Protected);

            var track = new Track(path);
            var seconds = track.Duration;
            var rating = StarsOf(track.Popularity ?? 0f);
            var genre = track.Genre ?? "";
            var skip = MusicFilter.Classify(path, relativeFolder, genre, seconds, rating);
            return Make(info, root,
                string.IsNullOrWhiteSpace(track.Title) ? fallbackTitle : track.Title.Trim(),
                (track.Artist ?? "").Trim(), (track.Album ?? "").Trim(), genre.Trim(),
                track.Year > 0 ? track.Year : null, seconds, rating,
                track.BPM > 0 ? (int)track.BPM : null, skip);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
                                   or ArgumentException or NotSupportedException or InvalidOperationException)
        {
            return Make(info, root, fallbackTitle, "", "", "", null, 0, 0, null, MusicSkip.Unreadable);
        }
    }

    /// <summary>ATL's popularity (0 to 1, 0 = unrated) as 0 to 5 stars.</summary>
    public static int StarsOf(float popularity) =>
        popularity <= 0f ? 0 : Math.Clamp((int)Math.Ceiling(popularity * 5f - 0.001f), 1, 5);

    /// <summary>The folder of a file below the chosen root, e.g. "Podcasts\Tech"; empty for a file directly in the root.</summary>
    public static string RelativeFolder(string path, string root)
    {
        var folder = System.IO.Path.GetDirectoryName(path) ?? "";
        var relative = System.IO.Path.GetRelativePath(root, folder);
        return relative == "." || relative.StartsWith("..", StringComparison.Ordinal) ? "" : relative;
    }

    private static MusicTrack Make(FileInfo info, string root, string title, string artist, string album, string genre,
                                   int? year, int seconds, int rating, int? bpm, MusicSkip skip) =>
        new(info.FullName, root, info.Exists ? info.Length : 0, info.Exists ? info.LastWriteTimeUtc.Ticks : 0,
            title, artist, album, genre, year, seconds, rating, bpm, skip);
}
