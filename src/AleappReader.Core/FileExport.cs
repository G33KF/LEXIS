using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace AleappReader.Core;

/// <summary>What an export of files carries besides the copies: the AI analyses citing each file, the records that
/// name it, and a zip of the whole folder, checked against the hashes.</summary>
public sealed record FileExportOptions(bool Analyses = true, bool Records = true, bool Zip = false);

/// <summary>What an export wrote: its folder, the files copied (each verified) and those not exported with why, the zip
/// and its SHA-256 (null without one).</summary>
public sealed record FileExportResult(string Folder, int Copied, IReadOnlyList<string> Missing, string? Zip, string? ZipSha256);

/// <summary>
/// Files chosen in the gallery, Extraction Files or Tagged, exported with a report: files/ holds the copies (each re-read
/// and checked against the SHA-256 taken while reading the file), index.html one card per file (preview, device path,
/// origin, size, hashes, file system times, embedded metadata and GPS, tags and notes, the records naming it, the AI
/// analyses citing it with their model and date), SHA256SUMS and items.csv. Nothing is analyzed anew.
/// </summary>
public static class FileExport
{
    public const string FilesDir = "files";

    /// <summary>The files of tagged paths (<see cref="TagStore.FileKey"/>): the case's media of that path, else the
    /// extraction's file copied out (read-only), else one not in the case, exported as such.</summary>
    public static List<MediaRef> OfPaths(CaseSession s, IReadOnlyList<string> keys)
    {
        Dictionary<string, MediaRef> byKey;
        using (var con = s.OpenDb())
            byKey = new MediaResolver(s).All(con, int.MaxValue).GroupBy(m => TagStore.FileKey(m.SourcePath ?? m.ExtractionPath ?? m.Name), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.FirstOrDefault(m => m.Exists) ?? g.First(), StringComparer.OrdinalIgnoreCase);
        var x = s.Extraction;
        return keys.Select(k => byKey.GetValueOrDefault(k) is { Exists: true } m ? m
            : x?.Locate(k) is { } rel && x.CopyOut(rel) is { } copy ? x.ToMedia(rel, copy)
            : byKey.GetValueOrDefault(k) ?? new MediaRef("", Path.GetFileName(k), null, k, null, null, "", "")).ToList();
    }

    public static FileExportResult Write(string folder, CaseSession s, IReadOnlyList<MediaRef> items, FileExportOptions o,
        IProgress<int>? progress = null, CancellationToken ct = default)
    {
        static string E(string? v) => HtmlReport.E(v);
        var root = Path.GetFullPath(folder);
        if (Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any()) throw new IOException("The export folder is not empty: " + root);
        var files = Path.Combine(root, FilesDir);
        Directory.CreateDirectory(files);

        var facts = new MediaFacts(s, o.Records, o.Analyses);
        var sums = new StringBuilder();
        var csv = new StringBuilder(string.Join(",", new[] { "No", "File", "Copy", "Source on the device", "Origin", "Size", "SHA-256", "MD5",
            "Modified", "Created", "Tag", "Note", "Records naming it", "AI analyses" }.Select(CsvExporter.Cell)) + "\r\n");
        var missing = new List<string>();
        var copied = 0;
        using (var r = new HtmlReport(Path.Combine(root, "index.html"), s, "Exported files", """
            .card{display:flex;gap:14px;border:1px solid #c9d3de;padding:10px;margin:10px 0;page-break-inside:avoid}
            .card .pv{flex:0 0 240px}
            .card .pv img,.card .pv video{max-width:240px;max-height:240px;display:block}
            .card table.meta{flex:1}
            .bad{color:#a00000;font-weight:600}
            """))
        {
            r.WriteLine("<table class=\"meta\">" +
                $"<tr><td>Files</td><td>{items.Count:N0}</td></tr>" +
                $"<tr><td>Copies</td><td>in {FilesDir}/, each re-read and checked against the SHA-256 taken while reading the file; SHA256SUMS lists them (sha256sum -c)</td></tr>" +
                $"<tr><td>Included</td><td>{E(string.Join(", ", new[] { o.Records ? "records naming each file" : null, o.Analyses ? "AI analyses citing each file" : null }.OfType<string>().DefaultIfEmpty("the files only")))}; nothing was analyzed for this export</td></tr></table>");
            for (var i = 0; i < items.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var m = items[i];
                var name = $"{i + 1:D5}_{HtmlReport.SafeName(m.FileName)}";
                var rel = FilesDir + "/" + name;
                var rows = new List<(string K, string V, bool Bad)>();
                void Row(string k, string? v, bool bad = false) { if (!string.IsNullOrWhiteSpace(v)) rows.Add((k, v, bad)); }
                var (sha, md5, size, error) = HtmlReport.CopyVerified(m, Path.Combine(files, name), ct);
                if (sha is null) missing.Add($"{m.SourcePath ?? m.Name}: {error}");
                else { copied++; sums.Append($"{sha}  {rel}\n"); }

                Row("File", m.FileName);
                Row("Copy", sha is null ? "NOT EXPORTED: " + error : rel, sha is null);
                var f = facts.For(m, sha is null ? null : Path.Combine(files, name), sha, md5, size, ct);
                rows.AddRange(f.Rows.Select(x => (x.Key, x.Value, x.Bad)));

                var url = sha is null ? null : E(FilesDir + "/" + Uri.EscapeDataString(name));
                var active = HtmlReport.Active.Contains(Path.GetExtension(name).ToLowerInvariant()) || (m.MimeType ?? "").Contains("svg");
                var preview = url is null ? "" : (active ? "file" : m.Kind) switch
                {
                    "image" => HtmlReport.Image(url, m.FileName, name),
                    "video" => $"<video src=\"{url}\" controls preload=\"metadata\"></video>",
                    "audio" => $"<audio src=\"{url}\" controls preload=\"none\"></audio>",
                    _ => $"<a href=\"{url}\" download>&#128206; {E(m.FileName)}</a>",
                };
                r.WriteLine($"<div class=\"card\"><div class=\"pv\"><b>{i + 1}</b><br>{preview}</div><table class=\"meta\">" +
                            string.Concat(rows.Select(x => $"<tr><td>{E(x.K)}</td><td{(x.Bad ? " class=\"bad\"" : "")} style=\"white-space:pre-wrap\">{E(x.V)}</td></tr>")) + "</table></div>");
                csv.Append(string.Join(",", new[] { (i + 1).ToString(CultureInfo.InvariantCulture), m.FileName, sha is null ? "NOT EXPORTED: " + error : rel,
                    m.SourcePath is { Length: > 0 } sp2 ? EvidenceOrigin.DevicePath(sp2) : "", string.Join(" · ", new[] { m.Module, m.Artifact }.Where(x => !string.IsNullOrEmpty(x))),
                    sha is null ? "" : size.ToString(CultureInfo.InvariantCulture), sha ?? "", md5 ?? "", f.FsModified ?? "", f.FsCreated ?? "", f.Tag?.Tag ?? "", f.Tag?.Note ?? "",
                    string.Join(" | ", f.Named.Select(u => $"{u.Artifact.Name} #{u.RowId}" + (u.Direction == "" ? "" : $" ({u.Direction})"))), f.Notes.ToString(CultureInfo.InvariantCulture) }.Select(CsvExporter.Cell)) + "\r\n");
                progress?.Report(i + 1);
            }
            r.Complete();
        }
        File.WriteAllText(Path.Combine(root, "items.csv"), csv.ToString(), new UTF8Encoding(true));
        foreach (var f in new[] { "index.html", "items.csv" })
            using (var st = File.OpenRead(Path.Combine(root, f))) sums.Append($"{RawFiles.Hashes(st).Sha256}  {f}\n");
        File.WriteAllText(Path.Combine(root, "SHA256SUMS"), sums.ToString()); // "\n" line ends: sha256sum -c works off Windows too
        if (!o.Zip) return new(root, copied, missing, null, null);

        var zip = root.TrimEnd(Path.DirectorySeparatorChar) + ".zip";
        if (File.Exists(zip)) throw new IOException("A zip of that name already exists: " + zip);
        ZipFile.CreateFromDirectory(root, zip, CompressionLevel.Optimal, includeBaseDirectory: true);
        var want = sums.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).ToDictionary(l => l[66..], l => l[..64], StringComparer.Ordinal);
        using (var z = ZipFile.OpenRead(zip))
        {
            var top = Path.GetFileName(root.TrimEnd(Path.DirectorySeparatorChar)) + "/";
            var seen = 0;
            foreach (var e in z.Entries)
            {
                if (!e.FullName.StartsWith(top, StringComparison.Ordinal) || want.GetValueOrDefault(e.FullName[top.Length..]) is not { } h) continue;
                using var st = e.Open();
                if (RawFiles.Hashes(st).Sha256 != h) { z.Dispose(); File.Delete(zip); throw new InvalidDataException("The zip does not match the copies: " + e.FullName); }
                seen++;
            }
            if (seen != want.Count) { z.Dispose(); File.Delete(zip); throw new InvalidDataException("The zip lacks files of SHA256SUMS"); }
        }
        using var zs = File.OpenRead(zip);
        return new(root, copied, missing, zip, RawFiles.Hashes(zs).Sha256);
    }
}
