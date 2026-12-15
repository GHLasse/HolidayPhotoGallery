namespace PhotoGallery.Core.Faces;

/// <summary>Matches found faces with the people named in a file.</summary>
public static class FaceLinks
{
    /// <summary>The name of the person whose box covers this face (both on the stored pixels), or null.</summary>
    public static string? PersonFor(FaceBox face, IReadOnlyList<PersonTag> people)
    {
        string? best = null;
        var bestScore = 0.0;
        foreach (var person in people)
        {
            var score = Match(person.Box, face);
            if (score > bestScore)
            {
                best = person.Name;
                bestScore = score;
            }
        }
        return best;
    }

    /// <summary>
    /// The people of a photo after naming one face: anyone already on that face is replaced, and any other tag of
    /// the same person is dropped now that their face is known: a box-less one (Windows Live Photo Gallery) or a
    /// second box around the same face drawn by another program, which would show them twice (Lasse, 2026-12-08).
    /// </summary>
    /// <param name="allowSecondFace">
    /// The person is on this photo twice (a mirror reflection): their tag on another face stays. Only a box-less
    /// tag of them (the whole photo) is replaced, as it is the same person now shown by a face.
    /// </param>
    public static IReadOnlyList<PersonTag> Name(IReadOnlyList<PersonTag> people, FaceBox face, string name, bool allowSecondFace = false)
    {
        var result = people
            .Where(p => Match(p.Box, face) == 0)
            .Where(p => !p.Name.Equals(name.Trim(), StringComparison.CurrentCultureIgnoreCase) || (allowSecondFace && !IsWholePhoto(p.Box)))
            .ToList();
        result.Add(new PersonTag(name.Trim(), face));
        return result;
    }

    /// <summary>The people of a photo after taking the name off one face, with any other tag of that person.</summary>
    /// <param name="onlyThisFace">
    /// The person is on another face of the photo too: only the tag on this face goes, not their other tags.
    /// </param>
    public static IReadOnlyList<PersonTag> Unname(IReadOnlyList<PersonTag> people, FaceBox face, bool onlyThisFace = false)
    {
        if (onlyThisFace)
            return people.Where(p => Match(p.Box, face) == 0).ToList();
        var names = people.Where(p => Match(p.Box, face) > 0).Select(p => p.Name).ToList();
        return people.Where(p => Match(p.Box, face) == 0 && !names.Contains(p.Name, StringComparer.CurrentCultureIgnoreCase)).ToList();
    }

    /// <summary>A tag that covers (nearly) the whole photo: someone tagged without marking their face.</summary>
    private static bool IsWholePhoto(FaceBox box) => box.Area > 0.9;

    /// <summary>
    /// How well a person's box in the file fits a found face, 0 when it is not that face. Programs draw face
    /// boxes differently (Windows Live Photo Gallery's are looser and include hair and chin), so either a good
    /// overlap or a face lying mostly inside a box not much bigger than it will do. A box around the whole
    /// photo (a person tagged without marking the face) does not claim every face.
    /// </summary>
    internal static double Match(FaceBox person, FaceBox face)
    {
        var iou = person.IoU(face);
        if (iou > 0.3)
            return iou;
        var inside = face.Area <= 0 ? 0 : person.Overlap(face) * Math.Min(person.Area, face.Area) / face.Area;
        if (inside >= 0.7 && person.Area <= face.Area * 6)
            return Math.Max(iou, 0.3);
        // A box centred on the face but drawn tighter (phones and Google mark only eyes to mouth) or a little
        // shifted (hair above, chin below) is that face too, so one face does not show up twice (Lasse, 2026-12-08).
        return person.Area <= 0.9 && person.CentredOn(face, 8) ? Math.Max(iou, 0.3) : 0;
    }
}
