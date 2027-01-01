using System.Globalization;

namespace PhotoGallery.Core.Import;

/// <summary>
/// A web address with a counter in it (F-8): "{n}" stands where a page or photo number goes, and the app reads
/// every address from the first number to the last.
/// </summary>
public static class UrlCounter
{
    public const string Placeholder = "{n}";

    /// <summary>The most numbers one scan counts through: a typo mustn't send thousands of requests to a site.</summary>
    public const int MaxNumbers = 500;

    public static bool IsIn(string? address) => address?.Contains(Placeholder, StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>
    /// The addresses in counting order, or null when the numbers or an address don't make sense. A first number
    /// written with leading zeros ("001") gives all numbers that many digits.
    /// </summary>
    /// <param name="firstWithoutNumber">Also read the address with nothing in place of the counter, before the
    /// numbers: galleries often call their first page "page.html" and the next ones "page2.html".</param>
    public static IReadOnlyList<Uri>? Expand(string? address, string? from, string? to, bool firstWithoutNumber = false)
    {
        from = from?.Trim() ?? "";
        to = to?.Trim() ?? "";
        if (!IsIn(address) ||
            !int.TryParse(from, NumberStyles.None, CultureInfo.InvariantCulture, out var first) ||
            !int.TryParse(to, NumberStyles.None, CultureInfo.InvariantCulture, out var last) ||
            last < first || (long)last - first >= MaxNumbers)
            return null;

        var digits = from.Length > 1 && from[0] == '0' ? from.Length : 1;
        var numbers = Enumerable.Range(0, last - first + 1)
            .Select(i => (first + i).ToString(CultureInfo.InvariantCulture).PadLeft(digits, '0'));
        if (firstWithoutNumber)
            numbers = numbers.Prepend("");

        var result = new List<Uri>();
        foreach (var number in numbers)
        {
            if (!WebAddress.TryParse(address!.Replace(Placeholder, number, StringComparison.OrdinalIgnoreCase), out var uri))
                return null;
            result.Add(uri);
        }
        // The counter stands in the path or the query: one scan reads one site.
        return result.All(u => WebSiteClient.SameHost(u, result[0])) ? result.Distinct().ToList() : null;
    }
}
