using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace PhotoGallery.Core.Music;

/// <summary>Where the word that matched was found.</summary>
public enum NameWhere
{
    Title, Folder, Album, Genre,
}

/// <summary>A song named after the show: the word found, where, and how much it lifts the song.</summary>
public sealed record NameMatch(string Word, NameWhere Where, double Boost, double Share, string? Theme = null)
{
    /// <summary>Whether the word names the same occasion as built-in songs of this role.</summary>
    public bool IsOccasion(string? role) => (role, Theme) switch
    {
        (MusicRoles.Wedding, "wedding" or "love") => true,
        (MusicRoles.Winter, "christmas" or "snow") => true,
        (MusicRoles.Kids, "kids" or "birthday") => true,
        _ => false,
    };
}

/// <summary>
/// Finds own songs whose title, music subfolder or album names one of the show's places or themes, and lifts them in the
/// ranking. Only the show's own subjects are looked for, as whole words, so a title alone never makes up a place.
/// </summary>
public static partial class SongNames
{
    /// <summary>A song whose mood fit is under this gets no boost.</summary>
    public const float LowestFit = 0.25f;

    /// <summary>A word in the album name counts this much of one in the title.</summary>
    public const double AlbumWeight = 0.5;

    public static IReadOnlyDictionary<string, NameMatch> Find(IReadOnlyList<ShowSubject> subjects, IEnumerable<MusicTrack> tracks)
    {
        var found = new Dictionary<string, NameMatch>(StringComparer.OrdinalIgnoreCase);
        if (subjects.Count == 0)
            return found;
        var words = subjects.SelectMany(s => s.Words.Select(w => (Subject: s, Word: w, Key: Fold(w))))
            .Where(w => w.Key.Length > 0).OrderByDescending(w => w.Subject.Boost).ToList();
        foreach (var track in tracks)
        {
            var places = new List<(NameWhere Where, string Text, double Weight)>
            {
                (NameWhere.Title, Fold(CleanTitle(track.Title, track.Artist)), 1),
                (NameWhere.Album, Fold(CleanTitle(track.Album, track.Artist)), AlbumWeight),
            };
            places.AddRange(Folders(track).Select(f => (NameWhere.Folder, Fold(f), 1.0)));
            var genre = Fold(track.Genre);
            NameMatch? best = null;
            foreach (var (subject, word, key) in words)
            {
                foreach (var (where, text, weight) in places)
                    if (subject.Boost * weight > (best?.Boost ?? 0) && Contains(text, key))
                        best = new NameMatch(word, where, subject.Boost * weight, subject.Share, subject.Theme);
                if (subject.Theme is "christmas" or "kids" && subject.Boost > (best?.Boost ?? 0) && Contains(genre, key))
                    best = new NameMatch(word, NameWhere.Genre, subject.Boost, subject.Share, subject.Theme);
            }
            if (best is not null)
                found[OwnMusic.ToSong(track).Id] = best;
        }
        return found;
    }

    /// <summary>
    /// The title without what doesn't describe the song: the artist's name, "Live in …", "Remastered" and featured guests.
    /// </summary>
    public static string CleanTitle(string title, string artist)
    {
        var text = Extras().Replace(title, " ");
        if (!string.IsNullOrWhiteSpace(artist))
            text = Regex.Replace(text, $@"(?<!\w){Regex.Escape(artist.Trim())}(?!\w)", " ", RegexOptions.IgnoreCase);
        else if (text.LastIndexOf(" - ", StringComparison.Ordinal) is var dash and >= 0)
            text = text[(dash + 3)..]; // a file name like "Artist - Title"
        // An album or song called only after its artist keeps nothing, which is right.
        return text;
    }

    [GeneratedRegex(@"[\(\[][^\)\]]*\b(live|remaster(ed)?|feat\.?|ft\.?|version|edit|mix)\b[^\)\]]*[\)\]]|\b(live (in|at|from)\b.*|remaster(ed)?\b|(feat\.|ft\.)\s.*)", RegexOptions.IgnoreCase)]
    private static partial Regex Extras();

    /// <summary>The names of the folders between the music folder and the song; the artist's and the album's folder don't count here.</summary>
    private static IEnumerable<string> Folders(MusicTrack track)
    {
        var folder = Path.GetDirectoryName(track.Path);
        if (string.IsNullOrEmpty(folder) || string.IsNullOrEmpty(track.Root))
            return [];
        var relative = Path.GetRelativePath(track.Root, folder);
        if (relative == "." || relative.StartsWith("..", StringComparison.Ordinal))
            return [];
        return relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries)
            .Where(f => !string.Equals(f, track.Artist, StringComparison.OrdinalIgnoreCase) && !string.Equals(f, track.Album, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Lower case without accents, words split by single spaces and with a space at both ends.</summary>
    private static string Fold(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "";
        var folded = new StringBuilder(" ");
        foreach (var c in text.Normalize(NormalizationForm.FormD))
        {
            if (char.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
                continue;
            if (char.IsLetterOrDigit(c))
                folded.Append(char.ToLowerInvariant(c));
            else if (folded[^1] != ' ')
                folded.Append(' ');
        }
        if (folded[^1] != ' ')
            folded.Append(' ');
        return folded.Length > 1 ? folded.ToString() : "";
    }

    /// <summary>Whole words only; Chinese has no spaces, so there any place in the text counts.</summary>
    private static bool Contains(string text, string word)
        => text.Length > 0 && text.Contains(word.Any(IsHan) ? word.Trim() : word, StringComparison.Ordinal);

    private static bool IsHan(char c) => c is >= '\u4E00' and <= '\u9FFF';

    /// <summary>
    /// Own and built-in songs in one list, best first: the mood fit, plus the name's boost for an own song named after
    /// the show whose fit is not too low.
    /// </summary>
    public static IReadOnlyList<(Song Song, float Fit, bool Named)> Boost(IReadOnlyList<(Song Song, float Fit)> own,
        IReadOnlyList<(Song Song, float Fit)> builtIn, IReadOnlyDictionary<string, NameMatch> names)
        => own.Select(s => names.TryGetValue(s.Song.Id, out var match) && s.Fit >= LowestFit
                ? (s.Song, Fit: (float)(s.Fit + match.Boost), Named: true)
                : (s.Song, s.Fit, Named: false))
            .Concat(builtIn.Select(s => (s.Song, s.Fit, Named: false)))
            .OrderByDescending(s => s.Fit)
            .ToList();

    /// <summary>
    /// The playing order. A named song opens the show when it is as close to the best as the songs that take turns
    /// anyway (<see cref="SongVariety.StillClose"/>); the named ones take turns among themselves. Then come the named
    /// songs without a mood, then the others as <see cref="SongVariety"/> orders them.
    /// </summary>
    public static IReadOnlyList<Song> Order(IReadOnlyList<(Song Song, float Fit, bool Named)> ranked, IReadOnlyList<Song> namedWithoutMood,
        Random random, IReadOnlyList<string> openers)
    {
        var named = Leading(ranked);
        var first = SongVariety.Order(named, random, openers);
        var unrated = namedWithoutMood.ToArray();
        random.Shuffle(unrated);
        var taken = named.Select(s => s.Song.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var rest = ranked.Where(s => !taken.Contains(s.Song.Id)).Select(s => (s.Song, s.Fit)).ToList();
        return [.. first, .. SongVariety.LeastHeardFirst(unrated, openers), .. SongVariety.Order(rest, random, openers)];
    }

    /// <summary>Whether the show opens with a song chosen for its name.</summary>
    public static bool OpensByName(IReadOnlyList<Song> order, IReadOnlyList<(Song Song, float Fit, bool Named)> ranked,
        IReadOnlyList<Song> namedWithoutMood, IReadOnlyDictionary<string, NameMatch> names)
        => order.Count > 0 && names.ContainsKey(order[0].Id) && (Leading(ranked).Count > 0 || namedWithoutMood.Count > 0);

    private static List<(Song Song, float Fit)> Leading(IReadOnlyList<(Song Song, float Fit, bool Named)> ranked)
        => ranked.Where(s => s.Named && s.Fit >= ranked[0].Fit - SongVariety.StillClose).Select(s => (s.Song, s.Fit)).ToList();

    /// <summary>A shuffled plan with the named songs moved (or added) to the front.</summary>
    public static MusicPlan AtFront(MusicPlan plan, IReadOnlyList<Song> named, Random random, IReadOnlyList<string> openers)
    {
        if (named.Count == 0)
            return plan;
        var front = named.ToArray();
        random.Shuffle(front);
        var taken = front.Select(s => s.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new MusicPlan([.. SongVariety.LeastHeardFirst(front, openers), .. plan.Tracks.Where(s => !taken.Contains(s.Id))],
            MusicReason.OwnMusic, true);
    }
}
