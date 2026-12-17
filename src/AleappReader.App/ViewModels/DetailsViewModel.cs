using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AleappReader.Core;

namespace AleappReader.App.ViewModels;

/// <summary>One name/value line of the details pane; a Header line starts a section and has no value. An AI line
/// carries its provenance (<paramref name="Ai"/>: model, provider, when) and is shown apart, in italics.</summary>
public sealed record Field(string Name, string Value, bool Header = false, string? Ai = null)
{
    /// <summary>Tooltip: an AI line's provenance, or for a bare number what it reads as under each timestamp epoch.</summary>
    public string? Timestamps => Header ? null : Ai is not null ? Ai + "\n" + AiViewModel.Caveat : ValueFormatter.TimestampCandidates(Value);
    public bool IsAi => Ai is not null;
    /// <summary>A date written as text, read in the display zone (see <see cref="ValueFormatter.DateReading"/>).</summary>
    public string? Reading => Header || IsAi ? null : ValueFormatter.DateReading(Value);
    /// <summary>The value as stored, when it can hold more than its text shows (a BLOB).</summary>
    public object? Raw { get; init; }
    /// <summary>The message's translation, written in by the examiner (manual translations on).</summary>
    public bool IsTranslation { get; init; }
    /// <summary>JSON, XML, plist, HTML or BLOB when the value holds structured data that opens as a tree.</summary>
    public string? Kind => Header || IsAi ? null : StructuredValue.Kind(Raw ?? Value);
    /// <summary>The structured value decoded as a tree, or a line saying it does not decode; read only when shown.</summary>
    public IReadOnlyList<object> Decoded => Kind is { } k && StructuredValue.Parse(Raw ?? Value, k) is { } tree ? [tree]
        : [Core.Loc.T("It does not decode as {0} (damaged or cut short): the value stays as stored.", Kind)];
}

/// <summary>One message a file was sent or received in, as the "Sent / received history" lists it.</summary>
public sealed record MediaHistoryEntry(MediaUse Use, string When, bool Copy)
{
    public string What => $"{(Use.Direction == "" ? Core.Loc.T("In a message") : Use.Direction)} · {Use.Artifact.Name}{(Copy ? " · " + Core.Loc.T("same content, other file") : "")}";
    public string Who => (Use.Sent == true ? Core.Loc.T("to {0}", Use.Chat) : Use.Sender != "" && Use.Sender != Use.Chat ? Core.Loc.T("from {0} · chat {1}", Use.Sender, Use.Chat)
        : Use.Sent == false ? Core.Loc.T("from {0}", Use.Chat) : Core.Loc.T("chat {0}", Use.Chat)) + (Use.Group ? " " + Core.Loc.T("(group)") : "");
}

/// <summary>Right pane: every field of the selected record, its media and its tag/note.</summary>
public partial class DetailsViewModel(MainViewModel main) : ObservableObject
{
    public ObservableCollection<Field> Fields { get; } = [];
    public ObservableCollection<MediaRef> Media { get; } = [];
    /// <summary>Every message the file shown was sent or received in, the earliest first (gallery).</summary>
    public ObservableCollection<MediaHistoryEntry> History { get; } = [];
    /// <summary>The first PDF among the media shown, previewed in the details (the main window shows it).</summary>
    public MediaRef? Pdf => Media.FirstOrDefault(m => IsPdf(m) && m.Exists);
    public static bool IsPdf(MediaRef m) => m.MimeType == "application/pdf"
        || Path.GetExtension(m.FullPath ?? m.Name).Equals(".pdf", StringComparison.OrdinalIgnoreCase);
    public IReadOnlyList<string> TagChoices => Settings.Current.Tags;
    public void RefreshTagChoices() => OnPropertyChanged(nameof(TagChoices));
    static string DefaultTag => Settings.Current.Tags.FirstOrDefault() ?? TagStore.DefaultTags[0];

    [ObservableProperty] private string title = "";
    [ObservableProperty] private string subtitle = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanTag))]
    [NotifyCanExecuteChangedFor(nameof(SaveTagCommand), nameof(RemoveTagCommand))]
    private (ArtifactInfo Artifact, long RowId)? tagKey;
    /// <summary>The device of the record or file shown.</summary>
    CaseSession? _s;
    [ObservableProperty] private string tag = "";
    [ObservableProperty] private string note = "";
    [ObservableProperty] private bool isTagged;
    /// <summary>The record's original HTML (an email body), shown in a sandboxed browser: no scripts, no network.</summary>
    [ObservableProperty] private string? html;

    public bool CanTag => TagKey is not null;
    /// <summary>The record behind a timeline event, opened in its artifact table by "Open record".</summary>
    [ObservableProperty] private (ArtifactInfo Artifact, long RowId)? source;

    [RelayCommand]
    void OpenSource()
    {
        if (Source is { } x) main.NavigateTo(x.Artifact, null, x.RowId);
    }

    /// <summary>One field explained by the AI, with the title and the other fields shown as its context.</summary>
    public void ExplainField(Field f)
    {
        if ((_s ?? main.Session) is not { } s) return;
        var others = string.Join("\n", Fields.Where(x => x != f && !x.Header && !x.IsAi && x.Value != "").Select(x => $"{x.Name}: {x.Value}"));
        if (others.Length > 12_000) others = others[..12_000] + "\n…";
        var about = $"Shown: {Title} · {Subtitle}\n\nThe value to explain:\n{f.Name}: {f.Raw ?? f.Value}\n\nThe other fields shown with it (context only):\n{others}";
        if (main.OpenAi(s, new AiScope($"the field \"{f.Name}\" of {Title}", [], [], about, [.. _aiKeys.Take(1).Select(k => k.Key)])) is { } vm) _ = vm.ExplainDataCommand.ExecuteAsync(null);
    }

    [RelayCommand]
    void OpenHistory(MediaHistoryEntry? e)
    {
        if (e is not null) main.NavigateTo(e.Use.Artifact, null, e.Use.RowId);
    }

    /// <summary>A timeline event: when and what happened first, then the record it comes from.</summary>
    public void ShowEvent(CaseSession s, TimelineEvent e)
    {
        ShowRecord(e.Session ?? s, e.Artifact, e.Columns, e.RowId, e.Values);
        Subtitle = $"{e.EventType} · {e.Timestamp}";
        Fields.Insert(0, new Field(Core.Loc.T("Event"), "", true));
        Fields.Insert(1, new Field(Core.Loc.T("When"), e.Timestamp));
        Fields.Insert(2, new Field(Core.Loc.T("What"), Core.Loc.T("{0} of a \"{1}\" record", e.EventType, e.Artifact.Name)));
        Fields.Insert(3, new Field(Core.Loc.T("Category"), e.Artifact.Category));
        Fields.Insert(4, new Field(Core.Loc.T("Record"), "", true));
        Source = (e.Artifact, e.RowId);
    }

    /// <summary>What the AI said about the item shown: its keys ([table#row], [media#id] with the file's name) and the
    /// item shown when they were set, so a late answer never lands on another item.</summary>
    (string Key, string? Media)[] _aiKeys = [];
    int _shown;
    /// <summary>The record's derived address, first among its fields; a message moves it into its head.</summary>
    Field? _address;
    /// <summary>The Preview line of a record that names a file the report holds no copy of (ShowRecord).</summary>
    Field? _missing;
    /// <summary>Changes whenever another item is shown: a late addition checks it before landing.</summary>
    public int Shown => _shown;

    /// <summary>The item's AI analyses, in the AI Analysis tab.</summary>
    Task AddAiAsync() => LoadAnalysesAsync();

    /// <summary>After an AI run: the analyses of the item shown, as now saved, and its summary written again when they changed.</summary>
    public void RefreshAi() { _ = LoadAnalysesAsync(ran: true); _ = RefreshOriginsAsync(); }

    public void Clear()
    {
        SaveTranslation(); // what was written for the message shown so far
        KeepNote();
        _translation = null;
        _address = null;
        _missing = null;
        _shown++;
        _aiKeys = [];
        AiWorking = false;
        _origins.Clear();
        Fields.Clear();
        Media.Clear();
        History.Clear();
        Title = Subtitle = Tag = Note = AvatarText = "";
        Avatar = null;
        TagKey = null;
        _s = null;
        Source = null;
        (_sources, HasSources) = ([], false);
        IsTagged = false;
        Html = null;
        ClearTabs();
    }

    /// <summary>A column whose header says it holds a file's name or path (not Source File, which is the database read).</summary>
    [System.Text.RegularExpressions.GeneratedRegex(@"\b(file ?name|file ?path|path to media|local path|attachment)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex FileColumn();
    /// <summary>A contact's name column (Name, Display Name, Contact Name…), for the initials of its avatar.</summary>
    [System.Text.RegularExpressions.GeneratedRegex(@"\bname\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex NameColumn();

    /// <summary>The chat, person or contact shown, drawn in the header as the chat list draws it: the picture, else the
    /// initials; AvatarText "" (no avatar) for anything else.</summary>
    [ObservableProperty] private MediaRef? avatar;
    [ObservableProperty] private string avatarText = "";

    public void ShowAvatar(string name, MediaRef? picture) => (AvatarText, Avatar) = (ConversationItem.InitialsOf(name), picture);

    /// <summary>Shows one artifact row: every column, resolved media, source path and tag.</summary>
    public void ShowRecord(CaseSession s, ArtifactInfo a, IReadOnlyList<ColumnInfo> cols, long rowId, object?[] values)
    {
        Clear();
        _s = s;
        Title = a.Name;
        Subtitle = a.Category + " · " + Core.Loc.T("record #{0}", rowId);
        var namesFile = false;
        using (var con = s.OpenDb())
        {
            var resolver = new MediaResolver(s);
            VaultOverlay? vault = null; // loaded only if a decrypted-vault ref is in view
            for (int i = 0; i < cols.Count; i++)
            {
                var (shown, stored) = (ValueFormatter.Display(values[i], cols[i]), ValueFormatter.Format(values[i], cols[i]));
                namesFile |= stored != "" && (cols[i].IsMedia || FileColumn().IsMatch(cols[i].Display));
                if (cols[i].IsMedia) // the files the cell's ref ids name, read by their names; the ids stay "as stored"
                {
                    IReadOnlyList<MediaRef> found = stored.StartsWith(VaultStore.RefPrefix, StringComparison.Ordinal)
                        ? (vault ??= VaultOverlay.Load(s)).Resolve(stored) is { } vm ? [vm] : []
                        : resolver.Resolve(con, values[i]);
                    foreach (var m in found) Media.Add(m);
                    if (found.Count > 0) shown = string.Join("\n", found.Select(m => m.FileName));
                }
                Fields.Add(new Field(cols[i].Display, cols[i].IsDateTime ? ValueFormatter.ShownValue(values[i], cols[i]) : shown) { Raw = values[i] });
                if (shown != stored) Fields.Add(new Field(cols[i].Display + " " + Core.Loc.T("(as stored)"), stored));
            }
        }
        // a record that names a file the report links to none: the missing preview is the data, not a fault
        if (namesFile && Media.Count == 0)
            Fields.Insert(0, _missing = new Field(Core.Loc.T("Preview"), Core.Loc.T("Not available: the record names a file, but the report holds no copy of it (the extraction lacks it, or the module did not find it).")));
        if (ContactDirectory.IsContacts(a))   // a contact: its photo, else the initials of its name
            ShowAvatar(Fields.FirstOrDefault(f => NameColumn().IsMatch(f.Name) && f.Value != "")?.Value ?? "", Media.FirstOrDefault(m => m.IsImage));
        AddSource(s, EvidenceOrigin.RecordedSources(a), a.Module, a.Name);
        TagKey = (a, rowId);
        _aiKeys = [(AiText.Key(a.TableName, rowId), null), .. Media.Select(m => (AiText.Key("media", m.RefId), (string?)m.Name))];
        AiWorking = _aiKeys.Any(k => AiBusy.Has(AiDb!, k.Key));
        _ = AddAiAsync();
        _ = AddMetadataAsync([.. Media]);
        _ = AddExtractionPhotosAsync(s, (a, rowId), cols, values);
        _ = ShowHtmlAsync(s, a, (a, rowId), cols, values);
        var t = s.Tags.ForTable(a.TableName).GetValueOrDefault(rowId);
        IsTagged = t is not null;
        Tag = t?.Tag ?? DefaultTag;
        Note = t?.Note ?? "";
        if (Addresses(s, g => g.KeyOf(GeoRef.Row(a, rowId)), GeoAddressColumns.Device(a, cols, values)) is { Length: > 0 } address)
            Fields.Insert(0, _address = new Field(Core.Loc.T("Address (derived)"), address));
        if (a.Email is { } mail) EmailHead(a, mail, cols, values);
    }

    /// <summary>An email read as one: subject as the title, then sender, recipients, date, folder and body, as stored, above
    /// every field of the record. The HTML body, when there is one, is rendered below (ShowHtmlAsync).</summary>
    void EmailHead(ArtifactInfo a, EmailView e, IReadOnlyList<ColumnInfo> cols, object?[] values)
    {
        string Get(string? sql)
        {
            var i = sql is null ? -1 : cols.ToList().FindIndex(c => c.Sql == sql);
            return i < 0 ? "" : cols[i].IsDateTime ? ValueFormatter.ShownValue(values[i], cols[i]) : ValueFormatter.Display(values[i], cols[i]);
        }
        string Named(string? addr, string? name) => (Get(addr), Get(name)) switch
        {
            ("", var n) => n, (var x, "") => x,
            (var x, var n) => x.Contains(n, StringComparison.OrdinalIgnoreCase) ? x : $"{n} <{x}>",
        };
        string Label(string? sql, string fallback) => cols.FirstOrDefault(c => c.Sql == sql)?.Display ?? fallback;
        if (Get(e.Subject) is { Length: > 0 } subject) Title = subject;
        Subtitle = $"{a.Category} · {a.Name}";
        Field[] head =
        [
            new(Core.Loc.T("Source app"), a.Category),
            new(Core.Loc.T("Date"), Get(e.Time)),
            new(Core.Loc.T("From"), Named(e.From, e.FromName)),
            new(Core.Loc.T("To"), Named(e.To, e.ToName)),
            new(Label(e.Cc, "Cc"), Get(e.Cc)),
            new(Label(e.Bcc, "Bcc"), Get(e.Bcc)),
            new(Core.Loc.T("Subject"), Get(e.Subject)),
            new(Label(e.Folder, "Folder"), Get(e.Folder)),
            new(Core.Loc.T("Account"), Get(e.Account)),
            new(Core.Loc.T("Attachments"), Get(e.Attachments) is "0" ? "" : Get(e.Attachments)),
            new(Core.Loc.T("Body"), Get(e.Body)),
            new(Core.Loc.T("All fields of the record"), "", true),
        ];
        int at = _address is null ? 0 : 1;
        foreach (var f in head.Where(f => f.Header || f.Value != "")) Fields.Insert(at++, f);
    }

    /// <summary>Every address saved for a position, one source per line (device, offline, online); "" when none is saved
    /// or the address base cannot be read. Never creates the base.</summary>
    static string Addresses(CaseSession s, Func<GeoStore, string?> key, string? device)
    {
        try
        {
            var store = GeoStore.For(s);
            return File.Exists(store.Path) && key(store) is { } k && store.Lookup(k) is { Count: > 0 } saved
                ? string.Join("\n", AddressLookup.Lines(device, saved).Select(l => $"{l.Source}: {l.Text}")) : "";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or Microsoft.Data.Sqlite.SqliteException or System.Text.Json.JsonException) { return ""; }
    }

    /// <summary>Photos the record names by path or file name (Photos.sqlite, MediaStore, Google Photos…) that are not
    /// in the report: found in the extraction and shown from a read-only temp copy.</summary>
    async Task AddExtractionPhotosAsync(CaseSession s, (ArtifactInfo, long) key, IReadOnlyList<ColumnInfo> cols, object?[] values)
    {
        var texts = values.Select((v, i) => cols[i].IsMedia ? null : v as string).OfType<string>().ToList();
        var named = texts.Where(t => ExtractionFiles.MediaExtensions.Contains(Path.GetExtension(t.Trim()))).ToList();
        if (named.Count == 0) return;
        // pictures, videos and audio, so they can be seen and played here; ponytail: the first 4, each copied whole once
        // (a long video takes a moment on first selection); stream from the extraction if that bites
        var (found, why) = await Task.Run(() =>
        {
            if (s.Extraction is not { } x)
                return ([], Core.Loc.T("Not available: the report holds no copy of it, and the extraction is not reachable from this computer to look for it there."));
            List<MediaRef> f = texts.Select(t => x.Find(t, texts)).OfType<string>().Distinct()
                .Where(rel => x.ToMedia(rel).Kind is "image" or "video" or "audio").Take(4)
                .Select(rel => x.CopyOut(rel) is { } copy ? x.ToMedia(rel, copy) : null).OfType<MediaRef>().ToList();
            // the names looked up in the whole extraction: none there, so the extraction lacks the file
            return (f, f.Count == 0 && !named.Any(x.HasName)
                ? Core.Loc.T("Not available: the report holds no copy of it, and the extraction ({0}) holds no file named {1}.", x.Name,
                    string.Join(", ", named.Select(t => Path.GetFileName(t.Trim())).Distinct()))
                : (string?)null);
        });
        if (TagKey != key) return; // another record is shown by now
        var added = found.Where(m => !Media.Any(x => string.Equals(x.Name, m.Name, StringComparison.OrdinalIgnoreCase))).ToList();
        foreach (var m in added) Media.Add(m);
        if (_missing is { } miss && Fields.IndexOf(miss) is var at and >= 0)
            if (Media.Count > 0) Fields.RemoveAt(at);
            else if (why is not null) Fields[at] = _missing = miss with { Value = why };
        await AddMetadataAsync(added);
    }

    /// <summary>The embedded metadata of the files shown (EXIF, GPS, XMP, QuickTime…), a group per file and tag group,
    /// read off the UI thread from the read-only file.</summary>
    async Task AddMetadataAsync(IReadOnlyList<MediaRef> media)
    {
        var shown = _shown;
        // ponytail: first 4 files of a record; open the file itself (gallery, double-click) for the others.
        var s = _s;
        var read = await Task.Run(() => media.Where(m => m.Exists).Take(4).Select(m => (m, Tags: TagsOf(s, m))).Where(x => x.Tags.Count > 0)
            .Select(x => (x.m, x.Tags, Checked: x.Tags.Any(OriginTag) ? StoredOrigin(s, x.m) : null)).ToList());
        if (shown != _shown) return;
        foreach (var (m, tags, stored) in read)
        {
            // Task 152: the check "Check if AI Generated" is an analysis: in the AI Analysis tab, and only once it was run
            if (tags.Any(OriginTag))
                _origins[m.RefId] = (m, Core.Loc.T("Check if AI Generated") + (read.Count > 1 || media.Count > 1 ? " · " + m.Name : ""),
                                     stored is null ? null : OriginRows(tags, stored), tags);
            string? group = null;
            foreach (var t in tags.Where(t => !OriginTag(t)))
            {
                if (t.Group != group) Fields.Add(new Field($"{(t.Group == "Summary" ? Core.Loc.T("Metadata") : t.Group)}{(read.Count > 1 || media.Count > 1 ? " · " + m.Name : "")}", "", true));
                group = t.Group;
                Fields.Add(new Field(t.Name, t.Value));
            }
        }
        if (read.Any(x => x.Checked is not null)) FillGroups();
    }

    /// <summary>The images shown that can be checked, by media id, with their saved check (null when not run): refreshed when an AI job ends.</summary>
    readonly Dictionary<string, (MediaRef M, string Name, List<Field>? Rows, IReadOnlyList<MediaMetadata.Tag> Tags)> _origins = [];

    static bool OriginTag(MediaMetadata.Tag t) =>
        t.Group == "Origin indicators" || t.Group == "Summary" && t.Name is "AI generation (file indicators)" or "Editing (file indicators)";

    /// <summary>The newest result of the check saved for the image (the AI's second opinion not excluded, else the file's
    /// indicators), null when it was not checked or the AI base cannot be read.</summary>
    static (ImageOrigin.Grade Generated, ImageOrigin.Grade Edited, bool Ai)? StoredOrigin(CaseSession? s, MediaRef m)
    {
        if (s is null) return null;
        try { return AiStore.For(s).ImageOrigins(AiText.Key("media", m.RefId)).TryGetValue(AiText.Key("media", m.RefId), out var o) ? o : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException) { return null; }
    }

    /// <summary>The result (the saved check, else the file's indicators read now), what it rests on, each indicator, and
    /// what it does not prove.</summary>
    static List<Field> OriginRows(IReadOnlyList<MediaMetadata.Tag> tags, (ImageOrigin.Grade Generated, ImageOrigin.Grade Edited, bool Ai)? stored)
    {
        ImageOrigin.Grade File(string name) =>
            tags.FirstOrDefault(t => t.Group == "Summary" && t.Name == name) is { } t && ImageOrigin.Parse(t.Value) is { } g ? g : ImageOrigin.Grade.None;
        var (gen, edit, ai) = stored ?? (File("AI generation (file indicators)"), File("Editing (file indicators)"), false);
        List<Field> rows =
        [
            new(Core.Loc.T("Result"), GalleryItem.Result(gen)),
            new(Core.Loc.T("Editing"), GalleryItem.Shown(edit)),
            new(Core.Loc.T("Based on"), ai ? Core.Loc.T("From the file indicators and the AI's second opinion.") : Core.Loc.T("From the file indicators.")),
        ];
        rows.AddRange(tags.Where(t => t.Group == "Origin indicators").Select(t => new Field(t.Name, t.Value)));
        rows.Add(new(Core.Loc.T("Note"), Core.Loc.T("Review aid, not a finding: no indicator does not prove a camera original.")));
        return rows;
    }

    /// <summary>After an AI job: each check shown takes its newest saved result.</summary>
    async Task RefreshOriginsAsync()
    {
        var (shown, s, list) = (_shown, _s, _origins.Values.ToList());
        if (list.Count == 0) return;
        var stored = await Task.Run(() => list.Select(x => StoredOrigin(s, x.M)).ToList());
        if (shown != _shown) return;
        for (var i = 0; i < list.Count; i++)
            _origins[list[i].M.RefId] = list[i] with { Rows = stored[i] is null ? null : OriginRows(list[i].Tags, stored[i]) };
        FillGroups();
    }

    /// <summary>Task 144: a picture rendered for display (a HEIC as JPEG) carries none of its metadata: its device file's, else none.</summary>
    static IReadOnlyList<MediaMetadata.Tag> TagsOf(CaseSession? s, MediaRef m) =>
        m.RenderedFrom is null ? Metadata(m) : s?.ReadOriginal(m, MediaMetadata.Read) ?? [];

    static IReadOnlyList<MediaMetadata.Tag> Metadata(MediaRef m)
    {
        try
        {
            using var f = m.OpenRead();
            return WordDocuments.IsDocument(m.FullPath ?? m.Name) ? WordDocuments.Metadata(f) : MediaMetadata.Read(f);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or System.Xml.XmlException) { return []; }
    }

    async Task ShowHtmlAsync(CaseSession s, ArtifactInfo a, (ArtifactInfo, long) key, IReadOnlyList<ColumnInfo> cols, object?[] values)
    {
        var html = await Task.Run(() => EmailBody.Html(s, a, cols, values));
        if (TagKey != key) return;
        Html = html;
        // Task 154: beside the body, where its original format is (the text body is what the table stores)
        if (html is not null && a.Email is not null)
        {
            var all = Fields.ToList().FindIndex(f => f.Header && f.Name == Core.Loc.T("All fields of the record"));
            Fields.Insert(all < 0 ? Fields.Count : all, new Field(Core.Loc.T("Body (original format)"), Core.Loc.T("HTML, shown in the preview above")));
        }
    }

    /// <summary>A chat message: who, when, what and where it was read from, then
    /// every field of the record.</summary>
    public void ShowMessage(CaseSession s, ArtifactInfo a, IReadOnlyList<ColumnInfo> cols, ConversationItem chat, MessageItem m, ContactMatch? sender = null)
    {
        ShowRecord(s, a, cols, m.RowId, m.Raw);
        // into the head, under the shared location: the record's own address, else the one saved for that position
        var address = _address?.Value ?? (m.Location is { } loc ? Addresses(s, _ => GeoKey.Of(loc.Lat, loc.Lon), null) : "");
        if (_address is not null) Fields.Remove(_address);
        Title = Core.Loc.T("Instant Message");
        Subtitle = $"{a.Category} · {chat.Label}";
        var owner = chat.Participants.FirstOrDefault(p => p.IsOwner);
        var from = m.IsSent ? (owner?.Display ?? m.Sender) + " " + Core.Loc.T("(local account)")
                            : m.SenderId != "" && m.SenderId != m.Sender ? $"{m.Sender} ({m.SenderId})" : m.Sender;
        Field[] head =
        [
            new(Core.Loc.T("Source app"), a.Category),
            new(Core.Loc.T("Timestamp"), m.Time),
            new(Core.Loc.T("Direction"), (a.Conversation?.Direction is null ? Core.Loc.T("Not recorded") : m.IsSent ? Core.Loc.T("Sent") : Core.Loc.T("Received"))
                + (m.IsSystem ? " · " + Core.Loc.T("system message") : "")),
            new(Core.Loc.T("From"), from),
            new(Core.Loc.T("Sender contact"), sender is null ? "" : Describe(sender)),
            new(Core.Loc.T("Participants"), string.Join("\n", chat.Participants.Select(p => p.Display + (p.IsOwner ? " " + Core.Loc.T("(local account)") : "")))),
            new(Core.Loc.T("Chat"), Core.Loc.T("{0} · ID {1}", chat.Label, chat.Key)),
            new(Core.Loc.T("Body"), m.Text),
            new(Core.Loc.T("Recovered"), m.RecoveredLabel == "" ? "" : ConversationBuilder.MarkOf(m.RecoveredLabel, m.Recovered)),
            new(Core.Loc.T("Edited"), m.EditText),
            new(Core.Loc.T("Edit history"), m.EditHistory),
            new(Core.Loc.T("Translation"), Settings.Current.Ai.ManualTranslations ? " " : "") { IsTranslation = true },
            new(Core.Loc.T("Attachments"), string.Join("\n", m.Media.Select(x => x.Embedded
                ? Core.Loc.T("{0} — derived from {1}", x.Name, EvidenceOrigin.DevicePath(x.SourcePath)) : $"{x.Name} — {EvidenceOrigin.DevicePath(x.SourcePath)}"))),
            new(Core.Loc.T("In reply to"), m.QuoteText + (m.ReplyTo is { } q ? "\n" + Core.Loc.T("({0}, record {1})", q.Time, q.RowId) : "")),
            new(Core.Loc.T("Shared location"), m.Location is { } p ? m.LocationText + (p.TableName != a.TableName ? " — " + Core.Loc.T("{0}, record {1}", p.Artifact, p.RowId) : "") : ""),
            new(Core.Loc.T("Address (derived)"), address),
            new(Core.Loc.T("Source record"), m.SourceRecord),
            new(Core.Loc.T("All fields of the record"), "", true),
        ];
        int at = 0;
        foreach (var f in head.Where(f => f.Header || f.Value != "")) Fields.Insert(at++, f);
        if (sender?.Picture is { } pic) Media.Insert(0, pic);
        ShowAvatar(m.IsSent ? owner?.Display ?? m.Sender : m.Sender, sender?.Picture);   // the sender, as the chat list draws a chat
        if (Settings.Current.Ai.ManualTranslations) _ = LoadTranslationAsync(s, AiText.Key(a.TableName, m.RowId));
    }

    static string Describe(ContactMatch c) =>
        string.Join("\n", c.Fields.Select(f => $"{f.Field}: {f.Value}").Append(Core.Loc.T("Matched: {0}", c.MatchedOn)));

    /// <summary>A chat participant: their activity in the chat, the "… Profile Photos" record of their identifier, then the
    /// contact record their identifier matched.</summary>
    public void ShowPerson(ArtifactInfo a, ConversationItem chat, ChatParticipant p, ContactMatch? c, ProfilePhoto? photo = null)
    {
        Clear();
        Title = p.Name != "" ? p.Name : p.Id;
        Subtitle = a.Category + " · " + Core.Loc.T("participant of {0}", chat.Label);
        ShowAvatar(Title, photo?.Picture ?? c?.Picture);
        Field[] fields =
        [
            new(Core.Loc.T("Participant"), "", true),
            new(Core.Loc.T("Name"), p.Name),
            new(Core.Loc.T("Identifier"), p.Id),
            new(Core.Loc.T("Role"), p.IsOwner ? Core.Loc.T("Device owner — local account (sender of the sent messages)") : Core.Loc.T("Other participant")),
            new(Core.Loc.T("Messages"), p.Messages.ToString("N0")),
            new(Core.Loc.T("First message"), p.First),
            new(Core.Loc.T("Last message"), p.Last),
            new(Core.Loc.T("Chat"), Core.Loc.T("{0} · ID {1}", chat.Label, chat.Key)),
        ];
        foreach (var f in fields.Where(f => f.Header || f.Value != "")) Fields.Add(f);
        if (photo is not null) AddPhoto(photo);
        Fields.Add(new Field(Core.Loc.T("Contact record"), "", true));
        if (c is null)
        {
            Fields.Add(new Field(Core.Loc.T("Match"), p.LookupId is null ? Core.Loc.T("Not looked up: no identifier to match on") : Core.Loc.T("No single contact record holds this identifier")));
            return;
        }
        Fields.Add(new Field(Core.Loc.T("Source"), $"{c.Artifact.Category} · {c.Artifact.Name}"));
        foreach (var (k, v) in c.Fields) Fields.Add(new Field(k, v));
        Fields.Add(new Field(Core.Loc.T("Matched"), c.MatchedOn));
        if (c.Picture is { } pic) Media.Add(pic);
    }

    /// <summary>The "… Profile Photos" record of a participant or chat: where it is, its JID and App value, its file and the image.</summary>
    void AddPhoto(ProfilePhoto ph)
    {
        Fields.Add(new Field(Core.Loc.T("Profile photo"), "", true));
        Fields.Add(new Field(Core.Loc.T("Source"), $"{ph.Artifact.Category} · {ph.Artifact.Name} · " + Core.Loc.T("row {0}", ph.RowId)));
        Fields.Add(new Field("JID", ph.Jid));
        if (ph.App != "") Fields.Add(new Field("App", ph.App));
        Fields.Add(new Field(Core.Loc.T("Source file"), ph.Picture.SourcePath ?? ph.Picture.FileName));
        Media.Add(ph.Picture);
    }

    /// <summary>Loads a row by id (from the map or the tagged list) and shows it.</summary>
    public void ShowRecord(CaseSession s, ArtifactInfo a, long rowId)
    {
        using var con = s.OpenDb();
        var page = ArtifactQuery.Query(con, a, new PageRequest(RowIds: [rowId]));
        if (page.Rows.Count == 1) ShowRecord(s, a, page.Columns, rowId, page.Rows[0].Values);
    }

    public void ShowFields(string title, string subtitle, IEnumerable<KeyValuePair<string, string>> fields, IEnumerable<AiNote>? ai = null)
    {
        Clear();
        Title = title;
        Subtitle = subtitle;
        foreach (var kv in fields) Fields.Add(new Field(kv.Key, kv.Value));
        if (ai?.ToList() is not { Count: > 0 } notes) return;
        Fields.Add(new Field("AI", "", true));
        foreach (var n in notes) Fields.Add(new Field(n.Name, AiText.Readable(n.Text), Ai: n.Label));
    }

    /// <summary>Notes of an AI answer on the item shown (Task 112: the points of a COE answer citing the event), under an AI header.</summary>
    public void AddNotes(string name, IReadOnlyList<string> notes, string label)
    {
        if (notes.Count == 0) return;
        Fields.Add(new Field(name, "", true));
        foreach (var n in notes) Fields.Add(new Field("AI", AiText.Readable(n), Ai: label));
    }

    /// <summary>A file of the extraction: where it is, its size, the artifacts that read it.</summary>
    public void ShowFile(CaseSession s, string rel, string device, long size, IReadOnlyList<ArtifactInfo> readBy)
    {
        Clear();
        _s = s;
        Title = Path.GetFileName(rel);
        Subtitle = Core.Loc.T("File of the extraction {0}", EvidenceOrigin.ExtractionName(s));
        Fields.Add(new Field(Core.Loc.T("Path on the device"), device));
        Fields.Add(new Field(Core.Loc.T("Path in the extraction"), rel));
        Fields.Add(new Field(Core.Loc.T("Size"), Core.Loc.T("{0:N0} bytes", size)));
        Fields.Add(new Field(Core.Loc.T("Read by"), readBy.Count == 0 ? Core.Loc.T("No artifact") : string.Join("\n", readBy.Select(a => $"{a.Name} ({a.Category})"))));
        if (s.Extraction is { } x)
        {
            _aiKeys = [(AiText.Key("media", x.ToMedia(rel).RefId), null)];
            AiWorking = _aiKeys.Any(k => AiBusy.Has(AiDb!, k.Key));
            ShowTexts(s, rel, _aiKeys[0].Key);
            _ = AddAiAsync();
            _ = AddTimesAsync(s, rel);
        }
        (_sources, _sourcesTitle, HasSources) = ([rel], Title, true);
        _ = AddFileMediaAsync(s, rel);
    }

    /// <summary>A picture, video, audio or PDF file of the extraction shown (and played) here, with its embedded metadata: from a
    /// read-only temp copy.</summary>
    async Task AddFileMediaAsync(CaseSession s, string rel)
    {
        if (s.Extraction is not { } x || x.ToMedia(rel).Kind is not ("image" or "video" or "audio")
            && !rel.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) return; // a PDF is shown too
        var sources = _sources;
        var copy = await Task.Run(() => x.CopyOut(rel));
        if (copy is null || !ReferenceEquals(sources, _sources)) return; // another file is shown by now
        var m = x.ToMedia(rel, copy);
        Media.Add(m);
        await AddMetadataAsync([m]);
    }

    /// <summary>The times of the file a path of the report names, after its size, and what recorded them
    /// (<see cref="ExtractionFiles.TimesOf"/>, with the <paramref name="size"/> of the report's copy when it has one); else
    /// why there are none. Read off the UI thread: the extraction is listed, and a zip's central directory read, once.</summary>
    async Task AddTimesAsync(CaseSession s, string recorded, long size = -1, string? after = null)
    {
        var shown = _shown;
        ExtractionFiles.FileTimes? t;
        string why;
        try { (t, why) = await Task.Run(() => ExtractionFiles.TimesOf(s, recorded, size)); }
        catch (Exception e) { (t, why) = (null, Core.Loc.T("Not read: {0}", e.Message)); } // said, never a silent gap
        if (shown != _shown) return; // another item is shown by now
        var at = Fields.ToList().FindIndex(f => f.Name == (after ?? Core.Loc.T("Size"))) + 1;
        if (at == 0) at = Fields.Count;
        if (t is null) { Fields.Insert(at, new(Core.Loc.T("File times"), why)); return; }
        List<Field> add = [];
        string NoZone(string v) => Core.Loc.T("{0} (time zone not recorded)", ValueFormatter.Shown(v));
        if (t.Created is { } c) add.Add(new(Core.Loc.T("Created"), ValueFormatter.ShowTime(c)));
        if (t.CreatedNoZone is { } cz) add.Add(new(Core.Loc.T("Created"), NoZone(cz)));
        if (t.Modified is { } m) add.Add(new(Core.Loc.T("Modified"), ValueFormatter.ShowTime(m)));
        if (t.NoZone is { } n) add.Add(new(Core.Loc.T("Modified"), NoZone(n.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture))));
        if (t.ModifiedNoZone is { } mz) add.Add(new(Core.Loc.T("Modified"), NoZone(mz)));
        if (t.Accessed is { } a) add.Add(new(Core.Loc.T("Last accessed"), ValueFormatter.ShowTime(a)));
        if (t.AccessedNoZone is { } az) add.Add(new(Core.Loc.T("Last accessed"), NoZone(az)));
        if (t.Changed is { } ch) add.Add(new(Core.Loc.T("Status changed (inode)"), ValueFormatter.ShowTime(ch)));
        if (t.Offsets is { } o) add.Add(new(Core.Loc.T("UTC offsets (as stored, not applied)"), o));
        add.Add(new(Core.Loc.T("Times recorded by"), t.Source switch
        {
            ExtractionFiles.TimeSource.Report when t.By == "file system" =>
                Core.Loc.T("the analysis report: the extraction folder's file system, not necessarily the device's"),
            ExtractionFiles.TimeSource.Report => Core.Loc.T("the analysis report: {0}", t.By ?? ""),
            ExtractionFiles.TimeSource.ZipExtended => Core.Loc.T("the zip (Info-ZIP extended timestamp, UTC)"),
            ExtractionFiles.TimeSource.ZipNtfs => Core.Loc.T("the zip (NTFS times, UTC)"),
            ExtractionFiles.TimeSource.ZipDos => Core.Loc.T("the zip (MS-DOS time, time zone not recorded)"),
            ExtractionFiles.TimeSource.Tar => Core.Loc.T("the tar header (UTC)"),
            ExtractionFiles.TimeSource.Backup => Core.Loc.T("Manifest.db of the backup (UTC)"),
            ExtractionFiles.TimeSource.Gzip => Core.Loc.T("the gzip header (UTC)"),
            _ => Core.Loc.T("the file on this computer, not necessarily the device's"),
        }));
        foreach (var f in add) Fields.Insert(at++, f);
    }

    /// <summary>The first source file, selected in its folder of the Extraction Files view.</summary>
    [RelayCommand]
    void ShowInFiles()
    {
        if (_sources.Count > 0) main.ShowInFiles(_sources[0], _s);
    }

    /// <summary>A media file; with its <paramref name="history"/> (gallery) every message it went through is listed apart,
    /// then those of the files holding the same bytes (<paramref name="copies"/>); else the one message it came with heads the fields.
    /// The address "Get address" derived for the file heads them, read in the <paramref name="session"/> of the gallery, else the file's own.</summary>
    public void ShowMedia(MediaRef m, MediaUse? use = null, IReadOnlyList<MediaUse>? history = null, IReadOnlyList<MediaUse>? copies = null, CaseSession? session = null)
    {
        Clear();
        // a picture the module rendered for display (a HEIC as JPEG) is named, sized and read as the device's file
        var original = m.RenderedFrom;
        Title = original is not null ? Path.GetFileName(EvidenceOrigin.DevicePath(original)) : m.Name;
        Subtitle = m.Artifact;
        string Time(long e) => ValueFormatter.ShowTime(DateTimeOffset.FromUnixTimeSeconds(e));
        foreach (var (h, copy) in (history ?? []).Select(h => (h, false)).Concat((copies ?? []).Select(h => (h, true))))
            History.Add(new(h, h.Epoch is { } e ? Time(e) : Core.Loc.T("No message time"), copy));
        if (use is not null)
        {
            Source = (use.Artifact, use.RowId);
            if (History.Count == 0)
            {
                Fields.Add(new Field(Core.Loc.T("Message"), "", true));
                Fields.Add(new Field(Core.Loc.T("App"), $"{use.Artifact.Name} ({use.Artifact.Category})"));
                if (use.Chat != "") Fields.Add(new Field(Core.Loc.T("Chat"), use.Chat));
                if (use.Direction != "") Fields.Add(new Field(Core.Loc.T("Direction"), use.Direction));
                if (use.Sender != "") Fields.Add(new Field(Core.Loc.T("Sender"), use.Sender));
                if (use.Epoch is { } e) Fields.Add(new Field(Core.Loc.T("Message time"), Time(e)));
            }
            Fields.Add(new Field(Core.Loc.T("File"), "", true));
        }
        if (original is not null)
        {
            Fields.Add(new Field(Core.Loc.T("File name"), Title));
            Fields.Add(new Field(Core.Loc.T("Shown as"), Core.Loc.T("{0}, a JPEG copy the LEAPP module made for display ({1:N0} bytes): size, times and metadata here are the original's", m.Name, m.Exists ? m.Size : 0)));
        }
        else
        {
            if (!m.Embedded) Fields.Add(new Field(Core.Loc.T("File name"), m.FileName));
            if (m.MimeType is not null) Fields.Add(new Field(Core.Loc.T("Type"), m.MimeType));
            if (m.Exists) Fields.Add(new Field(Core.Loc.T("Size"), Core.Loc.T("{0:N0} bytes", m.Size)));
            if (m.Created is { } c) Fields.Add(new Field(Core.Loc.T("Created (file system)"), Time(c)));
            if (m.Modified is { } u) Fields.Add(new Field(Core.Loc.T("Modified (file system)"), Time(u)));
        }
        _s = session ?? (use is not null ? main.SessionOf(use.Artifact) : main.Session); // the gallery's case, else the record's, else the current
        // the file's times in the extraction, for every file the device had (an embedded one's SourcePath is the file it came from)
        if (!m.Embedded && m.SourcePath is { Length: > 0 } sp && (session ?? _s) is { } fs)
            _ = AddTimesAsync(fs, sp, m.Exists && !ExtractionFiles.IsExtraction(m) ? m.Size : -1);
        if (_s is { } s) AddSource(s, m.SourcePath is { Length: > 0 } p ? [p] : [], m.Module, m.Name, m.Embedded);
        // a file derived from a device file (a cache entry, a blob): that file's times, under its path in the Source section
        if (m.Embedded && m.SourcePath is { Length: > 0 } ep && (session ?? _s) is { } es)
            _ = AddTimesAsync(es, ep, after: Core.Loc.T("Derived from the file on the device"));
        if (_s is { } vs && VideoEdits.InCase(vs.Manifest)) AddVideoEdits(vs, m);
        if (use is not null && _s is not null) // a file a message or record names is tagged as that record
        {
            TagKey = (use.Artifact, use.RowId);
            var t = _s.Tags.ForTable(use.Artifact.TableName).GetValueOrDefault(use.RowId);
            IsTagged = t is not null;
            Tag = t?.Tag ?? DefaultTag;
            Note = t?.Note ?? "";
        }
        Media.Add(m);
        if (original is null) _ = AddMetadataAsync([m]);
        else if ((session ?? _s) is { } os) _ = AddOriginalAsync(os, m, original);
        _aiKeys = [(AiText.Key("media", m.RefId), null)];
        AiWorking = _aiKeys.Any(k => AiBusy.Has(AiDb!, k.Key));
        // a file of the whole extraction keeps its text under its path in the extraction
        if (_s is { } ts && (ExtractionFiles.IsExtraction(m) ? m.SourcePath : m.ExtractionPath) is { Length: > 0 } rel) ShowTexts(ts, rel, _aiKeys[0].Key);
        _ = AddAiAsync();
        // kept under the file's path, as the gallery's "Get address" saves it (RecordGrid.Exif)
        if ((session ?? _s) is { } gs && Addresses(gs, g => g.KeyOf(GeoRef.Media(m.ExtractionPath ?? m.SourcePath ?? m.Name)), null) is { Length: > 0 } address)
            Fields.Insert(0, new Field(Core.Loc.T("Address (derived)"), address));
    }

    /// <summary>The original of a picture shown from a rendering (<see cref="MediaRef.RenderedFrom"/>): its size, hashes, times
    /// and embedded metadata (EXIF, GPS…), read from the copy the LEAPP kept in the report's data/ (the module read that
    /// file), else from a read-only copy of the extraction's file; else why they are not shown.</summary>
    async Task AddOriginalAsync(CaseSession s, MediaRef m, string recorded)
    {
        var shown = _shown;
        var found = await Task.Run(() =>
        {
            // under the rendering's media id: the check saved for the picture shown is this file's (Task 144)
            if (s.OriginalOf(m) is not { } x) return default((MediaRef, string, (string Md5, string Sha1, string Sha256))?);
            var by = x.InReport ? Core.Loc.T("the LEAPP's copy in the report (data/)") : Core.Loc.T("the extraction");
            try { using var f = x.File.OpenRead(); return (x.File, by, RawFiles.Hashes(f)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        });
        if (shown != _shown) return; // another item is shown by now
        var at = Fields.ToList().FindIndex(f => f.Name == Core.Loc.T("Shown as")) + 1;
        if (found is not { } r)
        {
            Fields.Insert(at, new(Core.Loc.T("Original"), Core.Loc.T("neither the report nor the extraction opened with the case has it: its size, hashes, times and metadata cannot be read")));
            return;
        }
        var (copy, by, h) = r;
        foreach (var f in new Field[] { new(Core.Loc.T("Size"), Core.Loc.T("{0:N0} bytes", copy.Size)), new("MD5", h.Md5), new("SHA-1", h.Sha1),
                     new("SHA-256", h.Sha256), new(Core.Loc.T("Read from"), by) })
            Fields.Insert(at++, f);
        _ = AddTimesAsync(s, recorded, copy.Size);
        await AddMetadataAsync([copy]);
    }

    /// <summary>The Video Editor projects the file was exported from ("Edited from") or is a source video of ("Used in").</summary>
    void AddVideoEdits(CaseSession s, MediaRef m)
    {
        using var con = s.OpenDb();
        var (from, usedIn) = VideoEdits.Of(con, s.Manifest, new MediaResolver(s), m);
        foreach (var (head, list) in new[] { (Core.Loc.T("Edited from"), from), (Core.Loc.T("Used in"), usedIn) })
        {
            if (list.Count == 0) continue;
            Fields.Add(new Field(head, "", true));
            foreach (var e in list) Fields.Add(new Field($"{e.Artifact.Name} #{e.RowId}", e.Label));
        }
    }

    /// <summary>One "Source" section: where the data sits on the phone, the extraction it was read from, the module.
    /// <paramref name="embedded"/>: a media file whose bytes the module read, decoded or rendered from the recorded file (a blob,
    /// a decrypted or generated file), which is therefore not the file itself.</summary>
    void AddSource(CaseSession s, IReadOnlyList<string> recorded, string? module, string title, bool embedded = false)
    {
        (_sources, _sourcesTitle) = (recorded, title);
        HasSources = recorded.Count > 0;
        var paths = recorded.Select(EvidenceOrigin.DevicePath).Distinct().ToList();
        Fields.Add(new Field(Core.Loc.T("Source"), "", true));
        if (paths.Count > 0 && paths[0] != "") Fields.Add(new Field(embedded ? Core.Loc.T("Derived from the file on the device")
            : paths.Count == 1 ? Core.Loc.T("File on the device") : Core.Loc.T("Files on the device"), EvidenceOrigin.Join(paths)));
        if (EvidenceOrigin.ExtractionName(s) is { Length: > 0 } x) Fields.Add(new Field(Core.Loc.T("Extraction"), x));
        if (!string.IsNullOrEmpty(module)) Fields.Add(new Field(Core.Loc.T("LEAPP module"), module));
    }

    [RelayCommand(CanExecute = nameof(CanTag))]
    void SaveTag()
    {
        if (TagKey is not { } k || _s is null) return;
        _s.Tags.Set(k.Artifact.TableName, k.RowId, string.IsNullOrWhiteSpace(Tag) ? DefaultTag : Tag.Trim(), Note.Trim());
        IsTagged = true;
        main.OnTagChanged(k.Artifact, [k.RowId], Tag);
    }

    /// <summary>The note written on a tagged record and not saved yet is saved when another record is shown, not lost.</summary>
    void KeepNote()
    {
        if (TagKey is not { } k || _s is null || !IsTagged) return;
        if (_s.Tags.ForTable(k.Artifact.TableName).GetValueOrDefault(k.RowId) is { } t && t.Note != Note.Trim())
            _s.Tags.Set(k.Artifact.TableName, k.RowId, t.Tag, Note.Trim());
    }

    /// <summary>Follows a tag set elsewhere (menu, shortcut) on the record shown here.</summary>
    public void SyncTag(CaseSession? s, string table, IReadOnlyCollection<long> rowIds, string? tag)
    {
        if (TagKey is not { } k || _s != s || k.Artifact.TableName != table || !rowIds.Contains(k.RowId)) return;
        IsTagged = tag is not null;
        if (tag is not null) Tag = tag;
        else Note = "";
    }

    [RelayCommand(CanExecute = nameof(CanTag))]
    void RemoveTag()
    {
        if (TagKey is not { } k || _s is null || !MainViewModel.DropNotes(Note.Trim() != "" ? 1 : 0)) return;
        _s.Tags.Remove(k.Artifact.TableName, k.RowId);
        IsTagged = false;
        Note = "";
        main.OnTagChanged(k.Artifact, [k.RowId], null);
    }

    IReadOnlyList<string> _sources = [];
    string _sourcesTitle = "";
    /// <summary>The shown record or file names source files in the extraction that can be exported.</summary>
    [ObservableProperty] private bool hasSources;

    [RelayCommand]
    Task ExportSources() => ExportSourceFiles(_s, _sourcesTitle, _sources);

    /// <summary>Saves verified copies of the source files (with SHA256SUMS.txt and PROVENANCE.txt) in a new subfolder.</summary>
    public async Task ExportSourceFiles(CaseSession? s, string title, IReadOnlyList<string> recorded)
    {
        if (s is null || recorded.Count == 0) return;
        var folder = new Microsoft.Win32.OpenFolderDialog { Title = Core.Loc.T("Folder for the source files (a new subfolder is created)") };
        if (folder.ShowDialog() != true) return;
        if (Inside(folder.FolderName, EvidenceOrigin.InputPath(s)) || Inside(folder.FolderName, s.RootDir))
        {
            main.Status = Core.Loc.T("Choose a folder outside the extraction and the case: nothing is written beside the evidence");
            return;
        }
        var dir = Path.Combine(folder.FolderName, HtmlReportExporter.SafeName(title) + $" sources {DateTime.Now:yyyy-MM-dd HHmmss}");
        main.Status = Core.Loc.T("Exporting the source files…");
        try
        {
            var (files, missing) = await Task.Run(() => EvidenceOrigin.ExportSources(s, title, recorded, dir));
            ExportLog.Add($"{title}: source files", dir, $"{files.Count:N0} files" + (missing.Count > 0 ? $", {missing.Count} not reachable" : ""), s);
            main.Status = Core.Loc.T("Exported {0:N0} file(s), verified by SHA-256, to {1}", files.Count, dir) +
                          (missing.Count > 0 ? " — " + Core.Loc.T("{0} not reachable (see PROVENANCE.txt)", missing.Count) : "");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or ObjectDisposedException)
        {
            main.Status = Core.Loc.T("Export failed: {0}", e.Message);
        }
    }

    /// <summary>Whether <paramref name="dir"/> is <paramref name="root"/> or below it; false when root is unknown.</summary>
    internal static bool Inside(string dir, string root)
    {
        if (root == "") return false;
        static string Full(string p) => Path.GetFullPath(p).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return Full(dir).StartsWith(Full(root), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Where "Open source copy" puts its copies; emptied when the case closes.</summary>
    // one folder per LEXIS process: closing a case in one never empties the copies another LEXIS has open (those a crash left go
    // with its session, TempWork.SweepSessions)
    public static readonly string SourceCopies = Path.Combine(Core.TempWork.Root, "AleappReader", "sources", Guid.NewGuid().ToString("N"));

    /// <summary>Marks a temp copy as come from the Internet, before its program opens it: Office then opens it in Protected
    /// View (no macros), as it would a download. The mark is a side stream: the copy's content and hash stay the same.</summary>
    static void MarkUntrusted(string file) => File.WriteAllText(file + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n");

    /// <summary>Opens a verified, read-only temp copy of the first source file: never the evidence itself.</summary>
    [RelayCommand]
    async Task OpenSourceCopy()
    {
        if (_s is not { } s || _sources.Count == 0) return;
        var dir = Path.Combine(SourceCopies, Guid.NewGuid().ToString("N")[..12]);
        try
        {
            var (files, _) = await Task.Run(() => EvidenceOrigin.ExportSources(s, _sourcesTitle, _sources.Take(1), dir)); // with its -wal, -shm, -journal
            var source = EvidenceOrigin.DevicePath(_sources[0].Replace('\\', '/').TrimStart('/'));
            if (files.FirstOrDefault(f => f.DevicePath == source) is not { } copy)
            {
                main.Status = Core.Loc.T("The source file is not reachable: neither the extraction nor ALEAPP's copy");
                return;
            }
            foreach (var f in files) { MarkUntrusted(f.File); File.SetAttributes(f.File, FileAttributes.ReadOnly); }
            if (SqliteFile.IsSqlite(copy.File))
            {
                string? Side(string x) => files.FirstOrDefault(f => f.DevicePath == source + x)?.File;
                Views.SqliteWindow.Show(copy.File, Path.GetFileName(source), $"{source} · SHA-256 {copy.Sha256}", Side("-wal"), Side("-shm"), Side("-journal"));
                main.Status = Core.Loc.T("Opened in the SQLite reader: {0} (SHA-256 {1})", source, copy.Sha256);
                return;
            }
            var open = ExtractionFiles.OpenableExtensions.Contains(Path.GetExtension(copy.File));
            try
            {
                if (open) Process.Start(new ProcessStartInfo(copy.File) { UseShellExecute = true });
                else Process.Start("explorer.exe", ["/select,", copy.File]);
            }
            catch (System.ComponentModel.Win32Exception) { open = false; Process.Start("explorer.exe", ["/select,", copy.File]); } // no app for the type
            main.Status = open ? Core.Loc.T("Opened {0} (SHA-256 {1})", copy.DevicePath, copy.Sha256) : Core.Loc.T("Copied, shown in Explorer: {0} (SHA-256 {1})", copy.DevicePath, copy.Sha256);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or ObjectDisposedException)
        {
            main.Status = Core.Loc.T("Cannot open the copy: {0}", e.Message);
        }
    }

    /// <summary>Deletes the copies "Open source copy" made; one still open in another app stays until next time.</summary>
    public static void DeleteSourceCopies() => TempWork.DeleteTree(SourceCopies);

    /// <summary>"Open" beside a file of the record: a PDF in LEXIS's own viewer (with its details), any other file as
    /// <see cref="OpenMedia"/> does.</summary>
    [RelayCommand]
    void ViewMedia(MediaRef? m)
    {
        if (m?.Exists != true) return;
        if (IsPdf(m)) Views.RecordWindow.ShowMedia(main, m, null, session: _s);
        else OpenMedia(m);
    }

    [RelayCommand]
    internal static void OpenMedia(MediaRef? m)
    {
        if (m?.Exists != true) return;
        // a picture, a video, a text or a document opens in its program; a document as a read-only temp copy marked as
        // downloaded, since its program may write beside it (lock files) or run what it holds; any other type is only
        // shown in Explorer
        var file = m.LocalFile();
        var ext = Path.GetExtension(file);
        try
        {
            if (!ExtractionFiles.OpenableExtensions.Contains(ext)) { Process.Start("explorer.exe", ["/select,", file]); return; }
            if (!ExtractionFiles.MediaExtensions.Contains(ext))
            {
                var dir = Directory.CreateDirectory(Path.Combine(SourceCopies, Guid.NewGuid().ToString("N")[..12])).FullName;
                var copy = Path.Combine(dir, Path.GetFileName(file));
                File.Copy(file, copy);
                MarkUntrusted(copy);
                File.SetAttributes(copy, FileAttributes.ReadOnly);
                file = copy;
            }
            Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception) { Process.Start("explorer.exe", ["/select,", file]); } // no program for the type
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Process.Start("explorer.exe", ["/select,", m.LocalFile()]); }
    }

    [RelayCommand]
    internal static void ShowInFolder(MediaRef? m)
    {
        if (m?.Exists == true) Process.Start("explorer.exe", ["/select,", m.LocalFile()]);
    }
}
