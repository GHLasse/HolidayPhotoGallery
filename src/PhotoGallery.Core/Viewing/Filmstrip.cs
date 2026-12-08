namespace PhotoGallery.Core.Viewing;

/// <summary>
/// Which photos the viewer's filmstrip holds, and whether the arrows beside the photo show.
/// <para>
/// The strip holds only a stretch of photos around the one on show, never the whole folder or library. A strip of
/// all 31,000 photos of a library is millions of pixels long, and past 2^21 pixels (about 15,000 tiles at 150 %
/// scale) Windows' compositor (DWM) stops clipping a scrolling list to its own edges: the tiles then draw over the
/// Edit pane's Undo, Before, Reset and Save, and no clip set by the app can stop it (WinUI issue 8028, "a known DWM
/// limitation"). A stretch of <see cref="Size"/> tiles stays far below that whatever the screen's scale.
/// </para>
/// </summary>
public static class Filmstrip
{
    /// <summary>The most photos the strip holds at once.</summary>
    public const int Size = 400;

    /// <summary>
    /// How close to either end of the stretch the photo on show may come before the stretch moves along. More than
    /// the strip can show on the widest screen, so the end of the stretch is never in view while more photos follow.
    /// </summary>
    public const int Margin = 100;

    /// <summary>
    /// Where the stretch starts for the photo at <paramref name="index"/> of <paramref name="count"/>.
    /// It stays where it was (<paramref name="start"/>) while the photo is well inside it, so stepping through photos
    /// doesn't rebuild the strip; otherwise it moves to have the photo in its middle. It never runs past either end.
    /// </summary>
    public static int Start(int count, int index, int start = -1)
    {
        if (count <= Size)
            return 0;
        index = Math.Clamp(index, 0, count - 1);
        var last = count - Size;
        if (start >= 0 && start <= last)
        {
            var fine = (index >= start + Margin || start == 0) && (index < start + Size - Margin || start == last);
            if (fine && index >= start && index < start + Size)
                return start;
        }
        return Math.Clamp(index - Size / 2, 0, last);
    }

    /// <summary>How many photos the stretch from <paramref name="start"/> holds.</summary>
    public static int Length(int count, int start) => Math.Max(0, Math.Min(Size, count - start));

    /// <summary>The arrow back shows only when there is a photo before this one.</summary>
    public static bool ShowsPrevious(int count, int index) => count > 0 && index > 0;

    /// <summary>The arrow on shows only when there is a photo after this one (Lasse 2026-12-08: at the last photo it did nothing).</summary>
    public static bool ShowsNext(int count, int index) => index < count - 1;
}
