using PhotoGallery.Core.Editing;
using PhotoGallery.Core.Faces;

namespace PhotoGallery.Core.Tests;

/// <summary>
/// A test that needs the downloaded face restoration model (GFPGAN); the folder is given in
/// PHOTOGALLERY_FACE_RESTORE_MODEL (CI downloads it, see .github/workflows/build.yml). Skipped otherwise.
/// </summary>
public sealed class FaceRestoreModelFactAttribute : FactAttribute
{
    public static string? Folder => Environment.GetEnvironmentVariable("PHOTOGALLERY_FACE_RESTORE_MODEL");

    public FaceRestoreModelFactAttribute()
    {
        if (Folder is null || !FaceRestoreModel.IsInstalled(Folder))
            Skip = "The face restoration model is not downloaded (set PHOTOGALLERY_FACE_RESTORE_MODEL to its folder).";
        else if (FaceModelFactAttribute.Folder is null)
            Skip = "The face models are not downloaded (set PHOTOGALLERY_FACE_MODEL to their folder).";
    }
}

public sealed class FaceRestoreTests
{
    private static readonly (double X, double Y)[] TemplatePoints =
        [(192.98138, 239.94708), (318.90277, 240.1936), (256.63416, 314.01935), (201.26117, 371.41043), (313.08905, 371.15118)];

    [Fact]
    public void Lines_a_turned_and_shrunk_face_up_on_the_template()
    {
        // The template's points, half as large, turned 20° and moved: the alignment undoes exactly that.
        var angle = 20 * Math.PI / 180;
        var points = TemplatePoints.Select(p => (X: 0.5 * (p.X * Math.Cos(angle) - p.Y * Math.Sin(angle)) + 900,
                                                 Y: 0.5 * (p.X * Math.Sin(angle) + p.Y * Math.Cos(angle)) + 400)).ToList();
        var align = FaceRestore.Align(points);
        Assert.Equal(2, align.Scale, 3);
        for (var i = 0; i < 5; i++)
        {
            var (u, v) = align.ToSquare(points[i].X, points[i].Y);
            Assert.Equal(TemplatePoints[i].X, u, 3);
            Assert.Equal(TemplatePoints[i].Y, v, 3);
            var (x, y) = align.ToPhoto(u, v);
            Assert.Equal(points[i].X, x, 3);
            Assert.Equal(points[i].Y, y, 3);
        }
    }

    [Fact]
    public void Tiny_and_huge_faces_are_left_alone()
    {
        Assert.False(FaceRestore.IsWorthRestoring(TemplatePoints.Select(p => (p.X * 0.1, p.Y * 0.1)).ToList())); // eyes 13 px apart
        Assert.False(FaceRestore.IsWorthRestoring(TemplatePoints.Select(p => (p.X * 2, p.Y * 2)).ToList()));     // twice the square
        Assert.True(FaceRestore.IsWorthRestoring(TemplatePoints.Select(p => (p.X * 0.5, p.Y * 0.5)).ToList()));
    }

    [Fact]
    public void A_model_that_changes_nothing_leaves_the_photo_as_it_was()
    {
        const int W = 600, H = 500;
        var photo = new byte[W * H * 4];
        new Random(3).NextBytes(photo);
        var copy = (byte[])photo.Clone();
        var faces = new[] { TemplatePoints.Select(p => (p.X * 0.8 + 40, p.Y * 0.8 + 30)).ToList() };
        var count = FaceRestore.Apply(photo, W, H, faces, 100, face => face);
        Assert.Equal(1, count);
        // Only the resampling to the square and back changes it a little.
        double diff = 0;
        for (var i = 0; i < photo.Length; i++)
            diff += Math.Abs(photo[i] - copy[i]);
        Assert.True(diff / photo.Length < 40, $"mean change {diff / photo.Length:F1}");
    }

    [Fact]
    public void Only_the_face_and_its_surroundings_change_and_strength_mixes()
    {
        const int W = 800, H = 600;
        var photo = Enumerable.Repeat((byte)100, W * H * 4).ToArray();
        var faces = new[] { TemplatePoints.Select(p => (p.X * 0.5 + 100, p.Y * 0.5 + 100)).ToList() };
        // A "model" that paints everything white.
        FaceRestore.Apply(photo, W, H, faces, 50, face => Enumerable.Repeat(1f, face.Length).ToArray());
        var centre = ((int)(100 + 128) * W + (100 + 128)) * 4;
        Assert.InRange(photo[centre], 175, 180);  // halfway to white
        Assert.Equal(100, photo[(550 * W + 700) * 4]); // far away
        Assert.Equal(100, photo[(101 * W + 101) * 4]); // the square's corner fades out
    }

    [FaceRestoreModelFact]
    public void Restores_real_faces_after_scaling_up()
    {
        var image = TestImages.Decode(Path.Combine(FaceModelFactAttribute.Folder!, "two_people.jpg"))!.Value;
        // The photo made small and soft, as an old photo to be scaled up would be, then 3× larger again.
        var (w, h) = (image.Width / 3, image.Height / 3);
        var small = ImageMath.Resize(image.Pixels, image.Width, image.Height, w, h);
        var big = ImageMath.Resize(small, w, h, image.Width, image.Height);

        using var analyzer = FaceAnalyzer.Load(FaceModelFactAttribute.Folder!);
        var faces = analyzer.Analyze(big, image.Width, image.Height)
                            .Select(f => (IReadOnlyList<(double X, double Y)>)f.Points.Select(p => (p.X * image.Width, p.Y * image.Height)).ToList())
                            .ToList();
        Assert.Equal(2, faces.Count);

        using var restorer = FaceRestorer.Load(FaceRestoreModel.ModelPath(FaceRestoreModelFactAttribute.Folder!), processorOnly: true);
        var restored = (byte[])big.Clone();
        Assert.Equal(2, FaceRestore.Apply(restored, image.Width, image.Height, faces, 100, restorer.Restore));

        // The restored faces are much sharper (about as detailed as the sharp original), in the same colours and place.
        foreach (var points in faces)
        {
            var align = FaceRestore.Align(points);
            var (cx, cy) = align.ToPhoto(256, 300);
            var r = (int)(120 / align.Scale);
            var (meanSoft, meanFixed) = (0.0, 0.0);
            var (detailSoft, detailFixed, detailSharp) = (0.0, 0.0, 0.0);
            for (var y = (int)cy - r; y < cy + r; y++)
            {
                for (var x = (int)cx - r; x < cx + r; x++)
                {
                    var i = (y * image.Width + x) * 4 + 1;
                    meanSoft += big[i];
                    meanFixed += restored[i];
                    detailSoft += Math.Abs(big[i] - big[i + 4]);
                    detailFixed += Math.Abs(restored[i] - restored[i + 4]);
                    detailSharp += Math.Abs(image.Pixels[i] - image.Pixels[i + 4]);
                }
            }
            var pixels = 4.0 * r * r;
            Assert.True(detailFixed > detailSoft * 1.5, $"detail {detailFixed:F0} vs soft {detailSoft:F0}");
            Assert.InRange(detailFixed, detailSharp * 0.6, detailSharp * 1.6);
            Assert.InRange(meanFixed / pixels, meanSoft / pixels - 6, meanSoft / pixels + 6);
        }
    }
}
