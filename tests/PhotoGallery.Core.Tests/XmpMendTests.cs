using System.Buffers.Binary;
using System.Text;
using PhotoGallery.Core.Editing;
using PhotoGallery.Core.ExifTool;
using PhotoGallery.Core.Library;
using PhotoGallery.Core.Metadata;

namespace PhotoGallery.Core.Tests;

public sealed class XmpMendTests : IAsyncLifetime
{
    private const string Packet = """
        <?xpacket begin='﻿' id='W5M0MpCehiHzreSzNTczkc9d'?>
        <x:xmpmeta xmlns:x='adobe:ns:meta/'>
        <rdf:RDF xmlns:rdf='http://www.w3.org/1999/02/22-rdf-syntax-ns#'>
         <rdf:Description rdf:about='' xmlns:dc='http://purl.org/dc/elements/1.1/'>
          <dc:description><rdf:Alt><rdf:li xml:lang='x-default'>Sunset &amp; sea</rdf:li></rdf:Alt></dc:description>
          <dc:subject><rdf:Bag><rdf:li>Beach</rdf:li><rdf:li>Sun</rdf:li></rdf:Bag></dc:subject>
         </rdf:Description>
         <rdf:Description rdf:about='' xmlns:xmp='http://ns.adobe.com/xap/1.0/'>
          <xmp:Label>Red</xmp:Label>
          <xmp:Rating>4</xmp:Rating>
         </rdf:Description>
        </rdf:RDF>
        </x:xmpmeta>
        <?xpacket end='w'?>
        """;

    private ExifToolProcess? _exifTool;
    private readonly TempFolder _temp = new();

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

    [Fact]
    public void A_whole_packet_is_not_broken() => Assert.False(XmpMend.IsBroken(Packet + new string(' ', 2000)));

    [Fact]
    public void A_packet_without_its_closing_tags_is_broken() =>
        Assert.True(XmpMend.IsBroken(Packet[..Packet.IndexOf("</rdf:RDF>", StringComparison.Ordinal)]));

    [Fact]
    public void Unknown_prefixes_and_odd_characters_are_not_counted_as_broken() =>
        Assert.False(XmpMend.IsBroken("<x:xmpmeta><rdf:RDF><rdf:Description foo:bar='1'>\u0001</rdf:Description></rdf:RDF></x:xmpmeta>"));

    [Fact]
    public void Missing_closing_tags_are_added_and_every_property_kept()
    {
        var broken = Packet[..Packet.IndexOf("</rdf:RDF>", StringComparison.Ordinal)];
        var mended = XmpMend.Mend(broken);
        Assert.NotNull(mended);
        Assert.False(XmpMend.IsBroken(mended));
        Assert.Equal(XmpMend.CountProperties(Packet), XmpMend.CountProperties(mended));
        Assert.Equal(4, XmpMend.CountProperties(mended));
        Assert.Contains("Sunset &amp; sea", mended);
    }

    [Fact]
    public void A_property_cut_off_halfway_is_dropped_and_the_rest_kept()
    {
        var broken = Packet[..(Packet.IndexOf("<xmp:Rating>", StringComparison.Ordinal) + "<xmp:Rating>".Length)];
        var mended = XmpMend.Mend(broken)!;
        Assert.False(XmpMend.IsBroken(mended));
        Assert.Contains("<xmp:Label>Red</xmp:Label>", mended);
        Assert.DoesNotContain("Rating", mended);
        Assert.Equal(3, XmpMend.CountProperties(mended));
    }

    [Fact]
    public void A_tag_cut_off_inside_is_dropped()
    {
        var broken = Packet[..(Packet.IndexOf("<xmp:Label>", StringComparison.Ordinal) + 4)];
        var mended = XmpMend.Mend(broken)!;
        Assert.False(XmpMend.IsBroken(mended));
        Assert.Equal(2, XmpMend.CountProperties(mended));
    }

    [Fact]
    public void Stray_end_tags_and_junk_after_the_end_are_left_out()
    {
        var broken = Packet.Replace("<xmp:Label>Red</xmp:Label>", "<xmp:Label>Red</xmp:Label></xmp:Oops>")
                     + "\0\0garbage<<>>";
        var mended = XmpMend.Mend(broken)!;
        Assert.False(XmpMend.IsBroken(mended));
        Assert.Equal(4, XmpMend.CountProperties(mended));
        Assert.DoesNotContain("garbage", mended);
    }

    [Fact]
    public void An_element_left_open_inside_is_closed()
    {
        var broken = Packet.Replace("<xmp:Label>Red</xmp:Label>", "<xmp:Label>Red");
        var mended = XmpMend.Mend(broken)!;
        Assert.False(XmpMend.IsBroken(mended));
        Assert.Contains("Rating", mended);
    }

    [Fact]
    public void Nothing_readable_gives_null() => Assert.Null(XmpMend.Mend("<x:xmpmeta xmlns:x='adobe:ns:meta/'><rdf:RD"));

    [Fact]
    public void The_file_check_finds_broken_xmp_in_a_jpeg()
    {
        var jpeg = TestImages.Jpeg(new byte[64 * 48 * 4], 64, 48);
        Assert.Equal(FileHealth.Whole, FileCheck.Check(new MemoryStream(WithXmp(jpeg, Packet)), ".jpg"));
        var broken = WithXmp(jpeg, Packet[..Packet.IndexOf("</rdf:RDF>", StringComparison.Ordinal)]);
        Assert.Equal(FileHealth.BrokenDetails, FileCheck.Check(new MemoryStream(broken), ".jpg"));
        Assert.True(FileCheck.PictureIsWhole(FileHealth.BrokenDetails));
    }

    [ExifToolFact]
    public async Task A_photo_with_cut_off_xmp_is_mended_with_its_tags_kept_and_a_backup()
    {
        var service = new PhotoMetadataService(_exifTool!);
        var path = _temp.CopySample(".jpg");
        await service.WriteAsync(path, new MetadataChanges { Tags = ["Beach", "Sun"], Rating = 4, Caption = "Sunset" });
        var whole = await File.ReadAllBytesAsync(path);
        await File.WriteAllBytesAsync(path, CutXmp(whole));
        Assert.Equal(FileHealth.BrokenDetails, FileCheck.Check(path));
        Assert.True(await service.HasBrokenXmpAsync(path));

        var kept = await service.MendXmpAsync(path);

        Assert.True(kept >= 3);
        Assert.False(await service.HasBrokenXmpAsync(path));
        Assert.Equal(FileHealth.Whole, FileCheck.Check(path));
        var m = await service.ReadAsync(path);
        Assert.Equal(["Beach", "Sun"], m.Tags);
        Assert.Equal(4, m.Rating);
        Assert.Equal("Sunset", m.Caption);
        Assert.Equal(1, EditHistory.EditCount(path)); // the broken file is kept in .originals

        // Details can be saved again.
        await service.WriteAsync(path, new MetadataChanges { Rating = 5 });
        Assert.Equal(5, (await service.ReadAsync(path)).Rating);
    }

    [ExifToolFact]
    public async Task Xmp_cut_off_in_the_middle_of_a_line_is_mended_without_waiting()
    {
        // The packet then doesn't end in a line break; reading it raw once kept ExifTool waiting for 3 minutes.
        var service = new PhotoMetadataService(_exifTool!);
        var path = _temp.CopySample(".jpg");
        await service.WriteAsync(path, new MetadataChanges { Tags = ["Beach", "Sun"], Rating = 4 });
        await File.WriteAllBytesAsync(path, CutXmp(await File.ReadAllBytesAsync(path), "ating>4<"));

        await service.MendXmpAsync(path).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.False(await service.HasBrokenXmpAsync(path));
        Assert.Equal(["Beach", "Sun"], (await service.ReadAsync(path)).Tags);
    }

    [ExifToolFact]
    public async Task A_save_refused_for_broken_xmp_says_so_and_is_reported()
    {
        var service = new PhotoMetadataService(_exifTool!);
        var path = _temp.CopySample(".jpg");
        await service.WriteAsync(path, new MetadataChanges { Tags = ["Beach"] });
        await File.WriteAllBytesAsync(path, CutXmp(await File.ReadAllBytesAsync(path)));
        string? reported = null;
        service.BrokenXmpFound += p => reported = p;
        try
        {
            await service.WriteAsync(path, new MetadataChanges { Rating = 2 });
        }
        catch (ExifToolException ex)
        {
            // Newer ExifTool versions refuse the save; then the app says what is wrong and offers Repair.
            Assert.Contains("Repair", ex.Message);
            Assert.Equal(path, reported);
        }
    }

    // The JPEG with its XMP segment (APP1) replaced by one holding the packet.
    private static byte[] WithXmp(byte[] jpeg, string packet)
    {
        var header = "http://ns.adobe.com/xap/1.0/\0"u8.ToArray();
        var body = Encoding.UTF8.GetBytes(packet);
        var segment = new byte[4 + header.Length + body.Length];
        segment[0] = 0xFF;
        segment[1] = 0xE1;
        BinaryPrimitives.WriteUInt16BigEndian(segment.AsSpan(2), (ushort)(2 + header.Length + body.Length));
        header.CopyTo(segment, 4);
        body.CopyTo(segment, 4 + header.Length);
        return [.. jpeg[..2], .. segment, .. jpeg[2..]];
    }

    // The JPEG with its XMP packet cut off before "</rdf:RDF>", as an interrupted save leaves it.
    private static byte[] CutXmp(byte[] jpeg, string before = "</rdf:RDF>")
    {
        var header = "http://ns.adobe.com/xap/1.0/\0"u8.ToArray();
        var output = new List<byte>(jpeg[..2]);
        var i = 2;
        while (i + 4 <= jpeg.Length)
        {
            var marker = jpeg[i + 1];
            var length = BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(i + 2));
            var segment = jpeg[i..(i + 2 + length)];
            if (marker == 0xE1 && segment.AsSpan(4).StartsWith(header))
            {
                var body = segment[4..];
                var cut = body.AsSpan().IndexOf(Encoding.UTF8.GetBytes(before));
                body = body[..cut];
                segment = [0xFF, 0xE1, (byte)((body.Length + 2) >> 8), (byte)(body.Length + 2), .. body];
            }
            output.AddRange(segment);
            if (marker == 0xDA)
            {
                output.AddRange(jpeg[(i + 2 + length)..]);
                return [.. output];
            }
            i += 2 + length;
        }
        throw new InvalidDataException("No picture data");
    }
}
