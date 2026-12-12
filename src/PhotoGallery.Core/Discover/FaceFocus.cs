using PhotoGallery.Core.Faces;
using PhotoGallery.Core.Library;
using PhotoGallery.Core.Metadata;

namespace PhotoGallery.Core.Discover;

/// <summary>
/// Which band of a photo the wide Discover banner shows (DS-1). A photo fills the banner's width, so a tall photo is
/// cut at the top and bottom; instead of always cutting evenly, the banner shows the band with the most faces
/// (from the face index and the people regions in the file). Photos without faces keep the even cut.
/// </summary>
public static class FaceFocus
{
    /// <summary>The cut that keeps the middle, used when there are no faces to follow.</summary>
    public const double Centred = 0.5;

    /// <summary>Width over height of the photo as shown upright, or null when its size is not known.</summary>
    public static double? UprightAspect(IndexedPhoto photo)
    {
        if (photo.Width is not > 0 || photo.Height is not > 0)
            return null;
        var turned = Orientation.Normalize(photo.Orientation) >= 5;
        return turned ? (double)photo.Height.Value / photo.Width.Value : (double)photo.Width.Value / photo.Height.Value;
    }

    /// <summary>
    /// Where to place the visible band in the part that is cut away: 0 shows the top of the photo, 1 the bottom,
    /// 0.5 the middle. <paramref name="frameAspect"/> is the banner's width over height.
    /// </summary>
    public static double Alignment(IndexedPhoto photo, double frameAspect)
    {
        if (UprightAspect(photo) is not { } aspect)
            return Centred;
        return Alignment(photo.People.Select(p => p.Box.ToUpright(photo.Orientation)).ToList(), aspect, frameAspect);
    }

    /// <summary>Boxes are on the upright photo, as fractions (0-1).</summary>
    public static double Alignment(IReadOnlyList<FaceBox> boxes, double photoAspect, double frameAspect)
    {
        // Filling the width shows this share of the photo's height; at 1 or more nothing is cut at top or bottom.
        var visible = photoAspect / frameAspect;
        var faces = boxes.Where(b => b.Area > 0).Select(b => b.Clamp()).ToList();
        if (visible >= 1 || faces.Count == 0)
            return Centred;
        var room = 1 - visible;
        var candidates = new List<double> { room / 2 };
        foreach (var face in faces)
        {
            candidates.Add(Math.Clamp(face.Y, 0, room));
            candidates.Add(Math.Clamp(face.Bottom - visible, 0, room));
            candidates.Add(Math.Clamp(face.CenterY - visible / 2, 0, room));
        }
        // Most faces with their centre in view, then most of them whole, then the faces nearest the middle of the band.
        var best = candidates
            .OrderByDescending(start => faces.Count(f => f.CenterY >= start && f.CenterY <= start + visible))
            .ThenByDescending(start => faces.Count(f => f.Y >= start && f.Bottom <= start + visible))
            .ThenBy(start => CentreOffset(faces, start, visible))
            .First();
        return Math.Clamp(best / room, 0, 1);
    }

    private static double CentreOffset(IReadOnlyList<FaceBox> faces, double start, double visible)
    {
        var inView = faces.Where(f => f.CenterY >= start && f.CenterY <= start + visible).ToList();
        return inView.Count == 0 ? double.MaxValue : Math.Abs(inView.Average(f => f.CenterY) - (start + visible / 2));
    }
}
