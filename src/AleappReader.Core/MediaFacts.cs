using System.Globalization;

namespace AleappReader.Core;

/// <summary>
/// Task 140: what LEXIS shows of a file, written beside its preview in every export (files with a report, artifacts,
/// tagged records, chats): where it is on the device and which module read it, the size and hashes of the copy, the times
/// the module recorded and the file system's, the embedded metadata and GPS, its tag and note, the messages that sent or
/// received it (chat, sender, time) and the other records naming it, the AI analyses citing it and its transcription.
/// Read from the case once per export, as each part is first needed; nothing is analyzed anew.
/// </summary>
public sealed class MediaFacts(CaseSession s, bool records = true, bool analyses = true)
{
    public sealed record Row(string Key, string Value, bool Bad = false);

    /// <summary>The rows of a file, and what an export's list (items.csv) also takes from them.</summary>
    public sealed record Of(List<Row> Rows, string? FsModified, string? FsCreated, TagEntry? Tag, IReadOnlyList<MediaUse> Named, int Notes);

    Dictionary<string, TagEntry>? _tags;
    Dictionary<string, List<MediaUse>>? _uses;
    Dictionary<string, ExportTranslation>? _heard;
    AiStore? _store;
    readonly Dictionary<string, Dictionary<long, TagEntry>> _recordTags = [];

    static string T(long epoch) => ValueFormatter.ShowTime(DateTimeOffset.FromUnixTimeSeconds(epoch));

    /// <summary>The facts of <paramref name="m"/>. <paramref name="copy"/>: its copy written by the export, read for the
    /// embedded metadata, with its <paramref name="sha"/>, <paramref name="md5"/> and <paramref name="size"/>; null when
    /// the file was not copied.</summary>
    public Of For(MediaRef m, string? copy, string? sha, string? md5, long size, CancellationToken ct = default)
    {
        var rows = new List<Row>();
        void Add(string k, string? v, bool bad = false) { if (!string.IsNullOrWhiteSpace(v)) rows.Add(new(k, v, bad)); }

        if (m.SourcePath is { Length: > 0 } p) Add(m.Embedded ? "Read from on the device" : "Source on the device", EvidenceOrigin.DevicePath(p));
        Add("Origin", string.Join(" · ", new[] { m.Module, m.Artifact }.Where(x => !string.IsNullOrEmpty(x))));
        if (sha is not null) { Add("Size", $"{size:N0} bytes"); Add("SHA-256", sha); Add("MD5", md5); }
        if (m.Modified is { } mo) Add("Modified (as the module recorded)", T(mo));
        if (m.Created is { } cr) Add("Created (as the module recorded)", T(cr));
        string? fsModified = null, fsCreated = null;
        if (!m.Embedded && m.SourcePath is { Length: > 0 } sp)
        {
            var (ft, why) = ExtractionFiles.TimesOf(s, sp, sha is null ? -1 : size);
            if (ft is null) Add("File system times", why.Replace('\n', ' '));
            else
            {
                fsModified = ft.Modified is { } a ? ValueFormatter.ShowTime(a) : ft.NoZone is { } nz ? nz.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " (no zone recorded)" : null;
                fsCreated = ft.Created is { } c ? ValueFormatter.ShowTime(c) : null;
                Add("Modified", fsModified);
                Add("Created", fsCreated);
                if (ft.Accessed is { } ac) Add("Accessed", ValueFormatter.ShowTime(ac));
                if (ft.Changed is { } ch) Add("Changed (inode)", ValueFormatter.ShowTime(ch));
                Add("Times recorded by", ft.By ?? ft.Source.ToString());
            }
        }
        bool Meta(Stream f)
        {
            if (!f.CanSeek) f = MediaMetadata.Buffered(f);
            foreach (var t in MediaMetadata.Read(f).Where(t => t.Group is "Summary" or "Origin indicators"))
                Add(t.Group == "Summary" ? t.Name : "Origin indicator · " + t.Name, t.Value);
            f.Position = 0;
            if (MediaMetadata.Gps(f) is { } g) Add("GPS (embedded)", string.Create(CultureInfo.InvariantCulture, $"{g.Lat:F6}, {g.Lon:F6}"));
            return true;
        }
        try
        {
            // a picture rendered for display (a HEIC as JPEG) carries none of its metadata: those of its device file, else none (Task 144)
            if (m.RenderedFrom is not null) s.ReadOriginal(m, Meta);
            else if (copy is not null) { using var f = File.OpenRead(copy); Meta(f); }
        }
        catch (Exception e) when (e is not OperationCanceledException) { } // not a format with metadata

        _tags ??= s.Tags.All().Where(t => t.TableName.StartsWith(TagStore.FilePrefix, StringComparison.Ordinal))
            .GroupBy(t => TagStore.FileKey(t.TableName[TagStore.FilePrefix.Length..]), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Last(), StringComparer.OrdinalIgnoreCase);
        var tag = _tags.GetValueOrDefault(TagStore.FileKey(m.SourcePath ?? m.ExtractionPath ?? m.Name));
        Add("Tag", tag?.Tag);
        Add("Note", tag?.Note);

        if (records && _uses is null)
            try { using var con = s.OpenDb(); _uses = MediaUses.Build(con, s.Manifest, ct); }
            catch (Microsoft.Data.Sqlite.SqliteException) { _uses = []; }
        var named = _uses?.GetValueOrDefault(m.RefId) ?? [];
        foreach (var u in named)
        {
            var rt = (_recordTags.TryGetValue(u.Artifact.TableName, out var d) ? d : _recordTags[u.Artifact.TableName] = s.Tags.ForTable(u.Artifact.TableName)).GetValueOrDefault(u.RowId);
            Add(u.Direction == "" ? "Named in" : u.Direction, string.Join(" · ", new[] { $"{u.Artifact.Name}, record {u.RowId}", u.Chat == "" ? null : $"chat {u.Chat}",
                u.Sender == "" ? null : $"sender {u.Sender}", u.Epoch is { } ep ? T(ep) : null,
                rt is null ? null : $"tag: {rt.Tag}" + (rt.Note is { Length: > 0 } nt ? $" ({nt})" : "") }.Where(x => !string.IsNullOrEmpty(x))));
        }

        var notes = 0;
        if (analyses)
        {
            _heard ??= ExportTranscript.ByMedia(s);
            if (_heard.GetValueOrDefault(AiText.Key("media", m.RefId)) is { } heard) Add("Transcription", $"{heard.Text}\n({heard.By})");
            try
            {
                _store ??= AiStore.For(s);
                foreach (var n in AiText.Notes(_store.Citing(AiText.Key("media", m.RefId)), AiText.Key("media", m.RefId)))
                {
                    Add($"AI: {n.Name}", $"{n.Text}\n({n.Label} · {AiResultExporter.Caveat})");
                    notes++;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException) { }
        }
        return new(rows, fsModified, fsCreated, tag, named, notes);
    }

    /// <summary>The rows as an HTML table (the "facts" class), the bad ones marked.</summary>
    public static string Html(IEnumerable<Row> rows) =>
        "<table class=\"facts\">" + string.Concat(rows.Select(x =>
            $"<tr><td>{HtmlReport.E(x.Key)}</td><td{(x.Bad ? " class=\"bad\"" : "")}>{HtmlReport.E(x.Value)}</td></tr>")) + "</table>";
}
