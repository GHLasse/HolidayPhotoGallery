using PhotoGallery.Core.Library;

namespace PhotoGallery.Core.Tests;

public class PreviewCheckTests
{
    private static byte[] Noise(int width, int height)
    {
        var bgra = new byte[width * height * 4];
        new Random(7).NextBytes(bgra);
        for (var i = 3; i < bgra.Length; i += 4)
            bgra[i] = 255;
        return bgra;
    }

    private static byte[] Jpeg(int width, int height) => TestImages.Jpeg(Noise(width, height), width, height, 90);

    // A JPEG with an EXIF block (little-endian TIFF) whose IFD1 points at the thumbnail; lengthBonus claims more bytes than there are.
    private static byte[] WithThumbnail(byte[] photo, byte[]? thumbnail, int lengthBonus = 0)
    {
        var tiff = new List<byte> { (byte)'I', (byte)'I', 42, 0 };
        void U16(int v) => tiff.AddRange([(byte)v, (byte)(v >> 8)]);
        void U32(int v) => tiff.AddRange([(byte)v, (byte)(v >> 8), (byte)(v >> 16), (byte)(v >> 24)]);
        U32(8);
        // IFD0: one entry (Orientation 1), then the offset of IFD1.
        U16(1);
        U16(0x0112); U16(3); U32(1); U16(1); U16(0);
        var ifd1 = 8 + 2 + 12 + 4;
        U32(thumbnail is null ? 0 : ifd1);
        if (thumbnail is not null)
        {
            var data = ifd1 + 2 + 2 * 12 + 4;
            U16(2);
            U16(0x0201); U16(4); U32(1); U32(data);
            U16(0x0202); U16(4); U32(1); U32(thumbnail.Length + lengthBonus);
            U32(0);
            tiff.AddRange(thumbnail);
        }
        byte[] app1 = [.. "Exif\0\0"u8, .. tiff];
        var length = app1.Length + 2;
        return [0xFF, 0xD8, 0xFF, 0xE1, (byte)(length >> 8), (byte)length, .. app1, .. photo[2..]];
    }

    private static PreviewHealth Check(byte[] bytes) => PreviewCheck.Check(new MemoryStream(bytes));

    [Fact]
    public void A_jpeg_without_a_stored_preview_is_fine()
    {
        Assert.Equal(PreviewHealth.Fine, Check(Jpeg(120, 80)));
        Assert.Equal(PreviewHealth.Fine, Check(WithThumbnail(Jpeg(120, 80), null)));
    }

    [Fact]
    public void A_preview_of_the_same_shape_is_fine() =>
        Assert.Equal(PreviewHealth.Fine, Check(WithThumbnail(Jpeg(120, 80), Jpeg(48, 32))));

    [Fact]
    public void A_preview_turned_the_other_way_is_found() =>
        Assert.Equal(PreviewHealth.Turned, Check(WithThumbnail(Jpeg(120, 80), Jpeg(32, 48))));

    [Fact]
    public void A_square_preview_is_not_called_turned() =>
        Assert.Equal(PreviewHealth.Fine, Check(WithThumbnail(Jpeg(120, 80), Jpeg(40, 40))));

    [Fact]
    public void A_cut_off_preview_is_broken()
    {
        var thumbnail = Jpeg(48, 32);
        Assert.Equal(PreviewHealth.Broken, Check(WithThumbnail(Jpeg(120, 80), thumbnail[..(thumbnail.Length / 2)])));
        Assert.Equal(PreviewHealth.Broken, Check(WithThumbnail(Jpeg(120, 80), thumbnail, lengthBonus: 500)));
    }

    [Fact]
    public void A_preview_that_is_no_picture_is_broken() =>
        Assert.Equal(PreviewHealth.Broken, Check(WithThumbnail(Jpeg(120, 80), new byte[600])));

    [Fact]
    public void Other_files_are_left_alone()
    {
        Assert.Equal(PreviewHealth.Fine, Check(new byte[100]));
        Assert.Equal(PreviewHealth.Fine, Check([]));
    }
}
