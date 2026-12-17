using System.Text.Json;

namespace AleappReader.Core;

/// <summary>One column of an artifact table: SQL name, display header, LAVA type (datetime, date, media, ... or null).</summary>
public sealed record ColumnInfo(string Sql, string Display, string? Type)
{
    public bool IsDateTime => Type == "datetime";
    public bool IsMedia => Type == "media";
}

/// <summary>The conversation view an artifact declares in data_views. Column values are SQL names.</summary>
public sealed record ConversationView(
    string? Discriminator, string? LabelColumn, string? Text, string? Direction, string? SentValue,
    string? Time, string? Sender, string? SentStaticLabel, string? Media, IReadOnlyList<string> Extra)
{
    /// <summary>The words a direction column says "sent" with, when the view is read from the columns' names.</summary>
    public const string InferredSentValues = "Outgoing|Sent|Out|From Me|Yes|True|1";

    /// <summary>Whether a direction value says the message was sent: the declared value, or one of the inferred ones.</summary>
    public bool IsSent(string value) => SentValue is { } s && s.Split('|').Contains(value.Trim(), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// A conversation view read from the column names of a table of messages that declares none (Telegram, Signal…):
    /// a message text, a date, and the chat each message belongs to; the direction, sender and media when named so.
    /// Null when any of the three is missing.
    /// </summary>
    public static ConversationView? Infer(IReadOnlyList<ColumnInfo> columns)
    {
        string? Find(string pattern) => columns.FirstOrDefault(c => System.Text.RegularExpressions.Regex.IsMatch(c.Display.Trim(), pattern,
            System.Text.RegularExpressions.RegexOptions.IgnoreCase))?.Sql;
        var text = Find(@"^(message|message text|message body|text|body|content|message content)$");
        var time = columns.FirstOrDefault(c => c.IsDateTime)?.Sql;
        var chat = Find(@"^(chat|conversation|thread|dialog|room|group) ?id$") ?? Find(@"^(chat|conversation|thread|dialog|room)( name| title)?$")
                   ?? Find(@"^chat partner$");
        if (text is null || time is null || chat is null) return null;
        var direction = Find(@"^(direction|from me|is from me|is outgoing|outgoing|sent)$");
        // A direction kept as stored, its meaning not established (WeChat iOS's Des): under each bubble, never read as sent.
        var stored = direction is null ? Find(@"^(direction|is ?incoming|is ?outgoing) \(as stored\)$") : null;
        // the sender's name, else the identifier recorded for it (WhatsApp iOS - Group Events: From JID)
        var sender = Find(@"^(sender|sender name|from|author)$") ?? Find(@"^(sender|from) ?(id|jid)$");
        // a bare Thread is also a log's execution thread (Outlook - App Version History): a chat only with someone who writes
        if (sender is null && direction is null && stored is null && Find("^thread$") == chat) return null;
        // nobody writes in a log of what happened to messages or chats (WhatsApp receipts, reactions, system events): no chat
        if (sender is null && direction is null && stored is null && Find(@"^(receipt|read|delivered|reaction|action type)\b") is not null) return null;
        return new ConversationView(chat, Find(@"^(chat|conversation|thread|dialog|room|group)( name| title)?$") ?? Find(@"^chat partner name$") ?? chat, text,
            direction, InferredSentValues, time, sender, null, columns.FirstOrDefault(c => c.IsMedia)?.Sql, stored is null ? [] : [stored]);
    }
}

/// <summary>An email table read from its column names (Gmail, HONOR Email, K-9, FairEmail, Proton…): SQL names, null when
/// the table has no such column. Time is the first date column (typed, else one named Date…).</summary>
public sealed record EmailView(string Time, string Subject, string? From, string? FromName, string? To, string? ToName, string? Cc,
    string? Bcc, string? Preview, string? Body, string? Html, string? Folder, string? Account, string? Attachments, string? Read)
{
    /// <summary>A subject, a date and a sender or recipient; null otherwise (a subject alone is a crash report's or a
    /// token's).</summary>
    public static EmailView? Infer(IReadOnlyList<ColumnInfo> columns)
    {
        string? Find(string pattern) => columns.FirstOrDefault(c => System.Text.RegularExpressions.Regex.IsMatch(c.Display.Trim(), pattern,
            System.Text.RegularExpressions.RegexOptions.IgnoreCase))?.Sql;
        var subject = Find(@"^subject( line)?$");
        var time = columns.FirstOrDefault(c => c.IsDateTime)?.Sql ?? Find(@"^date( received| sent)?$");
        // Address, Comment, To Recipients, Summary, Read?: Apple Mail's (iLEAPP mailprotect), so its folders give its accounts (Task 154)
        var from = Find(@"^(from|from address|sender|sender address|sender email|thread sender|address)$");
        var to = Find(@"^(to|to address|to recipients|recipients?|recipient address)$");
        if (subject is null || time is null || from is null && to is null) return null;
        return new EmailView(time, subject, from, Find(@"^(display name|sender name|from name|thread sender name|comment)$"), to, Find(@"^recipient name$"),
            Find(@"^(cc|cc address)$"), Find(@"^(bcc|bcc address)$"), Find(@"^(snippet|preview|message preview|summary)$"),
            Find(@"^(body|body ?\(txt\)|text body|body text|message|message body|content|text)$"), Find(@"^(body ?\(html\)|html body|html)$"),
            Find(@"^(mailbox|mailbox folder|folder|label)$"), Find(@"^(account|mail account)$"),
            Find(@"^(attachments|attachment name|attachment names)$") ?? Find(@"^(attachment|# of attachments)$"), Find(@"^(read\??|read \(flagread\)|seen)$")); // Read (flagRead): Android Email
    }
}

public sealed class ArtifactInfo
{
    /// <summary>The app (or kind of data) LEXIS files the artifact under: the category it had before ALEAPP/iLEAPP grouped
    /// them into generic ones (LegacyCategories). The analysis views group by it.</summary>
    public required string Category { get; init; }
    /// <summary>The category the report itself files it under (Messaging, Browsers, ...): Analyzed Data follows it.</summary>
    public string ReportCategory { get => _report ?? Category; init => _report = value; }
    string? _report;
    public required string Name { get; init; }
    public required string TableName { get; init; }
    public string Module { get; init; } = "";
    public string? Icon { get; init; }
    public string? SourcePath { get; init; }
    public long RecordCount { get; set; }
    public required IReadOnlyList<ColumnInfo> Columns { get; init; }
    public ConversationView? Conversation { get; set; }
    /// <summary>The chat view was read from the column names, not declared by the artifact.</summary>
    internal bool ConversationInferred { get; init; }
    public EmailView? Email { get; init; }

    public ColumnInfo? Column(string? nameOrDisplay) => nameOrDisplay is null ? null :
        Columns.FirstOrDefault(c => c.Sql == nameOrDisplay) ??
        Columns.FirstOrDefault(c => string.Equals(c.Display, nameOrDisplay, StringComparison.OrdinalIgnoreCase));

    public override string ToString() => Name;
}

/// <summary>One artifact of the run as the manifest lists it: its module (the file), the status the run gave it
/// ("Complete", "No files found", "Error") and, for a failed one, the error the run logged (filled by the Summary).</summary>
public sealed record ModuleStatus(string Name, string Status, string Artifact = "", string Error = "");

/// <summary>The _lava_data.lava manifest. Read generically: nothing here knows any artifact by name.</summary>
public sealed class LavaManifest
{
    public IReadOnlyDictionary<string, string> ParserInfo { get; private init; } = new Dictionary<string, string>();
    /// <summary>The report was made by iLEAPP (an iPhone or iPad), not ALEAPP (Android).</summary>
    public bool IsAndroid => ParserInfo.GetValueOrDefault("leapp_name")?.Contains("ALEAPP", StringComparison.OrdinalIgnoreCase) == true;
    public bool IsIos => ParserInfo.GetValueOrDefault("leapp_name")?.Contains("iLEAPP", StringComparison.OrdinalIgnoreCase) == true;
    public IReadOnlyDictionary<string, string> Params { get; private init; } = new Dictionary<string, string>();
    public string DbName { get; private init; } = "_lava_artifacts.db";
    public string ProcessingStatus { get; private init; } = "";
    public IReadOnlyList<ArtifactInfo> Artifacts { get; private set; } = [];
    IReadOnlyList<ArtifactInfo>? _report;
    /// <summary>Lists the tables LEXIS itself keeps for the case after the report's own, replacing those listed before.</summary>
    internal void SetLexisTables(IReadOnlyList<ArtifactInfo> tables) { _report ??= Artifacts; Artifacts = [.. _report, .. tables]; }
    public IReadOnlyList<ModuleStatus> Modules { get; private init; } = [];
    /// <summary>LEXIS or ALEAPP/iLEAPP, with the version: LEXIS when the report says so (parser_info.processed_with,
    /// from 1.2.4) or lists a LEXIS module (LEXIS_*, which older LEXIS reports show when one of them found data).</summary>
    public string ParsedBy
    {
        get
        {
            var leapp = $"{ParserInfo.GetValueOrDefault("leapp_name") ?? "LEAPP"} {ParserInfo.GetValueOrDefault("leapp_version")}".Trim();
            var lexis = ParserInfo.GetValueOrDefault("processed_with") == "LEXIS" || Modules.Any(m => m.Name.StartsWith("LEXIS_", StringComparison.OrdinalIgnoreCase));
            return lexis ? $"LEXIS ({leapp} with the LEXIS modules)" : leapp;
        }
    }
    /// <summary>The data source as recorded when a portable case was made (portable_case.provenance), else null.</summary>
    public IReadOnlyList<(string Group, string Name, string Value)>? FrozenProvenance { get; private init; }
    /// <summary>A portable case made with the extraction's files under Case/extraction (portable_case.file_system).</summary>
    public bool PortableFileSystem { get; private init; }
    /// <summary>The times of the extraction's files a portable case carries (portable_case.file_times), by device path:
    /// its zip records only when it was written.</summary>
    public IReadOnlyDictionary<string, ExtractionFiles.FileTimes> PortableTimes { get; private init; } = new Dictionary<string, ExtractionFiles.FileTimes>();
    public ExtractionFiles.FileTimes? CarriedTimes(string path) => PortableTimes.GetValueOrDefault(ExtractionFiles.Normalize(path));

    public IEnumerable<IGrouping<string, ArtifactInfo>> ByCategory =>
        Artifacts.GroupBy(a => a.Category).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase);

    public static LavaManifest Load(string path)
    {
        using var stream = File.OpenRead(path);
        using var doc = JsonDocument.Parse(stream);
        return Parse(doc.RootElement);
    }

    public static LavaManifest Parse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Not a LAVA manifest: its root is not a JSON object.");
        var parser = root.TryGetProperty("parser_info", out var pi) ? Flatten(pi) : new Dictionary<string, string>();
        // the earlier categories of the version that made the report (none when the report does not say which)
        var leapp = parser.GetValueOrDefault("leapp_name") ?? "";
        var core = leapp.Contains("ALEAPP", StringComparison.OrdinalIgnoreCase) ? "aleapp"
            : leapp.Contains("iLEAPP", StringComparison.OrdinalIgnoreCase) ? "ileapp" : null;
        var artifacts = new List<ArtifactInfo>();
        if (root.TryGetProperty("artifacts", out var cats) && cats.ValueKind == JsonValueKind.Object)
            foreach (var cat in cats.EnumerateObject())
                if (cat.Value.ValueKind == JsonValueKind.Array)
                    foreach (var a in cat.Value.EnumerateArray())
                        if (ParseArtifact(cat.Name, a, core) is { } art) artifacts.Add(art);
        // A table without a declared chat view, read from the database a declared chat of its category already shows
        // (WhatsApp's receipts per recipient and system events, iOS group events): its rows are in those chats, so it is a
        // table, not a second chat.
        static IEnumerable<string> Files(ArtifactInfo a) => (a.SourcePath ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(f => $"{a.Category}\n{Path.GetFileName(f.Replace('\\', '/'))}".ToUpperInvariant());
        var shown = artifacts.Where(a => a.Conversation is not null && !a.ConversationInferred).SelectMany(Files).ToHashSet();
        foreach (var a in artifacts.Where(a => a.ConversationInferred && Files(a).Any(shown.Contains)))
            a.Conversation = null;

        var modules = new List<ModuleStatus>();
        if (root.TryGetProperty("modules", out var mods) && mods.ValueKind == JsonValueKind.Array)
            foreach (var m in mods.EnumerateArray())
                modules.Add(new ModuleStatus(Str(m, "module_name") ?? "", Str(m, "module_status") ?? "", Str(m, "artifact_name") ?? ""));

        var prms = new Dictionary<string, string>();
        foreach (var p in root.EnumerateObject())
            if (p.Name.StartsWith("param_") && p.Value.ValueKind != JsonValueKind.Null)
                prms[p.Name["param_".Length..]] = p.Value.ToString();

        return new LavaManifest
        {
            ParserInfo = parser,
            Params = prms,
            DbName = Str(root, "lava_db_name") ?? "_lava_artifacts.db",
            ProcessingStatus = Str(root, "processing_status") ?? "",
            Artifacts = artifacts,
            Modules = modules,
            FrozenProvenance = root.TryGetProperty("portable_case", out var pc) && pc.ValueKind == JsonValueKind.Object &&
                               pc.TryGetProperty("provenance", out var pv) && pv.ValueKind == JsonValueKind.Array
                ? pv.EnumerateArray().Select(x => (Str(x, "group") ?? "", Str(x, "name") ?? "", Str(x, "value") ?? "")).ToList()
                : null,
            PortableFileSystem = root.TryGetProperty("portable_case", out var pc2) && pc2.ValueKind == JsonValueKind.Object &&
                                 pc2.TryGetProperty("file_system", out var fs) && fs.ValueKind == JsonValueKind.Object,
            PortableTimes = root.TryGetProperty("portable_case", out var pc3) && pc3.ValueKind == JsonValueKind.Object &&
                            pc3.TryGetProperty("file_times", out var ft) && ft.ValueKind == JsonValueKind.Object ? ParseTimes(ft)
                : new Dictionary<string, ExtractionFiles.FileTimes>(),
        };
    }

    static Dictionary<string, ExtractionFiles.FileTimes> ParseTimes(JsonElement times)
    {
        var all = new Dictionary<string, ExtractionFiles.FileTimes>(StringComparer.Ordinal);
        foreach (var p in times.EnumerateObject())
            try { if (p.Value.Deserialize<ExtractionFiles.FileTimes>(ExtractionFiles.TimesJson) is { } t) all[ExtractionFiles.Normalize(p.Name)] = t; }
            catch (JsonException) { } // one unreadable entry costs that file its times, not the case
        return all;
    }

    static ArtifactInfo? ParseArtifact(string category, JsonElement a, string? core)
    {
        var table = Str(a, "tablename");
        if (string.IsNullOrEmpty(table)) return null;
        var module = Str(a, "module") ?? "";
        var name = Str(a, "name") ?? table;

        var types = new Dictionary<string, string>();
        if (a.TryGetProperty("object_columns", out var oc) && oc.ValueKind == JsonValueKind.Array)
            foreach (var o in oc.EnumerateArray())
                if (Str(o, "name") is { } n && Str(o, "type") is { } t) types[n] = t;

        var columns = new List<ColumnInfo>();
        if (a.TryGetProperty("column_map", out var cm) && cm.ValueKind == JsonValueKind.Object)
            foreach (var c in cm.EnumerateObject())  // document order == header order
                columns.Add(new ColumnInfo(c.Name, c.Value.ToString(), types.GetValueOrDefault(c.Name)));

        ConversationView? conv = null;
        if (a.TryGetProperty("data_views", out var dv) && dv.ValueKind == JsonValueKind.Object &&
            (dv.TryGetProperty("conversation", out var cv) || dv.TryGetProperty("chat", out cv)) &&
            cv.ValueKind == JsonValueKind.Object)
        {
            var extra = cv.TryGetProperty("extraColumns", out var ex) && ex.ValueKind == JsonValueKind.Array
                ? ex.EnumerateArray().Select(e => e.ToString()).ToList() : [];
            conv = new ConversationView(
                Str(cv, "conversationDiscriminatorColumn") ?? Str(cv, "threadDiscriminatorColumn"),
                Str(cv, "conversationLabelColumn") ?? Str(cv, "threadLabelColumn"),
                Str(cv, "textColumn"), Str(cv, "directionColumn"), Str(cv, "directionSentValue"),
                Str(cv, "timeColumn"), Str(cv, "senderColumn"), Str(cv, "sentMessageStaticLabel"),
                Str(cv, "mediaColumn"), extra);
        }

        var email = EmailView.Infer(columns);
        return new ArtifactInfo
        {
            Category = LegacyCategories.Of(core, table, module, name, category),
            ReportCategory = category,
            Name = name,
            TableName = table,
            Module = module,
            Icon = Str(a, "artifact_icon"),
            SourcePath = Str(a, "source_path"),
            RecordCount = a.TryGetProperty("record_count", out var rc) && rc.ValueKind == JsonValueKind.Number && rc.TryGetInt64(out var n2) ? n2 : 0,
            Columns = columns,
            Conversation = conv ?? (email is null ? ConversationView.Infer(columns) : null), // a mail's thread is not a chat
            ConversationInferred = conv is null,
            Email = email,
        };
    }

    static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null
            ? v.ToString() : null;

    static Dictionary<string, string> Flatten(JsonElement e) =>
        e.ValueKind != JsonValueKind.Object ? [] :
        e.EnumerateObject().Where(p => p.Value.ValueKind != JsonValueKind.Null)
            .ToDictionary(p => p.Name, p => p.Value.ToString());
}
