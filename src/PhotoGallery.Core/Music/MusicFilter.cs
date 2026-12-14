namespace PhotoGallery.Core.Music;

/// <summary>
/// Leaves podcasts, audiobooks and other non-songs out of the music choice, using only what is in the file's
/// tags and its place on disk: length, genre, folder names, rating and file type. (Later steps add tempo and
/// speech detection on top; the genre tags of real libraries are often wrong or empty.)
/// </summary>
public static class MusicFilter
{
    /// <summary>The audio files the scan reads. Windows plays all of them.</summary>
    public static readonly string[] Extensions = [".mp3", ".m4a", ".aac", ".flac", ".wav", ".wma", ".ogg"];

    /// <summary>Copy-protected formats that are listed but never played.</summary>
    public static readonly string[] ProtectedExtensions = [".m4p", ".aax", ".aa"];

    /// <summary>Under this many seconds a file is a jingle, not a song.</summary>
    public const int MinSeconds = 60;

    /// <summary>Over this many seconds (12 minutes) a file is a podcast, audiobook or mix.</summary>
    public const int MaxSeconds = 12 * 60;

    private static readonly string[] SpeechGenres =
    [
        "podcast", "audiobook", "audio book", "audio-book", "spoken", "speech", "hörbuch", "hörspiel", "hoerbuch",
        "hoerspiel", "comedy", "talk", "news", "interview", "lecture", "sermon", "radio show", "radio play", "drama",
        "education", "audio drama", "meditation guide", "language",
    ];

    private static readonly string[] SpeechFolders =
    [
        "podcast", "audiobook", "audio book", "audio-book", "hörbuch", "hörbücher", "hoerbuch", "hörspiel", "hoerspiel",
        "voice memo", "voicememo", "voice recordings", "ringtone", "audible", "lecture", "sermon", "sound effects", "sfx",
    ];

    /// <summary>Whether the scan reads a file with this name at all.</summary>
    public static bool IsMusicFile(string path) =>
        Extensions.Contains(System.IO.Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)
        || ProtectedExtensions.Contains(System.IO.Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Why a file is left out, or <see cref="MusicSkip.None"/> for a song. <paramref name="relativeFolder"/> is the
    /// file's folder below the music folder the user chose (the chosen folder's own name doesn't count: the user
    /// picked it on purpose); <paramref name="rating"/> is 0 for unrated, 1 to 5 stars.
    /// </summary>
    public static MusicSkip Classify(string path, string relativeFolder, string genre, int seconds, int rating)
    {
        if (ProtectedExtensions.Contains(System.IO.Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
            return MusicSkip.Protected;
        if (rating == 1)
            return MusicSkip.OneStar;
        if (IsSpeechGenre(genre))
            return MusicSkip.SpeechGenre;
        if (IsSpeechFolder(relativeFolder))
            return MusicSkip.SpeechFolder;
        if (seconds < MinSeconds)
            return MusicSkip.TooShort;
        if (seconds > MaxSeconds)
            return MusicSkip.TooLong;
        return MusicSkip.None;
    }

    /// <summary>Whether a genre tag names spoken word. Compares whole words, so "Talk Talk" style names of bands in a genre field don't matter but "Rock" isn't "drama".</summary>
    public static bool IsSpeechGenre(string genre)
    {
        if (string.IsNullOrWhiteSpace(genre))
            return false;
        var g = genre.Trim().ToLowerInvariant();
        // ID3v1 numbers that ATL leaves as "(101)": 101 = Speech, 183 = Podcast (Winamp extension).
        if (g is "(101)" or "(183)" or "101" or "183")
            return true;
        return SpeechGenres.Any(word => ContainsWord(g, word));
    }

    /// <summary>Whether any folder of a relative path is named like a podcast or audiobook folder.</summary>
    public static bool IsSpeechFolder(string relativeFolder)
    {
        if (string.IsNullOrEmpty(relativeFolder))
            return false;
        var parts = relativeFolder.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        return parts.Any(part => SpeechFolders.Any(name => part.Contains(name, StringComparison.OrdinalIgnoreCase)));
    }

    private static bool ContainsWord(string text, string word)
    {
        var at = 0;
        while ((at = text.IndexOf(word, at, StringComparison.Ordinal)) >= 0)
        {
            var before = at == 0 || !char.IsLetter(text[at - 1]);
            var end = at + word.Length;
            var after = end >= text.Length || !char.IsLetter(text[end]);
            if (before && after)
                return true;
            at = end;
        }
        return false;
    }
}
