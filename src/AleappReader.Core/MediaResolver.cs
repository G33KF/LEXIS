using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace AleappReader.Core;

/// <param name="Created">The file's creation time on the device as LAVA recorded it (Unix seconds), null when unknown.</param>
/// <param name="Modified">The file's last modification time on the device (Unix seconds), null when unknown.</param>
public sealed record MediaRef(string RefId, string Name, string? MimeType, string? SourcePath,
    string? ExtractionPath, string? FullPath, string Module, string Artifact, long? Created = null, long? Modified = null)
{
    /// <summary>Set for a portable case, whose media stay in the zip.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public DeferredFiles? Deferred { get; init; }
    /// <summary>The case's folders of decoded audio (<see cref="SilkAudio.Folders"/>): the first is written, all are searched.</summary>
    public string[]? AudioFolders { get; init; }
    /// <summary>The module handed LAVA bytes read, decoded or rendered from <see cref="SourcePath"/> (a blob, a decrypted or
    /// generated file), so <see cref="SourcePath"/> is not this file.</summary>
    public bool Embedded { get; init; }
    /// <summary>The name of the file on the device; for embedded media, which have none, <see cref="Name"/>.</summary>
    public string FileName => !Embedded && Path.GetFileName(SourcePath) is { Length: > 0 } f ? f : Name;
    /// <summary>The device file, a picture of another format, this picture was rendered from for display (iLEAPP's photosDbexif
    /// and photosGraphMoments hand LAVA a JPEG of a HEIC, "IMG_0001.HEIC.jpg"), as recorded; null for any other file.</summary>
    public string? RenderedFrom => Embedded && Kind == "image" && SourcePath is { Length: > 0 } p
        && RawFiles.Category(p, "") == RawFiles.Pictures
        && !Path.GetExtension(p).Equals(Path.GetExtension(Name), StringComparison.OrdinalIgnoreCase) ? p : null;
    public bool Exists => FullPath is not null && (File.Exists(FullPath) || Deferred?.Has(FullPath) == true);
    bool OnDisk => File.Exists(FullPath);

    /// <summary>The file's bytes, read-only: from disk, else from the portable case's zip (checked).</summary>
    public Stream OpenRead() => OnDisk ? new FileStream(FullPath!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)
        : Deferred?.Open(FullPath!) ?? throw new FileNotFoundException("Not in the case.", Name);

    public byte[] ReadAllBytes()
    {
        using var st = OpenRead();
        using var ms = new MemoryStream();
        st.CopyTo(ms);
        return ms.ToArray();
    }

    public long Size => OnDisk ? new FileInfo(FullPath!).Length : Deferred?.Size(FullPath!) ?? 0;

    /// <summary>A file on disk for a player or another program: a portable case's is written to its temp folder once.</summary>
    public string LocalFile() => OnDisk ? FullPath! : Deferred?.Materialize(FullPath!) ?? throw new FileNotFoundException("Not in the case.", Name);

    /// <summary>The file for Windows' player, which picks its decoder by the extension: <see cref="LocalFile"/>, or, when
    /// that extension is not a playable one, a read-only copy named for what its first bytes are. LEAPP names a report copy
    /// ".None" (or after the module's label) when it cannot tell the type, and such a video does not open.</summary>
    public string PlayableFile()
    {
        var file = LocalFile();
        if (Playable.Contains(Path.GetExtension(file))) return file;
        var head = new byte[16];
        int n;
        using (var s = File.OpenRead(file)) n = s.ReadAtLeast(head, head.Length, false);
        if (PlayableExtension(head.AsSpan(0, n)) is not { } ext) return file;
        var key = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(file)))[..16];
        var copy = Path.Combine(ExtractionFiles.CopyRoot, "play", key, Path.GetFileNameWithoutExtension(file) + ext);
        if (File.Exists(copy)) return copy;
        Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
        File.Copy(file, copy + ".part", true);
        File.Move(copy + ".part", copy, true);
        File.SetAttributes(copy, FileAttributes.ReadOnly);
        return copy;
    }

    static readonly HashSet<string> Playable = new([".mp4", ".m4v", ".mov", ".3gp", ".3g2", ".mkv", ".webm", ".avi", ".wmv",
        ".mp3", ".m4a", ".aac", ".wav", ".wma", ".flac", ".ogg", ".opus", ".amr"], StringComparer.OrdinalIgnoreCase);

    /// <summary>The extension a player needs for these first bytes: QuickTime (also an old one that starts with its moov,
    /// mdat, wide, free, skip or pnot atom instead of ftyp), MP4, WAV, Ogg, MP3 or AMR; null for any other content.</summary>
    public static string? PlayableExtension(ReadOnlySpan<byte> head) => RawFiles.Sniff(head) switch
    {
        "QuickTime video" => ".mov",
        "MP4 / M4A" => ".mp4",
        "WAV audio" => ".wav",
        "Ogg audio" => ".ogg",
        "MP3 audio" => ".mp3",
        "AMR audio" => ".amr",
        _ => head.Length >= 8 && System.Text.Encoding.ASCII.GetString(head.Slice(4, 4)) is "moov" or "mdat" or "wide" or "free" or "skip" or "pnot" ? ".mov" : null,
    };

    public bool IsImage => Kind == "image";
    /// <summary>The bubble names the file: it is not an image, or the image is not in the case, so it draws nothing.</summary>
    public bool ShowsName => !IsImage || !Exists;
    public string Kind
    {
        get
        {
            var t = MimeType ?? "";
            if (t.StartsWith("image/")) return "image";
            if (t.StartsWith("video/")) return "video";
            if (t.StartsWith("audio/")) return "audio";
            return Path.GetExtension(FullPath ?? Name).ToLowerInvariant() switch
            {
                ".jpg" or ".jpeg" or ".png" or ".gif" or ".bmp" or ".webp" or ".heic" or ".tif" or ".tiff" => "image",
                ".mp4" or ".3gp" or ".mov" or ".mkv" or ".webm" or ".avi" => "video",
                ".mp3" or ".m4a" or ".aac" or ".amr" or ".ogg" or ".opus" or ".wav" => "audio",
                _ => "file",
            };
        }
    }
}

/// <summary>Resolves media cells (a media ref id, or a JSON list of them) through _lava_media_info.</summary>
public sealed class MediaResolver(CaseSession session)
{
    string[]? _audio;

    public static IReadOnlyList<string> RefIds(object? cell)
    {
        if (cell is not string s || string.IsNullOrWhiteSpace(s)) return [];
        s = s.Trim();
        if (s.StartsWith('['))
            try { return JsonSerializer.Deserialize<List<JsonElement>>(s)!.Select(e => e.ToString()).Where(x => x != "").ToList(); }
            catch (JsonException) { }
        return [s];
    }

    public IReadOnlyList<MediaRef> Resolve(SqliteConnection con, object? cell) =>
        RefIds(cell).Select(id => Get(con, id)).OfType<MediaRef>().ToList();

    public MediaRef? Get(SqliteConnection con, string refId)
    {
        using var cmd = con.CreateCommand();
        cmd.CommandText = "SELECT * FROM _lava_media_info WHERE media_ref_id = @id";
        cmd.Parameters.AddWithValue("@id", refId);
        try
        {
            using var r = cmd.ExecuteReader();
            return r.Read() ? Read(r) : null;
        }
        catch (SqliteException) { return null; } // case without media tables
    }

    /// <summary>All media in the case, for the gallery.</summary>
    public IReadOnlyList<MediaRef> All(SqliteConnection con, int limit = 5000)
    {
        using var cmd = con.CreateCommand();
        cmd.CommandText = "SELECT * FROM _lava_media_info ORDER BY artifact_name, name LIMIT @l";
        cmd.Parameters.AddWithValue("@l", limit);
        var list = new List<MediaRef>();
        try
        {
            using var r = cmd.ExecuteReader();
            while (r.Read()) list.Add(Read(r));
        }
        catch (SqliteException) { }
        return list;
    }

    MediaRef Read(SqliteDataReader r)
    {
        string? S(string col) { var i = Ordinal(r, col); return i < 0 || r.IsDBNull(i) ? null : r.GetValue(i).ToString(); }
        var (extraction, source, embedded) = (S("extraction_path"), S("source_path"), S("is_embedded") == "1");
        // the module's reference name is optional ("" by default) and may be a label: a blank one is the device file's name,
        // or the report copy's when the module handed over bytes derived from the source (a blob, a decrypted or rendered file)
        var name = S("name");
        if (string.IsNullOrWhiteSpace(name)) name = Path.GetFileName(!embedded && !string.IsNullOrWhiteSpace(source) ? source : extraction ?? "");
        return new MediaRef(S("media_ref_id") ?? "", name, S("type"),
            source, extraction, session.ResolveInCase(extraction), S("module_name") ?? "", S("artifact_name") ?? "",
            Epoch(S("created_at")), Epoch(S("updated_at"))) { Embedded = embedded, Deferred = session.Deferred, AudioFolders = _audio ??= SilkAudio.Folders(session) };
    }

    /// <summary>Unix seconds from a stored number (milliseconds are scaled down); 0, negative or text: unknown.</summary>
    static long? Epoch(string? v) =>
        double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) && d > 0
            ? (long)(d > 1e11 ? d / 1000 : d) : null;

    static int Ordinal(SqliteDataReader r, string col)
    {
        for (int i = 0; i < r.FieldCount; i++) if (r.GetName(i) == col) return i;
        return -1;
    }
}
