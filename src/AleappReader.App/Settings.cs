using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AleappReader.App;

/// <summary>Per-user preferences in %APPDATA%\AleappReader\settings.json.</summary>
public sealed class Settings
{
    static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AleappReader", "settings.json");

    public string? LastOutputDir { get; set; }
    /// <summary>The processing window's choice: hash every file the modules read, and with which algorithm (MD5, SHA-1,
    /// SHA-256). Off by default: it makes the analysis slower; the files' times are recorded either way.</summary>
    public bool HashFiles { get; set; }
    public string HashAlgorithm { get; set; } = "MD5";
    /// <summary>The processing window's choice: pack the report as a checked archive (name.zip) and remove the folder.</summary>
    public bool CreateArchive { get; set; }
    /// <summary>The processing window's choice: the census of the stores no module reads made right after the parsing (kept
    /// beside the report, so also in its archive); off, it is made in the background when the case first opens. On by default.</summary>
    public bool CensusAfterParsing { get; set; } = true;
    /// <summary>LEXIS-errors.log with the exception text (where in the code it failed) and the processing log; off: only
    /// what failed and the exception's message. On by default (dec-2026-11-23-log-errori, Task 103).</summary>
    public bool DetailedErrorLog { get; set; } = true;
    /// <summary>When a case opens, its audio not yet transcribed is transcribed in the background by whisper.cpp (on this
    /// machine, nothing leaves it). Off by default: it takes time and power; a transcription already there is never redone
    /// (Task 102). Offered only while whisper.cpp is set up and has its model.</summary>
    public bool BackgroundTranscription { get; set; }
    public string TimeZoneId { get; set; } = "UTC";
    /// <summary>The interface language (en, it, de, fr), read at startup.</summary>
    public string Language { get; set; } = "en";
    /// <summary>The look: "classic" (LEXIS's own, the default) or "modern" (Windows 11's Fluent controls), read at startup.</summary>
    public string Theme { get; set; } = "classic";
    /// <summary>The modern look's "light" or "dark"; Classic has only its own.</summary>
    public string ThemeMode { get; set; } = "light";
    /// <summary>How the dates LEXIS shows are written: dd/MM/yyyy or yyyy-MM-dd, read at startup.</summary>
    public string DateFormat { get; set; } = "dd/MM/yyyy";
    /// <summary>Task 143: the size of the text and of the whole interface, in percent (100-200), and of the icons, larger
    /// still (100-200): drawn as vectors at that size, so as sharp as at 100 %.</summary>
    public int TextScale { get; set; } = 100;
    public int IconScale { get; set; } = 100;
    /// <summary>The map's background: "online", "none" or an offline map's id. Null until chosen: then the first offline
    /// map, or none while there is none (Core.OfflineMaps.Chosen), and the map asks which background to use.</summary>
    public string? MapBackground { get; set; }
    /// <summary>The offline maps, written only by the offline maps window (<see cref="Save"/> with maps).</summary>
    [JsonConverter(typeof(MapsPart))]
    public List<Core.OfflineMap> OfflineMaps { get; set; } = [];
    /// <summary>Activities (shops, businesses, services) drawn on the offline map: the map's Activities switch, on until turned off.</summary>
    public bool MapPois { get; set; } = true;
    /// <summary>The OpenStreetMap .osm.pbf the map's estimated routes are computed on (Core.EstimatedRoutes), read on this
    /// computer; chosen by the examiner, null until then.</summary>
    public string? OsmRoutingFile { get; set; }
    public List<string> RecentCases { get; set; } = [];
    /// <summary>Personal default tier per COE kind (CoeLayout keys), set from a COE's Types panel: version 1 of every new COE
    /// starts from it (spec §5); a kind not listed keeps the catalogue's tier.</summary>
    public Dictionary<string, Core.Coe.CoeTier> CoeTiers { get; set; } = [];
    /// <summary>Personal default rules of a new COE, set with its tiers; null: the built-in defaults (CoeRuleSet.Default).</summary>
    public Core.Coe.CoeRuleSet? CoeRules { get; set; }
    /// <summary>Shows Data by application (each app's user data and technical data) beside the macro categories, on until
    /// turned off. It replaces GroupByApp, which every save wrote false, so a choice could not be told from the default.</summary>
    public bool ShowApps { get; set; } = true;
    /// <summary>Analyzed Data grouped as the report groups it (ALEAPP/iLEAPP's categories › artifact) instead of LEXIS's
    /// groups; only Analyzed Data, every other view keeps LEXIS's.</summary>
    public bool LeappGroups { get; set; }
    /// <summary>Every view opened from the tree in one tab, its view swapped for the next.</summary>
    public bool SingleNavigationTab { get; set; } = true;
    /// <summary>One tab for each group of the tree (Analyzed Data › Calls), swapping its view for the next of that group.</summary>
    public bool NavigationGroupTabs { get; set; }
    /// <summary>Tags offered in menus, in order, and their keyboard shortcuts ("Ctrl+1").</summary>
    public List<string> Tags { get; set; } = [.. Core.TagStore.DefaultTags];
    public Dictionary<string, string> TagShortcuts { get; set; } =
        Core.TagStore.DefaultTags.Select((t, i) => (t, i)).ToDictionary(x => x.t, x => $"Ctrl+{x.i + 1}");

    /// <summary>The main window as the examiner left it: null until then (it opens maximized).</summary>
    [JsonConverter(typeof(WindowPart))]
    public WindowLayout? Window { get; set; }

    /// <summary>AI providers, roles and prompts; AI stays off until enabled.</summary>
    [JsonConverter(typeof(AiPart))]
    public AiSettings Ai { get; set; } = new();
    /// <summary>OCR, run on request: the Tesseract languages, the Windows OCR language and the limits of a file read.</summary>
    public OcrSettings Ocr { get; set; } = new();
    /// <summary>The LE licence (Tools › LE plugins), its JSON protected with DPAPI for this Windows user; written only by the
    /// Plugins window (Save(le: true)).</summary>
    public string? LeLicence { get; set; }

    static readonly byte[] LeEntropy = "LEXIS LE licence"u8.ToArray();

    public string? LeLicenceJson()
    {
        if (string.IsNullOrEmpty(LeLicence)) return null;
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(LeLicence), LeEntropy, DataProtectionScope.CurrentUser)); }
        catch (Exception e) when (e is CryptographicException or FormatException) { return null; } // another user's or damaged: as if none
    }

    public void SetLeLicence(string? json) => LeLicence = json is null ? null
        : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(json), LeEntropy, DataProtectionScope.CurrentUser));

    public static Settings Current { get; } = Load();

    /// <summary>The file on disk could not be read at start (damaged, or held by another program): this LEXIS runs on the
    /// defaults, and the first save copies that file to settings.json.<date>.bak before writing over it.</summary>
    static bool _unread;

    static Settings Load()
    {
        for (var i = 0; ; i++) // another LEXIS moving its copy in at this moment: a few tries before the defaults
            try { return File.Exists(FilePath) ? JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings() : new Settings(); }
            catch (IOException) when (i < 4) { Thread.Sleep(50); }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { _unread = true; return new Settings(); }
    }

    /// <summary>Writes the settings. The AI part is written only by the AI settings (<paramref name="ai"/>), the offline
    /// maps only by their window (<paramref name="maps"/>). Any other save keeps those parts as they are on disk, so a
    /// second LEXIS window cannot, by saving its recent cases or layout, turn AI back on after it was turned off, or drop
    /// a map added in another window. The LE licence is written only by the Plugins window (<paramref name="le"/>), the
    /// last output folder only by the processing window (<paramref name="output"/>): another LEXIS running beside this one
    /// does not put back its older folder.</summary>
    public void Save(bool ai = false, bool maps = false, bool le = false, bool output = false)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var node = JsonSerializer.SerializeToNode(this)!;
            try
            {
                using var disk = JsonDocument.Parse(File.Exists(FilePath) ? File.ReadAllText(FilePath) : "{}");
                if (!ai) Keep(node, disk, "Ai", AiOf);
                if (!maps) Keep(node, disk, "OfflineMaps", Maps);
                if (!le) Keep(node, disk, "LeLicence", e => e.ValueKind == JsonValueKind.String ? e.GetString() : null);
                if (!output && disk.RootElement.TryGetProperty("LastOutputDir", out _))
                    Keep(node, disk, "LastOutputDir", e => e.ValueKind == JsonValueKind.String ? e.GetString() : null);
            }
            catch (JsonException) { } // not JSON (Load gave the defaults): written anew from what this LEXIS holds
            // written beside and moved over: a save cut short, or two windows saving at once, never leave half a file
            // the examiner's file, kept under its own name (an earlier copy is not overwritten)
            if (_unread && File.Exists(FilePath)) File.Copy(FilePath, $"{FilePath}.{DateTime.Now:yyyyMMdd-HHmmss}.bak", true);
            _unread = false;
            var part = FilePath + "." + Environment.ProcessId + ".part";
            try
            {
                File.WriteAllText(part, node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                for (var i = 0; ; i++) // another LEXIS moving its own copy in at this moment: a few tries, not a lost save
                    try { File.Move(part, FilePath, true); break; }
                    catch (IOException) when (i < 9) { Thread.Sleep(100); }
            }
            finally { if (File.Exists(part)) File.Delete(part); }
        }
        // not saved: this LEXIS keeps the settings in memory and the next save writes them all; said in the error log
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException)
        {
            ErrorLog.Write("Settings not saved", FilePath, e);
        }
    }

    /// <summary>Puts the part as it is on disk into <paramref name="node"/>, word for word: also one this LEXIS cannot read
    /// (a newer one wrote it: Load took its default), and null. A key written twice gives its last value, the one Load
    /// takes. A part that cannot be written again (a lone surrogate another tool wrote) is written as Load reads it
    /// (<paramref name="read"/>), not as this window holds it.</summary>
    static void Keep<T>(System.Text.Json.Nodes.JsonNode node, JsonDocument disk, string key, Func<JsonElement, T> read)
    {
        if (OnDisk(disk, key) is not { } v) return;
        try
        {
            var part = System.Text.Json.Nodes.JsonNode.Parse(v.GetRawText());
            part?.ToJsonString();
            node[key] = part;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentException) { node[key] = JsonSerializer.SerializeToNode(read(v)); }
    }

    static JsonElement? OnDisk(JsonDocument d, string key) =>
        d.RootElement.ValueKind == JsonValueKind.Object && d.RootElement.TryGetProperty(key, out var v) ? v : null;

    /// <summary>Takes the offline maps as saved: another LEXIS window may have added or deleted one since this one started.</summary>
    public void ReloadMaps()
    {
        try
        {
            using var disk = JsonDocument.Parse(File.ReadAllText(FilePath));
            if (OnDisk(disk, "OfflineMaps") is { } m) OfflineMaps = Maps(m);
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
    }

    /// <summary>A value this LEXIS can read and write again; null when it cannot (a newer LEXIS wrote it, an edit, a lone
    /// surrogate or a number too large that every later save would fail on).</summary>
    static T? Readable<T>(JsonElement e) where T : class
    {
        try
        {
            var v = e.Deserialize<T>();
            if (v is not null) JsonSerializer.Serialize(v);
            return v;
        }
        catch (Exception x) when (x is JsonException or InvalidOperationException or ArgumentException) { return null; }
    }

    /// <summary>The offline maps read one by one: an entry this LEXIS cannot read, or one an edit left incomplete, costs
    /// that entry, not the others.</summary>
    static List<Core.OfflineMap> Maps(JsonElement e) =>
        Core.OfflineMaps.Usable(e.ValueKind == JsonValueKind.Array ? e.EnumerateArray().Select(Readable<Core.OfflineMap>) : null);

    /// <summary>A part of the settings read on its own (the AI part, the offline maps, the layout), so one this LEXIS
    /// cannot read costs that part, not the language and the cases. Null goes to <c>read</c> too.</summary>
    abstract class Part<T>(Func<JsonElement, T> read) : JsonConverter<T>
    {
        public override bool HandleNull => true;

        public override T Read(ref Utf8JsonReader r, Type t, JsonSerializerOptions o)
        {
            using var d = JsonDocument.ParseValue(ref r);
            return read(d.RootElement);
        }

        public override void Write(Utf8JsonWriter w, T v, JsonSerializerOptions o) => JsonSerializer.Serialize(w, v, o);
    }

    static AiSettings AiOf(JsonElement e) => Readable<AiSettings>(e) ?? new();

    sealed class AiPart() : Part<AiSettings>(AiOf);
    sealed class MapsPart() : Part<List<Core.OfflineMap>>(Maps);
    /// <summary>A layout with a size that cannot be written again (1e400 reads as infinity) is none: kept, it would stop
    /// every save.</summary>
    sealed class WindowPart() : Part<WindowLayout?>(Readable<WindowLayout>);

    public sealed record WindowLayout(double Left, double Top, double Width, double Height, bool Maximized, double TreeWidth, double DetailsWidth);

    /// <summary>The last output folder as saved by any LEXIS, this one or another running beside it.</summary>
    public static string? LastOutputDirSaved()
    {
        try
        {
            using var d = JsonDocument.Parse(File.ReadAllText(FilePath));
            return d.RootElement.TryGetProperty("LastOutputDir", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : Current.LastOutputDir;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return Current.LastOutputDir; }
    }

    /// <summary>The case on top of the recent ones; those another LEXIS added meanwhile are kept after this one's.</summary>
    public void AddRecent(string path)
    {
        try
        {
            using var d = JsonDocument.Parse(File.ReadAllText(FilePath));
            if (d.RootElement.TryGetProperty("RecentCases", out var r) && r.ValueKind == JsonValueKind.Array)
                foreach (var s in r.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!))
                    if (!RecentCases.Contains(s)) RecentCases.Add(s);
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
        RecentCases.Remove(path);
        RecentCases.Insert(0, path);
        if (RecentCases.Count > 10) RecentCases.RemoveRange(10, RecentCases.Count - 10);
        Save();
    }
}

/// <summary>The palettes in Themes/: one per choice of <see cref="Settings.Theme"/> and <see cref="Settings.ThemeMode"/>.</summary>
public static class Themes
{
    public const string Classic = "Classic", ModernLight = "ModernLight", ModernDark = "ModernDark";

    /// <summary>The palette of a choice; anything else (an older or edited settings file) is Classic.</summary>
    public static string Palette(string? theme, string? mode) =>
        !string.Equals(theme, "modern", StringComparison.OrdinalIgnoreCase) ? Classic
        : string.Equals(mode, "dark", StringComparison.OrdinalIgnoreCase) ? ModernDark : ModernLight;
}

public sealed class OcrSettings
{
    public List<string> Languages { get; set; } = ["eng", "ita"];
    /// <summary>A language Windows can read (e.g. it-IT); empty: the first of the user's languages it can.</summary>
    public string WindowsLanguage { get; set; } = "";
    public int MaxMegabytes { get; set; } = 20;
    public int MaxPages { get; set; } = 200;
    /// <summary>When a case opens, Tesseract reads in the background the pictures and PDFs of its extraction not yet read
    /// (within <see cref="MaxMegabytes"/>). Off by default (Task 102).</summary>
    public bool AutoOcr { get; set; }
}
