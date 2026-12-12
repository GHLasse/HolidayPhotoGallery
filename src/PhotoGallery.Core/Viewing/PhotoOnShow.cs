namespace PhotoGallery.Core.Viewing;

/// <summary>
/// Keeps the photo open in the viewer in the list of photos while it is open, so the viewer, the filmstrip and the
/// details beside it stay on that photo when new search results replace the list (Lasse 2026-12-12).
/// <para>
/// A repair, a new rating or a rename can take the photo on show out of the filter (e.g. Damaged files), or give it
/// another path. The grid then selected the next photo still shown, and the details followed it, while the viewer
/// went on showing the photo it had. Now the photo on show stays in the list, at the place it had, until the viewer
/// is closed; a renamed photo is found by its new path.
/// </para>
/// </summary>
public static class PhotoOnShow
{
    /// <summary>
    /// Where the photo at <paramref name="kept"/> goes in the new list <paramref name="after"/>, so it keeps its place
    /// among the photos it was between in the old list <paramref name="before"/>: in front of the first photo that
    /// followed it and is still listed, else after the last one before it that is, else at the end. -1 when the new
    /// list holds it already. Paths are compared without regard to case, as Windows does.
    /// </summary>
    public static int InsertAt(IReadOnlyList<string> before, IReadOnlyList<string> after, string kept)
    {
        var position = new Dictionary<string, int>(after.Count, StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < after.Count; i++)
            position.TryAdd(after[i], i);
        if (position.ContainsKey(kept))
            return -1;
        var was = -1;
        for (var i = 0; i < before.Count; i++)
        {
            if (string.Equals(before[i], kept, StringComparison.OrdinalIgnoreCase))
            {
                was = i;
                break;
            }
        }
        if (was < 0)
            return after.Count;
        for (var i = was + 1; i < before.Count; i++)
            if (position.TryGetValue(before[i], out var next))
                return next;
        for (var i = was - 1; i >= 0; i--)
            if (position.TryGetValue(before[i], out var previous))
                return previous + 1;
        return after.Count;
    }

    /// <summary>
    /// The path a photo has now: its new path when it is among <paramref name="renamed"/> (old path to new path),
    /// else the path it had.
    /// </summary>
    public static string Now(string path, IReadOnlyDictionary<string, string>? renamed) =>
        renamed is not null && renamed.TryGetValue(path, out var now) ? now : path;
}
