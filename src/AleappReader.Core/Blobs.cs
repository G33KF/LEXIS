using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace AleappReader.Core;

/// <summary>
/// What a stored blob holds, told from its bytes (magic bytes, then a parse that must take the whole value), and the
/// decoders a recipe can name for a blob column. A blob that does not decode is shown in hex with the reason: never a guess.
/// </summary>
public static class Blobs
{
    public const string Utf8 = "text-utf8", Utf16 = "text-utf16", Json = "json", Bplist = "bplist", Xml = "xml", Gzip = "gzip",
        Zlib = "zlib", Protobuf = "protobuf", Image = "image", Hex = "hex";

    /// <summary>The decoders a recipe may name, in the order the AI is told them.</summary>
    public static readonly IReadOnlyList<string> Decoders = [Utf8, Utf16, Json, Bplist, Xml, Gzip, Zlib, Protobuf, Image, Hex];

    /// <summary>A decoded value longer than this is shown cut (64 KB).</summary>
    public const int MaxShown = 65_536;

    const int MaxInflated = 16 * 1024 * 1024;

    /// <summary>The kind of the value: one of <see cref="Decoders"/>, or "empty".</summary>
    public static string Kind(byte[] b)
    {
        if (b.Length == 0) return "empty";
        var s = b.AsSpan();
        if (s.StartsWith("bplist00"u8)) return Bplist;
        if (b is [0x1F, 0x8B, ..] && Inflate(b, Gzip) is not null) return Gzip;
        if (b.Length > 2 && b[0] == 0x78 && b[1] is 0x01 or 0x5E or 0x9C or 0xDA && Inflate(b, Zlib) is not null) return Zlib;
        if (RawFiles.Sniff(s[..Math.Min(s.Length, 64)]).EndsWith(" image", StringComparison.Ordinal)) return Image;
        if (Strict(new UTF8Encoding(false, true), b) is { } t)
        {
            var head = t.TrimStart('﻿', ' ', '\t', '\r', '\n');
            if ((head.StartsWith('{') || head.StartsWith('[')) && IsJson(head)) return Json;
            if (head.StartsWith('<') && IsXml(head)) return Xml;
            return Utf8;
        }
        // protobuf before UTF-16: most even-length binary also decodes as UTF-16, few bytes parse whole as wire format
        if (PlistTree.Protobuf(s, 0) is { Count: > 0 }) return Protobuf;
        if (b.Length % 2 == 0 && Strict(new UnicodeEncoding(false, false, true), b) is not null) return Utf16;
        return Hex;
    }

    /// <summary>The value read with <paramref name="decoder"/>: (text, null), or (hex, reason) when it is not that.
    /// A text value is read as its UTF-8 bytes. gzip and zlib are inflated, then the content is told and read again.</summary>
    public static (string Text, string? Error) Decode(object v, string decoder) =>
        Decode(v as byte[] ?? Encoding.UTF8.GetBytes(Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) ?? ""), decoder, 0);

    static (string Text, string? Error) Decode(byte[] b, string decoder, int depth)
    {
        string? text = null, error = null;
        switch (decoder)
        {
            case Utf8: text = Strict(new UTF8Encoding(false, true), b); error = text is null ? Loc.T("not UTF-8 text") : null; break;
            case Utf16: text = b.Length % 2 == 0 ? Strict(new UnicodeEncoding(false, false, true), b) : null; error = text is null ? Loc.T("not UTF-16 text") : null; break;
            case Json:
                text = Strict(new UTF8Encoding(false, true), b);
                if (text is null || !IsJson(text.TrimStart('﻿'))) (text, error) = (null, Loc.T("not JSON"));
                break;
            case Bplist or Xml:
                if (PlistTree.IsPlist(b) && PlistTree.Read(b) is { } p) text = PlistTree.ToText(p);
                else if (decoder == Xml && Strict(new UTF8Encoding(false, true), b) is { } x && IsXml(x.TrimStart('﻿'))) text = x;
                else error = decoder == Bplist ? Loc.T("not a plist") : Loc.T("not XML");
                break;
            case Gzip or Zlib:
                if (depth > 3) { error = Loc.T("compressed too many times"); break; }
                if (Inflate(b, decoder) is not { } inner) { error = decoder == Gzip ? Loc.T("not gzip") : Loc.T("not zlib"); break; }
                var kind = Kind(inner);
                var (t, e) = kind == "empty" ? ("", null) : Decode(inner, kind, depth + 1);
                text = $"{decoder} → {kind} ({inner.Length:N0} bytes): {t}";
                error = e;
                break;
            case Protobuf:
                text = PlistTree.Protobuf(b, 0) is { Count: > 0 } && PlistTree.Blob(b) is { } n ? PlistTree.ToText(n) : null;
                error = text is null ? Loc.T("not protobuf") : null;
                break;
            case Image:
                var type = RawFiles.Sniff(b.AsSpan(0, Math.Min(b.Length, 64)));
                text = type.EndsWith(" image", StringComparison.Ordinal) ? $"{type}, {b.Length:N0} bytes" : null;
                error = text is null ? Loc.T("not an image") : null;
                break;
            case Hex: text = HexOf(b); break;
            default: error = Loc.T("decoder {0} unknown", decoder); break;
        }
        return error is null && text is not null ? (Cut(text), null) : (HexOf(b), error ?? Loc.T("not {0}", decoder));
    }

    /// <summary>The bytes in hex, cut at <see cref="MaxShown"/> characters.</summary>
    public static string HexOf(byte[] b) => Cut(Convert.ToHexStringLower(b, 0, Math.Min(b.Length, MaxShown / 2)) + (b.Length > MaxShown / 2 ? "…" : ""));

    static string Cut(string s) => s.Length > MaxShown ? s[..MaxShown] + "…" : s;

    static string? Strict(Encoding e, byte[] b)
    {
        try
        {
            var s = e.GetString(b);
            // control characters other than tab and line ends: binary that happens to decode
            return s.Any(c => c < ' ' && c is not ('\t' or '\r' or '\n')) ? null : s;
        }
        catch (DecoderFallbackException) { return null; }
    }

    static bool IsJson(string s)
    {
        try { using var _ = JsonDocument.Parse(s); return true; }
        catch (JsonException) { return false; }
    }

    static bool IsXml(string s)
    {
        try { XDocument.Parse(s); return true; }
        catch (System.Xml.XmlException) { return false; }
    }

    static byte[]? Inflate(byte[] b, string kind)
    {
        try
        {
            using var src = new MemoryStream(b);
            using Stream z = kind == Gzip ? new GZipStream(src, CompressionMode.Decompress) : new ZLibStream(src, CompressionMode.Decompress);
            using var dst = new MemoryStream();
            var buf = new byte[81920];
            for (int n; (n = z.Read(buf)) > 0;)
            {
                if (dst.Length + n > MaxInflated) return null; // ponytail: 16 MB cap; raise it when a real blob needs more
                dst.Write(buf, 0, n);
            }
            return dst.ToArray();
        }
        catch (InvalidDataException) { return null; }
    }
}
