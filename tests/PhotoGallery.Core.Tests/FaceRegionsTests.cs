using PhotoGallery.Core.ExifTool;
using PhotoGallery.Core.Faces;
using PhotoGallery.Core.Metadata;

namespace PhotoGallery.Core.Tests;

public sealed class FaceRegionsTests : IAsyncLifetime
{
    private ExifToolProcess? _exifTool;
    private readonly TempFolder _temp = new();

    private PhotoMetadataService Service => new(_exifTool!);

    public Task InitializeAsync()
    {
        _exifTool = ExifToolProcess.TryStart();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        if (_exifTool is not null)
            await _exifTool.DisposeAsync();
        _temp.Dispose();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public void Turning_a_box_upright_and_back_gives_the_same_box(int orientation)
    {
        var box = new FaceBox(0.1, 0.2, 0.3, 0.15);
        AssertClose(box, box.ToUpright(orientation).FromUpright(orientation));
    }

    [Fact]
    public void A_face_at_the_top_left_of_the_stored_pixels_is_top_right_when_turned_clockwise()
    {
        // Orientation 6: the camera was held so the photo has to be turned 90° clockwise to stand upright.
        AssertClose(new FaceBox(0.8, 0, 0.2, 0.1), new FaceBox(0, 0, 0.1, 0.2).ToUpright(6));
        AssertClose(new FaceBox(0, 0.9, 0.2, 0.1), new FaceBox(0, 0, 0.1, 0.2).ToUpright(8));
    }

    [Fact]
    public void Cropping_moves_faces_and_drops_the_ones_mostly_cut_off()
    {
        var crop = new FaceBox(0.5, 0, 0.5, 1);
        AssertClose(new FaceBox(0.2, 0.1, 0.2, 0.1), new FaceBox(0.6, 0.1, 0.1, 0.1).AfterCrop(crop)!.Value);
        Assert.Null(new FaceBox(0.4, 0.1, 0.15, 0.1).AfterCrop(crop));
    }

    [Theory]
    [InlineData("a,b", "a|,b")]
    [InlineData("x=[1]{2}|", "x|=|[1|]|{2|}||")]
    [InlineData(" lead", "| lead")]
    public void Escapes_values_for_exiftool(string value, string expected) => Assert.Equal(expected, FaceRegions.Escape(value));

    [Theory]
    [InlineData("0.25, 0.5, 0.1, 0.2")]
    [InlineData("0,25, 0,5, 0,1, 0,2")]
    public void Reads_rectangles_with_decimal_points_or_commas(string rectangle)
    {
        var box = FaceRegions.ParseRectangle(rectangle)!.Value;
        Assert.Equal([0.25, 0.5, 0.1, 0.2], new[] { box.X, box.Y, box.Width, box.Height }.Select(v => Math.Round(v, 6)));
    }

    [Fact]
    public void A_loose_box_around_a_face_is_that_persons_face()
    {
        // Windows Live Photo Gallery draws its boxes with room for hair and chin.
        var face = new FaceBox(0.42, 0.32, 0.08, 0.1);
        PersonTag[] people = [new("Oma", new FaceBox(0.38, 0.26, 0.17, 0.2)), new("Opa", new FaceBox(0.7, 0.3, 0.1, 0.1))];

        Assert.Equal("Oma", FaceLinks.PersonFor(face, people));
        Assert.Equal(["Opa", "Oma"], FaceLinks.Name(people, face, "Oma").Select(p => p.Name));
        Assert.Null(FaceLinks.PersonFor(face, [new("Group", new FaceBox(0.1, 0.1, 0.8, 0.8))]));
    }

    [Fact]
    public void A_tighter_or_shifted_box_centred_on_a_face_is_that_persons_face()
    {
        // Lasse, 2026-12-08: a phone's tight box (eyes to mouth) did not claim the face, so it was listed twice.
        var face = new FaceBox(0.40, 0.30, 0.12, 0.15);
        Assert.Equal("Anna", FaceLinks.PersonFor(face, [new("Anna", new FaceBox(0.43, 0.34, 0.06, 0.07))]));
        // A very loose box with room for hair and shoulders.
        Assert.Equal("Anna", FaceLinks.PersonFor(face, [new("Anna", new FaceBox(0.32, 0.15, 0.30, 0.38))]));
        // The face next to it is someone else.
        Assert.Null(FaceLinks.PersonFor(face, [new("Ben", new FaceBox(0.53, 0.30, 0.12, 0.15))]));
        Assert.Null(FaceLinks.PersonFor(new FaceBox(0.45, 0.45, 0.3, 0.3), [new("Everyone", new FaceBox(0, 0, 1, 1))]));
    }

    [Fact]
    public void Knows_when_two_boxes_frame_the_same_face()
    {
        var face = new FaceBox(0.40, 0.30, 0.12, 0.15);
        Assert.True(FaceDuplicates.SameFace(face, new FaceBox(0.43, 0.34, 0.06, 0.07)));
        Assert.True(FaceDuplicates.SameFace(face, new FaceBox(0.37, 0.24, 0.18, 0.22)));
        Assert.False(FaceDuplicates.SameFace(face, new FaceBox(0.51, 0.30, 0.12, 0.15)));
        Assert.False(FaceDuplicates.SameFace(face, new FaceBox(0.40, 0.46, 0.12, 0.15)));
    }

    [ExifToolTheory]
    [InlineData(".jpg")]
    [InlineData(".heic")]
    [InlineData(".png")]
    [InlineData(".tiff")]
    public async Task Writes_and_reads_back_people(string extension)
    {
        var path = _temp.CopySample(extension);
        PersonTag[] people = [new("Anna Müller", new FaceBox(0.1, 0.2, 0.15, 0.2)), new("Smith, John", new FaceBox(0.6, 0.25, 0.1, 0.12))];

        await Service.WriteAsync(path, new MetadataChanges { People = people });

        var m = await Service.ReadAsync(path);
        Assert.Equal(people.Select(p => p.Name), m.People.Select(p => p.Name));
        for (var i = 0; i < people.Length; i++)
            AssertClose(people[i].Box, m.People[i].Box);
        Assert.Empty(m.OtherRegions);
        Assert.Contains("Smith, John", await Raw(path, "-XMP-MP:RegionPersonDisplayName"));
    }

    [ExifToolFact]
    public async Task Keeps_other_programs_regions_and_replaces_an_unnamed_face_that_gets_a_name()
    {
        var path = _temp.CopySample(".jpg");
        await _exifTool!.RunAsync(["-overwrite_original",
            "-XMP-mwg-rs:RegionInfo={RegionList=[{Area={X=0.5,Y=0.5,W=0.2,H=0.2,Unit=normalized},Type=Focus}," +
            "{Area={X=0.2,Y=0.2,W=0.1,H=0.1,Unit=normalized},Type=Face},{Area={X=0.8,Y=0.8,W=0.1,H=0.1,Unit=normalized},Type=Face}]}", path]);
        var before = await Service.ReadAsync(path);
        Assert.Empty(before.People);
        Assert.Equal(3, before.OtherRegions.Count);

        await Service.WriteAsync(path, new MetadataChanges { People = [new("Anna", new FaceBox(0.15, 0.15, 0.1, 0.1))] });

        var after = await Service.ReadAsync(path);
        Assert.Equal("Anna", Assert.Single(after.People).Name);
        Assert.Equal(2, after.OtherRegions.Count);
        Assert.Contains(after.OtherRegions, r => r.Value.Contains("Type=Focus"));
        Assert.Contains(after.OtherRegions, r => r.UnnamedFace is { X: > 0.7 });
    }

    [ExifToolFact]
    public async Task Reads_people_tagged_in_windows_live_photo_gallery_on_a_turned_photo()
    {
        var path = _temp.CopySample(".jpg");
        // Windows' rectangle is measured on the upright photo: here the top right corner of a photo turned clockwise.
        await _exifTool!.RunAsync(["-overwrite_original", "-IFD0:Orientation#=6",
            "-XMP-MP:RegionInfoMP={Regions=[{PersonDisplayName=Oma,Rectangle=0.8|, 0|, 0.2|, 0.1},{PersonDisplayName=Opa}]}", path]);

        var m = await Service.ReadAsync(path);
        Assert.Equal(["Oma", "Opa"], m.People.Select(p => p.Name));
        AssertClose(new FaceBox(0, 0, 0.1, 0.2), m.People[0].Box);
        AssertClose(new FaceBox(0, 0, 1, 1), m.People[1].Box);
    }

    [ExifToolFact]
    public async Task A_person_tagged_without_a_face_has_no_windows_rectangle()
    {
        var path = _temp.CopySample(".jpg");

        await Service.WriteAsync(path, new MetadataChanges { People = [new("Ben", new FaceBox(0, 0, 1, 1))] });

        var m = await Service.ReadAsync(path);
        AssertClose(new FaceBox(0, 0, 1, 1), Assert.Single(m.People).Box);
        Assert.Contains("Ben", await Raw(path, "-XMP-MP:RegionPersonDisplayName"));
        Assert.DoesNotContain("0", await Raw(path, "-XMP-MP:RegionRectangle"));
    }

    [ExifToolFact]
    public async Task Rotating_keeps_the_people_on_their_faces()
    {
        var path = _temp.CopySample(".jpg");
        await Service.WriteAsync(path, new MetadataChanges { People = [new("Anna", new FaceBox(0, 0, 0.1, 0.2))] });

        await Service.WriteAsync(path, new MetadataChanges { Orientation = 6 });

        var m = await Service.ReadAsync(path);
        AssertClose(new FaceBox(0, 0, 0.1, 0.2), Assert.Single(m.People).Box);
        // Windows' copy now describes the turned photo.
        Assert.Contains("0.8, 0, 0.2, 0.1", await Raw(path, "-XMP-MP:RegionRectangle"));
    }

    [ExifToolFact]
    public async Task Removing_everyone_clears_the_people_tags()
    {
        var path = _temp.CopySample(".jpg");
        await Service.WriteAsync(path, new MetadataChanges { People = [new("Anna", new FaceBox(0, 0, 0.1, 0.2))] });

        await Service.WriteAsync(path, new MetadataChanges { People = [] });

        Assert.Empty((await Service.ReadAsync(path)).People);
        Assert.DoesNotContain("Anna", await Raw(path, "-XMP:all"));
    }

    private async Task<string> Raw(string path, string tag) => (await _exifTool!.RunAsync(["-s3", "-n", tag, path])).Output;

    private static void AssertClose(FaceBox expected, FaceBox actual)
    {
        Assert.Equal(expected.X, actual.X, 4);
        Assert.Equal(expected.Y, actual.Y, 4);
        Assert.Equal(expected.Width, actual.Width, 4);
        Assert.Equal(expected.Height, actual.Height, 4);
    }
}
