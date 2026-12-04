namespace PhotoGallery.Core.Import;

/// <summary>
/// Web addresses for the website import (F-8): one typed into the dialog, and one pasted with Ctrl+V in the app,
/// which opens the dialog with it.
/// </summary>
public static class WebAddress
{
    /// <summary>An address typed into the dialog; one without http:// gets https://.</summary>
    public static bool TryParse(string? text, out Uri address)
    {
        text = text?.Trim() ?? "";
        if (text.Length > 0 && !text.Contains("://", StringComparison.Ordinal))
            text = "https://" + text;
        if (Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.Host.Contains('.'))
        {
            address = uri;
            return true;
        }
        address = null!;
        return false;
    }

    /// <summary>
    /// The address when text pasted into the app is one web address and nothing more: it starts with http://,
    /// https:// or www. and has no spaces in it. Other text (a sentence, a file path, a word with a dot) is null,
    /// so Ctrl+V doesn't open the dialog for it.
    /// </summary>
    public static Uri? FromPastedText(string? text)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text) || text.Any(char.IsWhiteSpace))
            return null;
        var looksLikeOne = text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                           text.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                           text.StartsWith("www.", StringComparison.OrdinalIgnoreCase);
        return looksLikeOne && TryParse(text, out var address) ? address : null;
    }
}

/// <summary>
/// The order the dialog loads its photos in (F-8): the chosen ones first, in gallery order, then the rest. Asked
/// again before every photo, so one chosen while the others load is next in line.
/// </summary>
public static class WebPreviewOrder
{
    /// <summary>The next item to load, or the default when every item is loaded.</summary>
    public static T? Next<T>(IEnumerable<T> items, ICollection<T> chosen, ICollection<T> loaded) where T : class
    {
        T? firstOther = null;
        foreach (var item in items)
        {
            if (loaded.Contains(item))
                continue;
            if (chosen.Contains(item))
                return item;
            firstOther ??= item;
        }
        return firstOther;
    }
}
