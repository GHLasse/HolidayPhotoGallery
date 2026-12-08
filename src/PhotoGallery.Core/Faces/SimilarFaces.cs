using PhotoGallery.Core.Library;

namespace PhotoGallery.Core.Faces;

/// <summary>
/// The faces shown in "Hide faces like this one" (Lasse, 2026-11-21): the unnamed faces that look like a
/// face, most alike first. A face named from that dialog (Lasse, 2026-12-08) is no longer unnamed, so it
/// drops out of the list and is never hidden.
/// </summary>
public static class SimilarFaces
{
    /// <summary>The faces without a name that are at least <paramref name="minSimilarity"/> like
    /// <paramref name="face"/>, most alike first. The face itself and hidden faces are left out.</summary>
    public static IReadOnlyList<FoundFace> Unnamed(IEnumerable<FoundFace> faces, FoundFace face, double minSimilarity) =>
        [.. faces
            .Where(f => f.Id != face.Id && f.Person is null && !f.Ignored)
            .Select(f => (Face: f, Similarity: FaceAnalyzer.Similarity(f.Embedding, face.Embedding)))
            .Where(m => m.Similarity >= minSimilarity)
            .OrderByDescending(m => m.Similarity)
            .Select(m => m.Face)];

    /// <summary>The faces to hide when the dialog is confirmed: those still chosen, without any named
    /// in the meantime.</summary>
    public static IReadOnlyList<FoundFace> ToHide(IEnumerable<(FoundFace Face, bool Chosen)> shown, IReadOnlySet<long> named) =>
        [.. shown.Where(s => s.Chosen && !named.Contains(s.Face.Id)).Select(s => s.Face)];
}
