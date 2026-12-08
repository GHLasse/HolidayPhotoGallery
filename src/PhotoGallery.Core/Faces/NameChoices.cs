using PhotoGallery.Core.Metadata;

namespace PhotoGallery.Core.Faces;

/// <summary>
/// The names offered while typing who a face is. The people the face most likely is come first; when none of
/// them fits what was typed, everyone named anywhere in the library is searched, not only the people in the
/// folder or search shown (Lasse, 2026-12-08: the right person was often missing when naming "Faces that may be").
/// Case and accents are ignored ("rene" finds René), and names where the typed words start a word come first.
/// </summary>
public static class NameChoices
{
    /// <summary>How many names the list under the box shows at most.</summary>
    public const int MaxShown = 8;

    public static IReadOnlyList<string> Match(string? typed, IReadOnlyList<string> likely, IEnumerable<string> everyone, int max = MaxShown)
    {
        if (FilterListSearch.Words(typed).Length == 0)
            return likely.Take(max).ToList();
        return FilterListSearch.Filter(likely, n => n, typed)
            .Concat(FilterListSearch.Filter(everyone, n => n, typed))
            .Distinct(StringComparer.CurrentCultureIgnoreCase)
            .Take(max)
            .ToList();
    }
}
