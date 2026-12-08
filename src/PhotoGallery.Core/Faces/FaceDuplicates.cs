namespace PhotoGallery.Core.Faces;

/// <summary>
/// Tells when two face boxes on one photo are the same face, so it is listed once. The face finder looks at a
/// photo several times (whole, in quarters, each mirrored too) and each look draws its own box; before
/// 2026-12-08 a tighter and a looser box of one face could both be kept (Lasse saw the same face twice).
/// </summary>
public static class FaceDuplicates
{
    /// <summary>Whether two boxes on the same photo frame the same face.</summary>
    public static bool SameFace(FaceBox a, FaceBox b) =>
        a.IoU(b) > 0.3 || a.Overlap(b) > 0.6 || a.CentredOn(b, 4);

    /// <summary>
    /// The faces of one photo that repeat another one, each with the face that stays in its place. The face kept
    /// is the one shown (not hidden), then the one with a name, then the one the finder was surest of.
    /// </summary>
    public static IReadOnlyList<(T Drop, T Keep)> Find<T>(IEnumerable<T> faces, Func<T, FaceBox> box, Func<T, bool> hidden,
                                                          Func<T, bool> named, Func<T, float> score)
    {
        var kept = new List<T>();
        var dropped = new List<(T, T)>();
        foreach (var face in faces.OrderBy(hidden).ThenByDescending(named).ThenByDescending(score))
        {
            var same = kept.FindIndex(k => SameFace(box(k), box(face)));
            if (same < 0)
                kept.Add(face);
            else
                dropped.Add((face, kept[same]));
        }
        return dropped;
    }
}
