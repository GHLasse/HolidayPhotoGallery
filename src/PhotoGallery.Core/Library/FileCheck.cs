using System.Buffers.Binary;

namespace PhotoGallery.Core.Library;

/// <summary>What a look at a photo file's structure found.</summary>
public enum FileHealth
{
    /// <summary>The file is complete as far as its structure shows (or its format isn't checked).</summary>
    Whole = 0,

    /// <summary>The file ends early: the end of the picture is lost (the viewer shows it grey).</summary>
    CutOff = 1,

    /// <summary>The file doesn't start like a picture at all, e.g. it was overwritten with zeros.</summary>
    Unreadable = 2,

    /// <summary>
    /// The picture data is damaged partway (a JPEG whose blocks don't add up): from there on the decoder lost
    /// step, which shows as wrong colours or blocks shifted sideways.
    /// </summary>
    Garbled = 3,

    /// <summary>
    /// The picture is fine, but its name claims another format (a JPEG called .png). Windows shows it anyway,
    /// but ExifTool goes by the name and refuses to save details into it.
    /// </summary>
    Misnamed = 4,

    /// <summary>
    /// The picture is fine, but the XMP details stored in it (tags, rating, people…) are broken, e.g. cut off by an
    /// interrupted save: ExifTool reads none of them and refuses to save details (see <see cref="Metadata.XmpMend"/>).
    /// </summary>
    BrokenDetails = 5,
}

/// <summary>
/// A quick check of a photo file's structure, without decoding the picture: JPEG data must reach its end
/// marker, PNG its last chunk, and WebP, HEIC and AVIF their stated sizes. A JPEG's picture data is read
/// too (<see cref="JpegScan"/>), which finds most flipped bits inside it; some only show in the picture.
/// </summary>
public static class FileCheck
{
    /// <summary>
    /// Raised when the check learns to find more: files checked at a lower level are checked again (2: JPEG
    /// picture data, 3: names claiming the wrong format, 4: broken or turned thumbnails, see <see cref="PreviewCheck"/>,
    /// 5: broken XMP details in JPEGs).
    /// </summary>
    public const int Level = 5;

    /// <summary>Whether the picture itself is complete: nothing is wrong, or only the details stored beside it.</summary>
    public static bool PictureIsWhole(FileHealth health) => health is FileHealth.Whole or FileHealth.BrokenDetails;

    public static FileHealth Check(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16, FileOptions.SequentialScan);
        return Check(stream, Path.GetExtension(path).ToLowerInvariant());
    }

    public static FileHealth Check(Stream stream, string extension)
    {
        // A misnamed file is checked as what it really is; damage, if any, matters more than the name.
        var real = RealExtension(stream);
        var misnamed = real is not null && Family(real) != Family(extension);
        if (misnamed)
            extension = real!;
        stream.Position = 0;
        var health = CheckStructure(stream, extension, out var brokenDetails);
        if (health == FileHealth.Whole && extension is ".jpg" or ".jpeg" or ".jpe")
        {
            stream.Position = 0;
            if (JpegScan.Check(stream) is { Damaged: true })
                health = FileHealth.Garbled;
        }
        // Damage to the picture matters most, then a wrong name (which must be fixed before details can be saved).
        return health != FileHealth.Whole ? health
            : misnamed ? FileHealth.Misnamed
            : brokenDetails ? FileHealth.BrokenDetails
            : health;
    }

    /// <summary>Whether the file's name claims another format than its first bytes, damaged or not.</summary>
    public static bool IsMisnamed(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return RealExtension(stream) is { } real && Family(real) != Family(Path.GetExtension(path));
    }

    /// <summary>
    /// The extension the file's first bytes call for (".jpg", ".png", ".gif", ".webp", ".tif" or ".heic"),
    /// or null when they match none of these.
    /// </summary>
    public static string? RealExtension(Stream stream)
    {
        Span<byte> h = stackalloc byte[12];
        stream.Position = 0;
        var read = stream.ReadAtLeast(h, h.Length, throwOnEndOfStream: false);
        h = h[..read];
        if (h is [0xFF, 0xD8, 0xFF, ..])
            return ".jpg";
        if (h is [0x89, (byte)'P', (byte)'N', (byte)'G', ..])
            return ".png";
        if (h is [(byte)'G', (byte)'I', (byte)'F', (byte)'8', ..])
            return ".gif";
        if (h is [(byte)'R', (byte)'I', (byte)'F', (byte)'F', _, _, _, _, (byte)'W', (byte)'E', (byte)'B', (byte)'P'])
            return ".webp";
        if (h is [(byte)'I', (byte)'I', 0x2A, 0x00, ..] or [(byte)'M', (byte)'M', 0x00, 0x2A, ..])
            return ".tif";
        if (h is [_, _, _, _, (byte)'f', (byte)'t', (byte)'y', (byte)'p', ..])
            return ".heic";
        return null;
    }

    // Names that mean the same format. HEIC, HEIF and AVIF share a container and are not told apart here.
    private static string Family(string extension) => extension.ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" or ".jpe" => ".jpg",
        ".tif" or ".tiff" => ".tif",
        ".heic" or ".heif" or ".avif" => ".heic",
        var other => other,
    };

    /// <summary>The name a misnamed photo should have: its own name with the right extension, in the same case.</summary>
    public static string? CorrectName(string path)
    {
        string? real;
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            real = RealExtension(stream);
        var extension = Path.GetExtension(path);
        if (real is null || Family(real) == Family(extension))
            return null;
        if (extension.Length > 1 && extension.All(c => !char.IsLetter(c) || char.IsUpper(c)))
            real = real.ToUpperInvariant();
        return Path.GetFileNameWithoutExtension(path) + real;
    }

    private static FileHealth CheckStructure(Stream stream, string extension, out bool brokenDetails)
    {
        brokenDetails = false;
        var head = new byte[Math.Min(4096, stream.Length)];
        stream.ReadExactly(head);
        if (head.Length == 0 || head.All(b => b == 0) || head.All(b => b == 0xFF))
            return FileHealth.Unreadable;
        stream.Position = 0;
        return extension switch
        {
            ".jpg" or ".jpeg" or ".jpe" => CheckJpeg(stream, out brokenDetails),
            ".png" => CheckPng(stream),
            ".webp" => CheckRiff(head, stream.Length),
            ".heic" or ".heif" or ".avif" => CheckBoxes(stream),
            _ => FileHealth.Whole,
        };
    }

    // Segments up to the picture data, then the data itself until the end marker (FF D9). Inside the data,
    // FF is followed by 00 (an escaped byte) or a restart marker; other markers end it.
    private static FileHealth CheckJpeg(Stream s, out bool brokenXmp)
    {
        brokenXmp = false;
        if (s.ReadByte() != 0xFF || s.ReadByte() != 0xD8)
            return FileHealth.Unreadable;
        while (true)
        {
            var b = s.ReadByte();
            if (b < 0)
                return FileHealth.CutOff;
            if (b != 0xFF)
                continue; // tolerate stray bytes between segments, as decoders do
            int marker;
            do
                marker = s.ReadByte();
            while (marker == 0xFF);
            if (marker < 0)
                return FileHealth.CutOff;
            if (marker == 0xD9)
                return FileHealth.Whole;
            if (marker is 0x01 or (>= 0xD0 and <= 0xD7))
                continue;
            var hi = s.ReadByte();
            var lo = s.ReadByte();
            if (lo < 0)
                return FileHealth.CutOff;
            var length = (hi << 8) | lo;
            if (length < 2)
                return FileHealth.Unreadable;
            if (s.Position + length - 2 > s.Length)
                return FileHealth.CutOff;
            if (marker == 0xE1 && length - 2 > XmpHeader.Length)
            {
                // APP1 holds EXIF or XMP; an XMP packet must be readable text.
                var header = new byte[XmpHeader.Length];
                s.ReadExactly(header);
                var rest = length - 2 - header.Length;
                if (!header.AsSpan().SequenceEqual(XmpHeader))
                {
                    s.Seek(rest, SeekOrigin.Current);
                    continue;
                }
                var packet = new byte[rest];
                s.ReadExactly(packet);
                brokenXmp |= Metadata.XmpMend.IsBroken(packet);
                continue;
            }
            s.Seek(length - 2, SeekOrigin.Current);
            if (marker == 0xDA && !SkipScan(s))
                return FileHealth.CutOff;
        }
    }

    private static readonly byte[] XmpHeader = "http://ns.adobe.com/xap/1.0/\0"u8.ToArray();

    // Reads picture data up to the next marker and leaves the stream just before it; false at the file's end.
    private static bool SkipScan(Stream s)
    {
        var buffer = new byte[1 << 16];
        var previousFF = false;
        while (true)
        {
            var start = s.Position;
            var read = s.Read(buffer, 0, buffer.Length);
            if (read <= 0)
                return false;
            for (var i = 0; i < read; i++)
            {
                if (previousFF)
                {
                    previousFF = false;
                    var m = buffer[i];
                    if (m == 0x00 || m is >= 0xD0 and <= 0xD7 || m == 0xFF)
                    {
                        previousFF = m == 0xFF;
                        continue;
                    }
                    s.Position = start + i - 1; // back to the FF of the marker
                    return true;
                }
                previousFF = buffer[i] == 0xFF;
            }
        }
    }

    private static FileHealth CheckPng(Stream s)
    {
        Span<byte> signature = stackalloc byte[8];
        if (s.Read(signature) < 8 || !signature.SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }))
            return FileHealth.Unreadable;
        Span<byte> header = stackalloc byte[8];
        while (true)
        {
            if (s.Read(header) < 8)
                return FileHealth.CutOff;
            var length = BinaryPrimitives.ReadUInt32BigEndian(header);
            if (header[4..].SequenceEqual("IEND"u8))
                return FileHealth.Whole;
            if (s.Position + length + 4 > s.Length)
                return FileHealth.CutOff;
            s.Seek(length + 4, SeekOrigin.Current); // data and checksum
        }
    }

    private static FileHealth CheckRiff(byte[] head, long fileLength)
    {
        if (head.Length < 12 || !head.AsSpan(0, 4).SequenceEqual("RIFF"u8) || !head.AsSpan(8, 4).SequenceEqual("WEBP"u8))
            return FileHealth.Unreadable;
        return BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(4)) + 8L > fileLength ? FileHealth.CutOff : FileHealth.Whole;
    }

    // HEIC and AVIF are boxes, each starting with its size; the last one must fit in the file.
    private static FileHealth CheckBoxes(Stream s)
    {
        Span<byte> header = stackalloc byte[16];
        var first = true;
        while (s.Position < s.Length)
        {
            var start = s.Position;
            if (s.Read(header[..8]) < 8)
                return FileHealth.CutOff;
            if (first && !header[4..8].SequenceEqual("ftyp"u8))
                return FileHealth.Unreadable;
            first = false;
            long size = BinaryPrimitives.ReadUInt32BigEndian(header);
            if (size == 1)
            {
                if (s.Read(header[8..16]) < 8)
                    return FileHealth.CutOff;
                size = (long)BinaryPrimitives.ReadUInt64BigEndian(header[8..]);
            }
            else if (size == 0)
            {
                return FileHealth.Whole; // the box runs to the end of the file
            }
            if (size < 8)
                return FileHealth.Unreadable;
            if (start + size > s.Length)
                return FileHealth.CutOff;
            s.Position = start + size;
        }
        return FileHealth.Whole;
    }
}
