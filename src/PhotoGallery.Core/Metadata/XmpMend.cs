using System.Text;
using System.Xml;

namespace PhotoGallery.Core.Metadata;

/// <summary>
/// Mends the XMP details stored in a photo when their text is broken, for example cut off by a save that was
/// interrupted or written badly by another program ("XMP format error (no closing tag for x:xmpmeta)"). ExifTool
/// then reads none of it and refuses to save, although the tags, rating, people and caption are still there as
/// text. Mending keeps every property that is complete and closes what was left open; a property cut off halfway
/// is dropped, since its value can't be trusted.
/// </summary>
public static class XmpMend
{
    private const string PacketStart = "<?xpacket begin='﻿' id='W5M0MpCehiHzreSzNTczkc9d'?>\n";
    private const string PacketEnd = "\n<?xpacket end='w'?>";

    /// <summary>
    /// Whether ExifTool's message says the XMP details of a file are broken, so a save was refused (or would
    /// lose them).
    /// </summary>
    public static bool IsBrokenMessage(string message) =>
        message.Contains("XMP format error", StringComparison.OrdinalIgnoreCase) ||
        message.Contains("Error parsing XMP", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether an XMP packet, as stored in a file, isn't well-formed XML. Lenient where ExifTool is (namespace
    /// prefixes, odd characters, padding), so only text that is really broken counts.
    /// </summary>
    public static bool IsBroken(ReadOnlySpan<byte> packet) => IsBroken(Encoding.UTF8.GetString(packet));

    /// <inheritdoc cref="IsBroken(ReadOnlySpan{byte})"/>
    public static bool IsBroken(string packet)
    {
        var text = Clean(packet).TrimEnd();
        var start = text.IndexOf('<');
        if (start < 0)
            return text.Length > 0;
        return !IsWellFormed(text[start..]);
    }

    /// <summary>
    /// The XMP packet mended: every complete property kept, open elements closed, anything after the end
    /// dropped. Null when nothing worth keeping is left (no description at all).
    /// </summary>
    public static string? Mend(string packet)
    {
        var text = Clean(packet);
        var body = new StringBuilder(text.Length + 64);
        var open = new List<string>();
        // The last point where everything before is complete: after an end tag or an empty element.
        var safeLength = 0;
        string[] safeOpen = [];
        var rootSeen = false;
        var i = 0;
        var cutOff = false;
        while (i < text.Length)
        {
            if (rootSeen && open.Count == 0)
                break; // the root is closed: what follows is junk
            var c = text[i];
            if (c != '<')
            {
                var next = text.IndexOf('<', i);
                var end = next < 0 ? text.Length : next;
                if (open.Count > 0)
                    body.Append(EscapeText(text[i..end]));
                i = end;
                continue;
            }
            if (Starts(text, i, "<!--"))
            {
                var close = text.IndexOf("-->", i + 4, StringComparison.Ordinal);
                if (close < 0)
                {
                    cutOff = true;
                    break;
                }
                i = close + 3;
                continue;
            }
            if (Starts(text, i, "<![CDATA["))
            {
                var close = text.IndexOf("]]>", i + 9, StringComparison.Ordinal);
                if (close < 0)
                {
                    cutOff = true;
                    break;
                }
                if (open.Count > 0)
                    body.Append(EscapeText(text[(i + 9)..close]));
                i = close + 3;
                continue;
            }
            if (Starts(text, i, "<?") || Starts(text, i, "<!"))
            {
                // Processing instructions (the xpacket wrapper) and declarations are left out; the wrapper is added again.
                var close = text.IndexOf('>', i + 2);
                if (close < 0)
                {
                    cutOff = true;
                    break;
                }
                i = close + 1;
                continue;
            }
            var tagEnd = FindTagEnd(text, i + 1);
            if (tagEnd < 0)
            {
                cutOff = true;
                break;
            }
            var tag = text[(i + 1)..tagEnd];
            i = tagEnd + 1;
            if (tag.StartsWith('/'))
            {
                var name = tag[1..].Trim();
                var at = open.LastIndexOf(name);
                if (at < 0)
                    continue; // an end tag that closes nothing
                // Elements left open inside it are closed first.
                for (var k = open.Count - 1; k >= at; k--)
                    body.Append("</").Append(open[k]).Append('>');
                open.RemoveRange(at, open.Count - at);
                safeLength = body.Length;
                safeOpen = [.. open];
                continue;
            }
            var tagName = NameOf(tag);
            if (tagName.Length == 0 || !IsNameStart(tagName[0]))
            {
                // A "<" that starts no tag is text.
                if (open.Count > 0)
                    body.Append("&lt;").Append(EscapeText(tag)).Append("&gt;");
                continue;
            }
            body.Append('<').Append(tag).Append('>');
            rootSeen = true;
            if (tag.EndsWith('/'))
            {
                safeLength = body.Length;
                safeOpen = [.. open];
            }
            else
            {
                open.Add(tagName);
            }
        }

        if (cutOff || open.Count > 0)
        {
            // Back to the last complete property, then close what is still open there.
            body.Length = safeLength;
            open = [.. safeOpen];
            for (var k = open.Count - 1; k >= 0; k--)
                body.Append("</").Append(open[k]).Append('>');
        }

        var xml = body.ToString();
        if (!xml.Contains("rdf:Description", StringComparison.Ordinal) || !IsWellFormed(xml))
            return null;
        return PacketStart + xml + PacketEnd;
    }

    /// <summary>How many properties (elements and attributes of the descriptions) an XMP packet holds.</summary>
    public static int CountProperties(string packet)
    {
        var count = 0;
        try
        {
            using var reader = Reader(Clean(packet));
            var depthOfDescription = -1;
            while (reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element)
                    continue;
                if (reader.Name == "rdf:Description")
                {
                    depthOfDescription = reader.Depth;
                    count += Enumerable.Range(0, reader.AttributeCount)
                        .Count(a => reader.GetAttribute(a) is not null && !IsPlumbing(NameAt(reader, a)));
                }
                else if (depthOfDescription >= 0 && reader.Depth == depthOfDescription + 1)
                {
                    count++;
                }
            }
        }
        catch (XmlException)
        {
        }
        return count;

        static string NameAt(XmlReader reader, int a)
        {
            reader.MoveToAttribute(a);
            var name = reader.Name;
            reader.MoveToElement();
            return name;
        }
    }

    private static bool IsPlumbing(string attribute) =>
        attribute.StartsWith("xmlns", StringComparison.Ordinal) || attribute is "rdf:about" or "xml:lang";

    // The packet's text without byte order marks and NULs (padding some programs use).
    private static string Clean(string packet)
    {
        var sb = new StringBuilder(packet.Length);
        foreach (var c in packet)
            if (c is not ('\0' or '﻿') && (c >= 0x20 || c is '\t' or '\n' or '\r'))
                sb.Append(c);
        return sb.ToString();
    }

    private static bool IsWellFormed(string xml)
    {
        try
        {
            using var reader = Reader(xml);
            while (reader.Read())
            {
            }
            return true;
        }
        catch (XmlException)
        {
            return false;
        }
    }

    // Not namespace-aware and not checking characters: ExifTool doesn't either.
    private static XmlTextReader Reader(string xml) => new(new StringReader(xml))
    {
        Namespaces = false,
        Normalization = false,
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
    };

    // The ">" that ends a tag starting after "<", skipping quoted attribute values; -1 when the text ends first.
    private static int FindTagEnd(string text, int from)
    {
        char quote = '\0';
        for (var k = from; k < text.Length; k++)
        {
            var c = text[k];
            if (quote != '\0')
            {
                if (c == quote)
                    quote = '\0';
            }
            else if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (c == '>')
            {
                return k;
            }
            else if (c == '<')
            {
                return -1; // a tag cut off, with the next one glued on
            }
        }
        return -1;
    }

    private static string NameOf(string tag)
    {
        var end = 0;
        while (end < tag.Length && !char.IsWhiteSpace(tag[end]) && tag[end] is not ('/' or '>'))
            end++;
        return tag[..end];
    }

    private static bool IsNameStart(char c) => char.IsLetter(c) || c is '_' or ':';

    private static bool Starts(string text, int at, string what) =>
        string.CompareOrdinal(text, at, what, 0, what.Length) == 0;

    // Text between tags: a lone "&" or "<" is escaped, entities are kept.
    private static string EscapeText(string text)
    {
        if (text.IndexOfAny(['&', '<', '>']) < 0)
            return text;
        var sb = new StringBuilder(text.Length + 8);
        for (var k = 0; k < text.Length; k++)
        {
            var c = text[k];
            if (c == '<')
                sb.Append("&lt;");
            else if (c == '>')
                sb.Append("&gt;");
            else if (c == '&' && !IsEntity(text, k))
                sb.Append("&amp;");
            else
                sb.Append(c);
        }
        return sb.ToString();
    }

    private static bool IsEntity(string text, int at)
    {
        var semi = text.IndexOf(';', at);
        if (semi < 0 || semi - at > 10)
            return false;
        var name = text[(at + 1)..semi];
        return name is "amp" or "lt" or "gt" or "quot" or "apos" ||
               (name.StartsWith('#') && name.Length > 1 &&
                (name[1] is 'x' or 'X' ? name.Length > 2 && name[2..].All(char.IsAsciiHexDigit) : name[1..].All(char.IsAsciiDigit)));
    }
}
