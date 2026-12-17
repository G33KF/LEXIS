using System.Text;
using System.Text.RegularExpressions;

namespace AleappReader.Core;

/// <summary>An RFC 822 / MIME message read for its body (Task 154): the HTML part, else the text part shown as
/// preformatted text; base64 and quoted-printable decoded, the charset honoured. Read only, nothing is run or fetched.</summary>
public static class Mime
{
    /// <summary>The message inside an Apple Mail .emlx: a line with its length in bytes, the message, then a plist.</summary>
    public static byte[] EmlxMessage(byte[] emlx)
    {
        var nl = Array.IndexOf(emlx, (byte)'\n');
        if (nl <= 0 || !int.TryParse(Encoding.ASCII.GetString(emlx, 0, nl).Trim(), out var length)) return emlx;
        return emlx[(nl + 1)..Math.Min(emlx.Length, nl + 1 + Math.Max(0, length))];
    }

    /// <summary>The body to show as HTML; null when the message has no text part.</summary>
    public static string? Html(byte[] message)
    {
        var (html, text) = Parts(Encoding.Latin1.GetString(message));
        return html ?? (text is null ? null : "<pre style=\"white-space:pre-wrap;font-family:Segoe UI,sans-serif\">" +
                                               System.Net.WebUtility.HtmlEncode(text) + "</pre>");
    }

    /// <summary>The first HTML and the first plain-text part of an entity (headers, blank line, body), multiparts walked.</summary>
    static (string? Html, string? Text) Parts(string entity, int depth = 0)
    {
        var split = Regex.Match(entity, @"(^|\r?\n)\r?\n");   // at the start: a part with no headers
        var head = split.Success ? entity[..split.Index] : entity;
        var body = split.Success ? entity[(split.Index + split.Length)..] : "";
        var headers = Regex.Replace(head, @"\r?\n[ \t]+", " ");   // unfolded
        string Header(string name) => Regex.Match(headers, $@"^{name}:\s*(.*)$", RegexOptions.IgnoreCase | RegexOptions.Multiline).Groups[1].Value.Trim();
        string Param(string value, string name) => Regex.Match(value, $@"{name}\s*=\s*(""([^""]*)""|[^;\s]+)", RegexOptions.IgnoreCase) is { Success: true } m
            ? (m.Groups[2].Success ? m.Groups[2].Value : m.Groups[1].Value) : "";
        var type = Header("Content-Type");
        var mime = type.Split(';')[0].Trim().ToLowerInvariant();
        if (mime == "") mime = "text/plain";
        if (mime.StartsWith("multipart/") && Param(type, "boundary") is { Length: > 0 } boundary && depth < 10)
        {
            string? html = null, text = null;
            foreach (var part in body.Split("--" + boundary).Skip(1))
            {
                if (part.StartsWith("--")) break;   // the closing delimiter
                // less the line break that ends the delimiter line
                var (h, t) = Parts(part.StartsWith("\r\n") ? part[2..] : part.StartsWith('\n') ? part[1..] : part, depth + 1);
                html ??= h;
                text ??= t;
            }
            return (html, text);
        }
        if (!mime.StartsWith("text/") || Header("Content-Disposition").StartsWith("attachment", StringComparison.OrdinalIgnoreCase)) return (null, null);
        var bytes = Header("Content-Transfer-Encoding").ToLowerInvariant() switch
        {
            "base64" => Base64(body),
            "quoted-printable" => QuotedPrintable(body),
            _ => Encoding.Latin1.GetBytes(body),
        };
        var decoded = Charset(Param(type, "charset")).GetString(bytes);
        return mime == "text/html" ? (decoded, null) : mime == "text/plain" ? (null, decoded) : (null, null);
    }

    static byte[] Base64(string s)
    {
        try { return Convert.FromBase64String(Regex.Replace(s, @"[^A-Za-z0-9+/=]", "")); }
        catch (FormatException) { return Encoding.Latin1.GetBytes(s); }
    }

    static byte[] QuotedPrintable(string s)
    {
        s = Regex.Replace(s, @"=\r?\n", "");   // soft line breaks
        var o = new List<byte>(s.Length);
        for (int i = 0; i < s.Length; i++)
            if (s[i] == '=' && i + 2 < s.Length && Uri.IsHexDigit(s[i + 1]) && Uri.IsHexDigit(s[i + 2])) { o.Add(Convert.ToByte(s.Substring(i + 1, 2), 16)); i += 2; }
            else o.Add((byte)s[i]);
        return [.. o];
    }

    static Encoding Charset(string name)
    {
        if (name == "") return Encoding.UTF8;
        try { return Encoding.GetEncoding(name); }
        catch (ArgumentException)
        {
            try { return CodePagesEncodingProvider.Instance.GetEncoding(name) ?? Encoding.UTF8; }
            catch (ArgumentException) { return Encoding.UTF8; }
        }
    }
}
