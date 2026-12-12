using PhotoGallery.Core.Faces;

namespace PhotoGallery.Core.Editing;

/// <summary>
/// Decides how much of a restored face Scale up uses, so nobody comes out looking like someone else (Lasse,
/// 2026-12-01: no slider, since there is no preview). The face recognition model describes the face as the upscaler
/// drew it and with the restored face blended in at a few amounts, and the largest amount that still looks like the
/// person is taken. When the person is named in People, their other photos are the measure (the restored face may then
/// even look more like them than the blurry one did); otherwise the face before restoring is.
/// </summary>
public static class IdentityCheck
{
    /// <summary>The amounts tried, largest first.</summary>
    public static readonly float[] Mixes = [0.9f, 0.75f, 0.6f, 0.45f, 0.3f];

    /// <summary>How much less like their other photos the face may become (similarity, 0 to 1).</summary>
    public const double AllowedLoss = 0.05;

    /// <summary>Without other photos: how like the face before restoring it must stay.</summary>
    public const double KeepSimilar = 0.8;

    /// <summary>
    /// The amount to use: the largest of <see cref="Mixes"/> whose result (<paramref name="describeAt"/> gives its
    /// description) still looks like the person, or 0. <paramref name="before"/> describes the face before restoring;
    /// <paramref name="references"/> are the person's faces on other photos (may be empty).
    /// </summary>
    public static float Choose(float[] before, Func<float, float[]> describeAt, IReadOnlyList<float[]> references)
    {
        if (references.Count > 0)
        {
            var baseline = Likeness(before, references);
            foreach (var mix in Mixes)
                if (Likeness(describeAt(mix), references) >= baseline - AllowedLoss)
                    return mix;
            return 0;
        }
        foreach (var mix in Mixes)
            if (FaceAnalyzer.Similarity(describeAt(mix), before) >= KeepSimilar)
                return mix;
        return 0;
    }

    /// <summary>
    /// How much a face looks like a person: the mean similarity to the three of their faces it is most like (one odd
    /// photo of them doesn't decide it).
    /// </summary>
    public static double Likeness(float[] face, IReadOnlyList<float[]> references) =>
        references.Select(r => FaceAnalyzer.Similarity(face, r)).OrderByDescending(s => s).Take(3).Average();

    /// <summary>
    /// The faces of the named person this face most likely is (at least <see cref="FaceAnalyzer.SamePerson"/> alike),
    /// up to <paramref name="max"/> of the most alike; empty when it is nobody named.
    /// </summary>
    public static IReadOnlyList<float[]> ReferencesFor(float[] face, IEnumerable<(string Person, float[] Embedding)> named, int max = 20)
    {
        var best = named.GroupBy(n => n.Person, StringComparer.OrdinalIgnoreCase)
                        .Select(g => (Faces: g.Select(n => n.Embedding).ToList(), Score: Likeness(face, g.Select(n => n.Embedding).ToList())))
                        .Where(p => p.Score >= FaceAnalyzer.SamePerson)
                        .OrderByDescending(p => p.Score)
                        .FirstOrDefault();
        return best.Faces is null ? []
            : best.Faces.OrderByDescending(f => FaceAnalyzer.Similarity(face, f)).Take(max).ToList();
    }
}
