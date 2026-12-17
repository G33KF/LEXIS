using System.Globalization;

namespace AleappReader.Core.Coe;

/// <summary>A fact about the file a COE is on: a heading (Epoch and Ref null, IsHeading), where it is saved, the app that holds
/// it, how it was made, its embedded metadata, its dates on the device, a message that carried it.</summary>
public sealed record CoeFact(string Section, string Text, long? Epoch = null, CoeRef? Ref = null, bool IsHeading = false)
{
    /// <summary>A visually similar image (Task 84): the device, the media reference and the distance of the perceptual hashes.</summary>
    public CoeImage? Image { get; init; }
}

/// <summary>An image of a device (<see cref="MediaRef.RefId"/>) whose perceptual hash is <paramref name="Distance"/> bits of 64
/// from the anchor's image (<paramref name="AnchorDevice"/>, <paramref name="AnchorRefId"/>), shown beside it.</summary>
public sealed record CoeImage(int Device, string RefId, int Distance, int AnchorDevice, string AnchorRefId);

/// <summary>The origin of a file: its facts, the device times that are anchor times of the COE (created, modified on the
/// device), and per device the apps that tie an event to it (the folder's app, the camera, the apps that carried it).</summary>
public sealed record CoeFileOrigin(IReadOnlyList<CoeFact> Facts, IReadOnlyList<long> Times, IReadOnlyDictionary<int, IReadOnlySet<string>> Apps);

/// <summary>Where a file a COE is on comes from and where it went (segnalazioni Task 45): read from the files a File anchor
/// follows (its "r:device:ref" keys), the chosen one first, then the copies with the same content.</summary>
public static class CoeProvenance
{
    public static string OriginSection => Loc.T("Origin");
    public static string WentSection => Loc.T("Where it went");

    public static CoeFileOrigin Of(IReadOnlyList<CaseSession> sessions, CoeAnchor file, CancellationToken ct = default)
    {
        var (facts, times, apps) = (new List<CoeFact>(), new List<long>(), new Dictionary<int, IReadOnlySet<string>>());
        var first = true;
        (int Device, MediaRef Ref)? anchor = null;
        var followed = new HashSet<(int, string)>();
        // the keys in the anchor's order: the chosen file's device first
        foreach (var g in file.Keys.Where(k => k.StartsWith("r:", StringComparison.Ordinal)).Select(k => k.Split(':', 3))
                     .Where(p => p.Length == 3 && int.TryParse(p[1], NumberStyles.None, CultureInfo.InvariantCulture, out _))
                     .GroupBy(p => int.Parse(p[1], CultureInfo.InvariantCulture)))
        {
            var d = g.Key;
            if (d < 0 || d >= sessions.Count) continue;
            var order = g.Select(p => p[2]).ToList();
            using var con = sessions[d].OpenDb();
            var refs = new MediaResolver(sessions[d]).All(con, int.MaxValue).Where(m => order.Contains(m.RefId)).ToList();
            if (refs.Count == 0) continue;
            foreach (var r in refs) followed.Add((d, r.RefId));
            anchor ??= refs.OrderBy(m => order.IndexOf(m.RefId)).Where(m => m.IsImage && m.Exists).Select(m => ((int, MediaRef)?)(d, m)).FirstOrDefault();
            var photos = MediaOrigin.Photos(con, sessions[d].Manifest.Artifacts);
            var library = MediaOrigin.Library(con, sessions[d].Manifest.Artifacts);
            var uses = MediaUses.Build(con, sessions[d].Manifest, ct);
            var tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            apps[d] = tokens;
            foreach (var f in refs.GroupBy(m => m.ExtractionPath ?? m.RefId).OrderBy(x => x.Min(m => order.IndexOf(m.RefId))))
            {
                ct.ThrowIfCancellationRequested();
                Describe(d, [.. f], first, photos, library, uses, facts, times, tokens);
                first = false;
            }
        }
        if (anchor is { } a && PerceptualHash.Decode is { } decode) facts.AddRange(Similar(sessions, a.Device, a.Ref, followed, decode, ct));
        return new CoeFileOrigin(facts, [.. times.Distinct().Order()], apps);
    }

    public static string SimilarSection => Loc.T("Visually similar images");
    public const int SimilarListed = 20;

    /// <summary>The images of the case whose perceptual hash is within <see cref="PerceptualHash.SimilarMax"/> bits of the
    /// anchor's, nearest first (Task 84): a re-encoded, resized or retouched version, never said to be the same file; the files
    /// the anchor already follows and those with the same SHA-256 (its copies) are left out.</summary>
    static List<CoeFact> Similar(IReadOnlyList<CaseSession> sessions, int device, MediaRef anchor, HashSet<(int, string)> followed,
        Func<Stream, byte[]?> decode, CancellationToken ct)
    {
        var mine = PerceptualHash.Cached(sessions[device], anchor, decode);
        if (mine is null) return [];
        var near = new List<(int Device, MediaRef Ref, int Distance)>();
        for (var d = 0; d < sessions.Count; d++)
        {
            using var con = sessions[d].OpenDb();
            var hashes = PerceptualHash.Store(sessions[d]);
            foreach (var m in new MediaResolver(sessions[d]).All(con, int.MaxValue).Where(m => m.IsImage && m.Exists).DistinctBy(m => m.FullPath))
            {
                ct.ThrowIfCancellationRequested();
                if (followed.Contains((d, m.RefId)) || hashes.Of(m, decode) is not { } h) continue;
                if (PerceptualHash.Distance(mine.Value, h) is var dist and <= PerceptualHash.SimilarMax) near.Add((d, m, dist));
            }
            hashes.Save();
        }
        string? sha = null;
        string Sha(MediaRef m) { using var s = m.OpenRead(); return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(s)); }
        var facts = new List<CoeFact>();
        var more = 0;
        foreach (var (d, m, dist) in near.OrderBy(n => n.Distance).ThenBy(n => n.Device))
        {
            sha ??= Sha(anchor);
            if (Sha(m) == sha) continue;
            if (facts.Count == SimilarListed) { more++; continue; }
            facts.Add(new(SimilarSection, Loc.T("Visually similar, distance {0} of 64 bits, not the same file: {1}", dist,
                m.SourcePath ?? m.ExtractionPath ?? m.Name), m.Created) { Image = new CoeImage(d, m.RefId, dist, device, anchor.RefId) });
        }
        if (more > 0) facts.Add(new(SimilarSection, Loc.T("… and {0} more visually similar images.", more)));
        return facts;
    }

    /// <summary>The token an app is matched by in an event's app: "WhatsApp" for com.whatsapp, else the package or name itself.</summary>
    public static string Token(string app) => (MediaOrigin.AppName(app) ?? app).Trim();

    /// <summary>The names of MediaMetadata's summary, in the interface's language.</summary>
    static string Label(string name) => name switch
    {
        "Date taken (camera clock)" => Loc.T("Date taken (camera clock)"),
        "Camera" => Loc.T("Camera"),
        "Software" => Loc.T("Software"),
        "GPS position" => Loc.T("GPS position"),
        "Created (movie header, UTC)" => Loc.T("Created (movie header, UTC)"),
        "Duration" => Loc.T("Duration"),
        _ => name,
    };

    /// <summary>A Photos library record of the file (Task 84) as a fact, null for a state that says nothing (code 0).</summary>
    public static string? LibraryText(MediaOrigin.LibraryFact f) => f.Header switch
    {
        "zAsset-Added Date" => Loc.T("Added to the photo library"),
        "zAsset-Modification Date" => Loc.T("Modified in the photo library"),
        "zAsset-Last Shared Date" => Loc.T("Last shared from the photo library"),
        "zAsset-Trashed Date" => Loc.T("Moved to Recently Deleted in the photo library"),
        "zAddAssetAttr- Imported by Bundle Identifier" or "zAddAssetAttr- Imported By Display Name" or "zAddAssetAttr- Creator Bundle ID"
            => Loc.T("Saved to the photo library by: {0}", f.Value ?? ""),
        "zAsset-Saved Asset Type" => Loc.T("Photo library record type, as stored: {0}", f.Value ?? ""),
        "zAsset-Syndication State" when f.Value?.StartsWith("0-", StringComparison.Ordinal) == false
            => Loc.T("Shared with You state, as stored: {0}", f.Value),
        "zAsset-Visibility State" when f.Value?.StartsWith("0-", StringComparison.Ordinal) == false
            => Loc.T("Visibility in the photo library, as stored: {0}", f.Value),
        _ => null,
    };

    static void Describe(int d, IReadOnlyList<MediaRef> refs, bool chosen, IReadOnlyDictionary<string, Capture> photos,
        IReadOnlyDictionary<string, List<MediaOrigin.LibraryFact>> library, Dictionary<string, List<MediaUse>> uses, List<CoeFact> facts, List<long> times, HashSet<string> tokens)
    {
        var m = refs.FirstOrDefault(r => r.SourcePath is not null) ?? refs[0];
        var path = m.SourcePath ?? m.ExtractionPath ?? m.Name;
        string O = OriginSection, W = WentSection;
        facts.Add(chosen ? new(O, m.Name, IsHeading: true) : new(W, Loc.T("Copy with the same content: {0}", m.Name), IsHeading: true));
        var sec = chosen ? O : W;
        facts.Add(new(sec, Loc.T("Saved in: {0}", path)));
        var package = MediaOrigin.Package(path);
        if (package is not null)
        {
            facts.Add(new(sec, Loc.T("App folder: {0}", MediaOrigin.AppName(package) is { } n ? $"{n} ({package})" : package)));
            tokens.Add(Token(package));
        }
        var recorders = refs.Select(r => r.Artifact).Where(a => a != "").Distinct(StringComparer.Ordinal).ToList();
        if (recorders.Count > 0) facts.Add(new(sec, Loc.T("Recorded by: {0}", string.Join(", ", recorders))));
        switch (MediaOrigin.CaptureOf(path, photos))
        {
            case Capture.Camera: facts.Add(new(sec, Loc.T("Made with: the camera"))); tokens.Add("camera"); break;
            case Capture.Screenshot: facts.Add(new(sec, Loc.T("Made as: a screenshot or screen recording"))); tokens.Add("screenshot"); break;
            default:
                if (MediaOrigin.IsSystem(path)) facts.Add(new(sec, Loc.T("Shipped with the system or an app")));
                else if (MediaOrigin.IsCache(path)) facts.Add(new(sec, Loc.T("In a cache or temporary folder")));
                else if (MediaOrigin.IsGallery(path)) facts.Add(new(sec, Loc.T("In the phone's gallery")));
                break;
        }
        if (m.Exists)
            try
            {
                using var s = m.OpenRead();
                foreach (var t in MediaMetadata.Read(s).Where(t => t.Group == "Summary")) facts.Add(new(sec, $"{Label(t.Name)}: {t.Value}"));
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                facts.Add(new(sec, Loc.T("Embedded metadata not readable: {0}", e.Message)));
            }
        else facts.Add(new(sec, Loc.T("The file is not in the report: its content and metadata cannot be read.")));
        if (m.Created is > 0 and var c) { facts.Add(new(sec, Loc.T("Created on the device (file system)"), c)); times.Add(c); }
        if (m.Modified is > 0 and var mod && mod != m.Created) { facts.Add(new(sec, Loc.T("Modified on the device (file system)"), mod)); times.Add(mod); }
        foreach (var lf in MediaOrigin.LibraryKey(path) is { } key ? library.GetValueOrDefault(key) ?? [] : [])
        {
            if (LibraryText(lf) is not { } text) continue;
            facts.Add(new(sec, text, lf.Epoch, new CoeRef(d, lf.Table, lf.RowId, null)));
            if (lf.Epoch is { } e) times.Add(e);
            else if (lf.Header.Contains("Imported", StringComparison.Ordinal) || lf.Header.Contains("Creator", StringComparison.Ordinal))
                tokens.Add(Token(lf.Value!));
        }
        foreach (var u in refs.SelectMany(r => uses.GetValueOrDefault(r.RefId) ?? []).DistinctBy(u => (u.Artifact.TableName, u.RowId)).OrderBy(u => u.Epoch ?? long.MaxValue))
        {
            var chat = u.Chat != "" ? u.Chat : u.Artifact.Name;
            var text = u.Sent switch
            {
                true => Loc.T("Sent in {0}", chat),
                false => u.Sender != "" ? Loc.T("Received in {0} from {1}", chat, u.Sender) : Loc.T("Received in {0}", chat),
                null => Loc.T("In the conversation {0}", chat),
            };
            facts.Add(new(W, $"{text} ({u.Artifact.Name})", u.Epoch, new CoeRef(d, u.Artifact.TableName, u.RowId, null)));
            tokens.Add(Token(u.Artifact.Name.Split(" - ")[0]));
        }
    }
}
