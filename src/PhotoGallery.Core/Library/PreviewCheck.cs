using PhotoGallery.Core.Metadata;

namespace PhotoGallery.Core.Library;

/// <summary>What is wrong with the thumbnail other programs show for a photo, if anything.</summary>
public enum PreviewHealth
{
    /// <summary>Fine, or there is no small preview stored in the file (Windows then makes its own).</summary>
    Fine = 0,

    /// <summary>The small preview stored in the JPEG's EXIF data is cut off or isn't a picture.</summary>
    Broken = 1,

    /// <summary>
    /// The stored preview is turned the other way than the photo (landscape for a portrait photo or the other way
    /// round): another program turned the pixels and left the old preview in.
    /// </summary>
    Turned = 2,

    /// <summary>Windows gives only the file-type icon instead of a thumbnail (seen in the grid, not in the file).</summary>
    NoWindowsThumbnail = 3,
}

/// <summary>
/// Looks at the small preview (thumbnail) a JPEG carries in its EXIF data, which Explorer and other programs show
/// instead of decoding the photo. Only reads the start of the file, up to the picture data.
/// </summary>
public static class PreviewCheck
{
    public static PreviewHealth Check(string path)
    {
        if (Path.GetExtension(path).ToLowerInvariant() is not (".jpg" or ".jpeg" or ".jpe"))
            return PreviewHealth.Fine;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16);
        return Check(stream);
    }

    public static PreviewHealth Check(Stream stream)
    {
        byte[]? exif = null;
        (int Width, int Height)? size = null;
        var reader = new BinaryReader(stream);
        try
        {
            if (reader.ReadByte() != 0xFF || reader.ReadByte() != 0xD8)
                return PreviewHealth.Fine; // not a JPEG: the file check tells about that
            while (true)
            {
                if (reader.ReadByte() != 0xFF)
                    return Result(exif, size);
                var marker = reader.ReadByte();
                while (marker == 0xFF)
                    marker = reader.ReadByte();
                if (marker is 0xD8 or 0x01 or >= 0xD0 and <= 0xD7)
                    continue; // no length
                if (marker is 0xDA or 0xD9)
                    return Result(exif, size); // the picture data starts: the details are all read
                var length = reader.ReadByte() << 8 | reader.ReadByte();
                if (length < 2)
                    return Result(exif, size);
                var body = reader.ReadBytes(length - 2);
                if (body.Length < length - 2)
                    return Result(exif, size);
                if (marker == 0xE1 && exif is null && body.Length > 6 && body.AsSpan(0, 6).SequenceEqual("Exif\0\0"u8))
                    exif = body[6..];
                else if (IsFrame(marker) && body.Length >= 5)
                    size = (body[3] << 8 | body[4], body[1] << 8 | body[2]);
            }
        }
        catch (EndOfStreamException)
        {
            return Result(exif, size);
        }
    }

    // SOF0-SOF15, without DHT (C4), JPG (C8) and DAC (CC).
    private static bool IsFrame(byte marker) => marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC);

    private static PreviewHealth Result(byte[]? exif, (int Width, int Height)? size)
    {
        if (exif is null || Thumbnail(exif) is not { } found)
            return PreviewHealth.Fine;
        var (offset, length) = found;
        if (length <= 0 || offset < 8 || offset > exif.Length || length > exif.Length - offset)
            return PreviewHealth.Broken; // cut off: it points past the end of the EXIF data
        var thumbnail = new MemoryStream(exif, (int)offset, (int)length, writable: false);
        if (!FileCheck.PictureIsWhole(FileCheck.Check(thumbnail, ".jpg")))
            return PreviewHealth.Broken;
        thumbnail.Position = 0;
        var small = FrameSize(thumbnail);
        if (small is null)
            return PreviewHealth.Broken;
        // The preview is stored the way the photo's pixels are, before turning them upright, so both are compared as stored.
        return size is { } photo && Orientation.PreviewLooksTurned(small.Value.Width, small.Value.Height, photo.Width, photo.Height, 1)
            ? PreviewHealth.Turned
            : PreviewHealth.Fine;
    }

    // Where the JPEG thumbnail sits in the EXIF (TIFF) data: IFD1's JPEGInterchangeFormat and its length.
    private static (long Offset, long Length)? Thumbnail(byte[] tiff)
    {
        if (tiff.Length < 8)
            return null;
        var little = tiff[0] == 'I' && tiff[1] == 'I';
        if (!little && !(tiff[0] == 'M' && tiff[1] == 'M'))
            return null;
        uint U32(long at) => at < 0 || at + 4 > tiff.Length ? 0 : little
            ? (uint)(tiff[at] | tiff[at + 1] << 8 | tiff[at + 2] << 16 | tiff[at + 3] << 24)
            : (uint)(tiff[at] << 24 | tiff[at + 1] << 16 | tiff[at + 2] << 8 | tiff[at + 3]);
        int U16(long at) => at < 0 || at + 2 > tiff.Length ? 0 : little ? tiff[at] | tiff[at + 1] << 8 : tiff[at] << 8 | tiff[at + 1];

        long ifd0 = U32(4);
        if (ifd0 < 8 || ifd0 + 2 > tiff.Length)
            return null;
        var count0 = U16(ifd0);
        long ifd1 = U32(ifd0 + 2 + 12L * count0);
        if (ifd1 < 8 || ifd1 + 2 > tiff.Length || ifd1 == ifd0)
            return null;
        var count1 = U16(ifd1);
        long? offset = null, length = null;
        for (var i = 0; i < count1; i++)
        {
            var entry = ifd1 + 2 + 12L * i;
            if (entry + 12 > tiff.Length)
                break;
            var tag = U16(entry);
            // A LONG value; a SHORT one (allowed by the standard) sits in the first two bytes.
            long value = U16(entry + 2) == 3 ? U16(entry + 8) : U32(entry + 8);
            if (tag == 0x0201)
                offset = value;
            else if (tag == 0x0202)
                length = value;
        }
        return offset is { } o && length is { } l ? (o, l) : null;
    }

    private static (int Width, int Height)? FrameSize(Stream jpeg)
    {
        var reader = new BinaryReader(jpeg);
        try
        {
            if (reader.ReadByte() != 0xFF || reader.ReadByte() != 0xD8)
                return null;
            while (true)
            {
                if (reader.ReadByte() != 0xFF)
                    return null;
                var marker = reader.ReadByte();
                while (marker == 0xFF)
                    marker = reader.ReadByte();
                if (marker is 0xDA or 0xD9)
                    return null;
                var length = reader.ReadByte() << 8 | reader.ReadByte();
                if (length < 2)
                    return null;
                var body = reader.ReadBytes(length - 2);
                if (IsFrame(marker) && body.Length >= 5)
                    return (body[3] << 8 | body[4], body[1] << 8 | body[2]);
            }
        }
        catch (EndOfStreamException)
        {
            return null;
        }
    }
}
