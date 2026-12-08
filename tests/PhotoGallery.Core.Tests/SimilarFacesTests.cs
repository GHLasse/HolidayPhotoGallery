using PhotoGallery.Core.Faces;
using PhotoGallery.Core.Library;

namespace PhotoGallery.Core.Tests;

public class SimilarFacesTests
{
    private static FoundFace Face(long id, float x, float y, string? person = null, bool ignored = false)
    {
        var length = MathF.Sqrt(x * x + y * y);
        return new FoundFace(id, $"photo{id}.jpg", new FaceBox(0, 0, 0.1, 0.1), 0.9f, [x / length, y / length],
                             person, [], ignored, null);
    }

    [Fact]
    public void Unnamed_leaves_out_the_face_named_and_hidden_faces_and_sorts_most_alike_first()
    {
        var dummy = Face(1, 1, 0);
        var faces = new[]
        {
            dummy,
            Face(2, 1, 0.5f),              // alike
            Face(3, 1, 0.1f),              // most alike
            Face(4, 1, 0, person: "Anna"), // named from the dialog: no longer offered
            Face(5, 1, 0, ignored: true),  // already hidden
            Face(6, 0, 1),                 // not alike
        };

        var similar = SimilarFaces.Unnamed(faces, dummy, 0.35);

        Assert.Equal([3L, 2L], similar.Select(f => f.Id));
    }

    [Fact]
    public void ToHide_skips_faces_left_out_and_faces_named_in_the_dialog()
    {
        var a = Face(1, 1, 0);
        var b = Face(2, 1, 0);
        var c = Face(3, 1, 0);

        var hide = SimilarFaces.ToHide([(a, true), (b, false), (c, true)], new HashSet<long> { 3 });

        Assert.Equal([1L], hide.Select(f => f.Id));
    }
}
