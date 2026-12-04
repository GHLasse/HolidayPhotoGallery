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

    [Fact]
    public void The_photos_fine_skin_texture_stays_on_the_restored_face()
    {
        const int W = 800, H = 600;
        var random = new Random(5);
        var photo = new byte[W * H * 4];
        for (var i = 0; i < photo.Length; i += 4)
            photo[i] = photo[i + 1] = photo[i + 2] = (byte)(100 + random.Next(-25, 26)); // pores: pixel-fine grain
        var original = (byte[])photo.Clone();
        var face = TemplatePoints.Select(p => (p.X * 0.5 + 100, p.Y * 0.5 + 100)).ToList();
        // A "model" that paints the face a smooth, lighter grey, as the face models paint skin.
        FaceRestore.Apply(photo, W, H, [face], 100, f => Enumerable.Repeat(0f, f.Length).ToArray());

        // On the cheek the tone is the model's, the fine grain the photo's.
        double mean = 0, grain = 0, grainBefore = 0;
        var n = 0;
        for (var y = 255; y < 275; y++)
        {
            for (var x = 215; x < 255; x++, n++)
            {
                var i = (y * W + x) * 4;
                mean += photo[i];
                grain += Math.Abs(photo[i] - photo[i + 4]);
                grainBefore += Math.Abs(original[i] - original[i + 4]);
            }
        }
        Assert.InRange(mean / n, 122, 133);
        Assert.True(grain > grainBefore * 0.6, $"grain {grain / n:F1} vs {grainBefore / n:F1} before");
    }

    [Fact]
    public void Hair_eyes_and_turned_faces_stay_mostly_as_upscaled()
    {
        const int W = 800, H = 600;
        var face = TemplatePoints.Select(p => (p.X * 0.5 + 100, p.Y * 0.5 + 100)).ToList();
        byte At(byte[] photo, double u, double v) => photo[((int)(100 + v * 0.5) * W + (int)(100 + u * 0.5)) * 4];
        var photo = Enumerable.Repeat((byte)100, W * H * 4).ToArray();
        FaceRestore.Apply(photo, W, H, [face], 100, f => Enumerable.Repeat(1f, f.Length).ToArray());
        Assert.InRange(At(photo, 256, 330), 250, 255);           // cheek: the model's face
        Assert.InRange(At(photo, 256, 40), 100, 105);            // forehead hair at the top of the square: as it was
        Assert.InRange(At(photo, 193, 240), 120, 160);           // the eye: mostly as it was

        // The same face turned so that the nose sits near one eye: left alone.
        var turned = face.ToList();
        turned[2] = (turned[1].Item1 - 10, turned[2].Item2);
        Assert.True(FaceRestore.Turn(turned) > 0.3);
        Assert.Equal(0f, FaceRestore.TurnAllowance(turned));
        Assert.Equal(1f, FaceRestore.TurnAllowance(face));
        var still = Enumerable.Repeat((byte)100, W * H * 4).ToArray();
        Assert.Equal(0, FaceRestore.Apply(still, W, H, [turned], 100, f => Enumerable.Repeat(1f, f.Length).ToArray()));
        Assert.All(still, b => Assert.Equal(100, b));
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

public sealed class FaceRestoreIdentityTests
{
    // The sample portrait made small, then 3× (or more) larger again, as an old photo to be scaled up would be.
    private static (byte[] Soft, int Width, int Height) Soft(int by)
    {
        var image = TestImages.Decode(Path.Combine(FaceModelFactAttribute.Folder!, "two_people.jpg"))!.Value;
        var (w, h) = (image.Width / by, image.Height / by);
        var small = ImageMath.Resize(image.Pixels, image.Width, image.Height, w, h);
        return (ImageMath.Resize(small, w, h, image.Width, image.Height), image.Width, image.Height);
    }

    [Theory]
    [InlineData(FaceRestoreKind.Gfpgan)]
    [InlineData(FaceRestoreKind.RestoreFormer)]
    public void Restores_faces_as_much_as_they_still_look_like_the_person(FaceRestoreKind kind)
    {
        var folder = FaceRestoreModelFactAttribute.Folder;
        if (folder is null || FaceModelFactAttribute.Folder is null || !FaceRestoreModel.IsInstalled(folder, kind))
            return; // the models are not downloaded here
        using var analyzer = FaceAnalyzer.Load(FaceModelFactAttribute.Folder);
        // Obama and Biden on photos of their own, as People would know them.
        var named = new List<(string, float[])>();
        foreach (var (file, name) in new[] { ("obama.jpg", "Obama"), ("obama2.jpg", "Obama"), ("biden.jpg", "Biden") })
        {
            var photo = TestImages.Decode(Path.Combine(FaceModelFactAttribute.Folder, file))!.Value;
            named.AddRange(analyzer.Analyze(photo.Pixels, photo.Width, photo.Height).Select(f => (name, f.Embedding)));
        }
        using var restorer = FaceRestorer.Load(FaceRestoreModel.ModelPath(folder, kind), processorOnly: true);
        foreach (var by in new[] { 3, 8 })
        {
            var (soft, width, height) = Soft(by);
            var faces = analyzer.Analyze(soft, width, height)
                                .Select(f => (IReadOnlyList<(double X, double Y)>)f.Points.Select(p => (p.X * width, p.Y * height)).ToList()).ToList();
            var mixes = new List<(float Mix, int References, double Before, double After)>();
            FaceRestore.Apply(soft, width, height, faces, (points, preview) =>
            {
                float[] Describe(FaceRestore.FacePatch p) => analyzer.Describe(p.Pixels, p.Width, p.Height, p.Points);
                var before = Describe(preview(0));
                var references = IdentityCheck.ReferencesFor(before, named);
                var mix = IdentityCheck.Choose(before, m => Describe(preview(m)), references);
                mixes.Add((mix, references.Count, IdentityCheck.Likeness(before, references),
                           mix > 0 ? IdentityCheck.Likeness(Describe(preview(mix)), references) : 0));
                return mix;
            }, restorer.Restore);
            Assert.Equal(2, mixes.Count);
            foreach (var (mix, references, before, after) in mixes)
            {
                Assert.True(references > 0, "each face is matched to its person");
                // Only a slightly blurred face is restored for sure; a very blurry one may be left (mostly) alone.
                if (by == 3)
                    Assert.InRange(mix, 0.6f, 0.9f);
                if (mix > 0)
                    Assert.True(after >= before - IdentityCheck.AllowedLoss, $"{kind} /{by}: {before:F2} -> {after:F2} at {mix}");
            }
        }
    }
}

public sealed class IdentityCheckTests
{
    private static float[] Unit(params float[] v)
    {
        var length = MathF.Sqrt(v.Sum(x => x * x));
        return v.Select(x => x / length).ToArray();
    }

    // A face that turns away from `from` towards `to` the more of the restored face is used.
    private static Func<float, float[]> Drifting(float[] from, float[] to, float rate) =>
        mix => Unit(from.Zip(to, (a, b) => a + (b - a) * mix * rate).ToArray());

    [Fact]
    public void Uses_the_most_when_the_face_keeps_looking_like_the_person()
    {
        var person = Unit(1, 0, 0);
        var references = new[] { Unit(1, 0.1f, 0), Unit(1, 0, 0.1f) };
        Assert.Equal(0.9f, IdentityCheck.Choose(person, _ => person, references));
        Assert.Equal(0.9f, IdentityCheck.Choose(person, _ => person, []));
    }

    [Fact]
    public void Uses_less_when_the_face_drifts_and_nothing_when_it_becomes_someone_else()
    {
        var person = Unit(1, 0, 0);
        var stranger = Unit(0, 1, 0);
        var references = new[] { Unit(1, 0.1f, 0), Unit(1, 0, 0.1f) };
        var some = IdentityCheck.Choose(person, Drifting(person, stranger, 0.35f), references);
        Assert.InRange(some, 0.3f, 0.75f);
        Assert.Equal(0f, IdentityCheck.Choose(person, Drifting(person, stranger, 3f), references));
        Assert.Equal(0f, IdentityCheck.Choose(person, Drifting(person, stranger, 3f), []));
    }

    [Fact]
    public void A_face_that_looks_more_like_the_person_is_used_fully()
    {
        var blurry = Unit(1, 0.6f, 0);  // the upscaled face, only somewhat like the person
        var person = Unit(1, 0, 0);
        var references = new[] { person, Unit(1, 0.05f, 0) };
        // Without other photos it would count as drifting; with them, it is closer to the person.
        Assert.Equal(0.9f, IdentityCheck.Choose(blurry, Drifting(blurry, person, 1f), references));
    }

    [Fact]
    public void Finds_the_named_person_a_face_belongs_to()
    {
        var named = new List<(string, float[])>
        {
            ("Anna", Unit(1, 0, 0)), ("Anna", Unit(1, 0.1f, 0)), ("Ben", Unit(0, 1, 0)), ("Ben", Unit(0.1f, 1, 0)),
        };
        Assert.Equal(2, IdentityCheck.ReferencesFor(Unit(1, 0.05f, 0), named).Count);
        Assert.Empty(IdentityCheck.ReferencesFor(Unit(0, 0, 1), named));
    }
}
