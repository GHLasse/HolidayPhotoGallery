using System.Globalization;

namespace PhotoGallery.Core.Metadata;

/// <summary>
/// The search box over the tag and people lists in the filter bar. Long lists of hundreds of tags are hard to
/// scroll through, so a box above them narrows the list as you type; short lists don't get one, so it takes no
/// space there. A tag in a tree is found by any of its parts: "ele" finds Animals › Elephant, and "animals"
/// finds Animals and everything under it.
/// </summary>
public static class FilterListSearch
{
    /// <summary>Lists longer than this get the search box.</summary>
    public const int ShowAbove = 20;

    public static bool ShowsSearch(int count) => count > ShowAbove;

    private static readonly CompareInfo Compare = CultureInfo.InvariantCulture.CompareInfo;
    private const CompareOptions Loose = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace | CompareOptions.IgnoreWidth;
    private static readonly char[] WordBreaks = [' ', '\t', TagTree.Separator, '›', '>', '|', ','];

    /// <summary>The words typed: each one must be in the tag, in any order. Path signs ("/", "›", ">") split words too.</summary>
    public static string[] Words(string? query) =>
        (query ?? "").Split(WordBreaks, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>Whether the tag (or name) holds every typed word, ignoring case and accents ("cafe" finds Café).</summary>
    public static bool Matches(string tag, string? query) =>
        Words(query).All(w => Compare.IndexOf(tag, w, Loose) >= 0);

    /// <summary>
    /// The items that match, in the list's own order, but with the ones where every word starts a word of the
    /// tag first ("ele" puts Elephant before Gazelle).
    /// </summary>
    public static IReadOnlyList<T> Filter<T>(IEnumerable<T> items, Func<T, string> tag, string? query)
    {
        var words = Words(query);
        if (words.Length == 0)
            return items.ToList();
        return items
            .Select(item => (Item: item, Rank: Rank(tag(item), words)))
            .Where(m => m.Rank >= 0)
            .OrderBy(m => m.Rank) // stable: keeps the list order within each rank
            .Select(m => m.Item)
            .ToList();
    }

    // -1 no match, 0 every word starts a word of the tag, 1 some word is found inside a word.
    private static int Rank(string tag, string[] words)
    {
        var rank = 0;
        foreach (var word in words)
        {
            var at = Compare.IndexOf(tag, word, Loose);
            if (at < 0)
                return -1;
            if (!StartsAWord(tag, word))
                rank = 1;
        }
        return rank;
    }

    private static bool StartsAWord(string tag, string word)
    {
        for (var start = 0; start < tag.Length;)
        {
            var at = Compare.IndexOf(tag, word, start, Loose);
            if (at < 0)
                return false;
            if (at == 0 || !char.IsLetterOrDigit(tag[at - 1]))
                return true;
            start = at + 1;
        }
        return false;
    }
}
