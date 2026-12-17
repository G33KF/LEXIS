using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace AleappReader.Core;

public sealed class MessageItem
{
    public required long RowId { get; init; }
    public required object?[] Raw { get; init; }
    public string Text { get; init; } = "";
    public string Sender { get; init; } = "";
    /// <summary>The sender's identifier when the artifact carries one beside the display name (e.g. "Sender ID").</summary>
    public string SenderId { get; init; } = "";
    /// <summary>The phone JID the report links the sender's WhatsApp LID to (<see cref="CrossDevice.Lids"/>); "" otherwise.</summary>
    public string SenderPhone { get; init; } = "";
    /// <summary>The message's identifiers in its source, e.g. "Message ID 1234", for tracing it back to the evidence.</summary>
    public string SourceRecord { get; init; } = "";
    public string Time { get; init; } = "";
    /// <summary>The message time as Unix seconds, null when its time column is empty or not a datetime.</summary>
    public long? Epoch { get; init; }
    public string Extra { get; init; } = "";
    public bool IsSent { get; init; }
    /// <summary>The artifact has no direction column, or this record's direction cell is empty: whether it was sent or
    /// received is not known (shown centred, in grey).</summary>
    public bool DirectionUnknown { get; init; }
    /// <summary>The artifact marks the record as a system message (a "System Message" flag column, or a type column
    /// reading "System Message"): an app event, not text someone wrote.</summary>
    public bool IsSystem { get; init; }
    /// <summary>The record's type as the artifact stores it ("Picture", "Type 90"), "" when it has no type column.</summary>
    public string Kind { get; init; } = "";
    public IReadOnlyList<MediaRef> Media { get; init; } = [];
    /// <summary>What the record says of an attachment whose file the report does not hold (its name, path, format,
    /// size, or a media descriptor like Telegram's "File: …"), each value with its column; "" when it holds media or
    /// says nothing of one. A type alone ("Picture") never makes one: a text message has a type too.</summary>
    public string Attachment { get; init; } = "";
    /// <summary>A position the message shares: from its own latitude/longitude columns, or from a sibling artifact
    /// keyed by its message ID (then Location.TableName/RowId name that record).</summary>
    public GeoPoint? Location { get; init; }
    /// <summary>The message's own ID ("" when the artifact has no message ID column).</summary>
    public string MessageId { get; init; } = "";
    /// <summary>A reply: the ID of the message it answers, the quoted text the artifact stores, and that message when
    /// it is in the same chat.</summary>
    public string ReplyToId { get; init; } = "";
    public string Quote { get; init; } = "";
    public MessageItem? ReplyTo { get; internal set; }
    public string QuoteText => ReplyTo is { } r ? $"{r.Sender}: {(r.Text != "" ? r.Text : string.Join(", ", r.Media.Select(x => x.Name)))}"
        : Quote != "" ? Quote : ReplyToId != "" ? $"Reply to message {ReplyToId} (not in this chat)" : "";
    /// <summary>The reactions to the message as the artifact lists them ("👍 Self; ❤ +39…"), "" when none.</summary>
    public string Reactions { get; init; } = "";
    /// <summary>What a bubble shows when the record holds no text, media, location or extra values, so it is not drawn
    /// as an empty bubble.</summary>
    public string Placeholder => Text != "" || Media.Count > 0 || Location is not null || Attachment != "" ? ""
        : IsSystem ? "System message · no text in the report" : Kind != "" ? $"{Kind} · no text in the report" : "No text in the report";
    /// <summary>Why the record is a recovered one (deleted, then read back from a backup or by carving), "" for a
    /// live record: the artifact's Recovered / Recovered From value, or "In Active Database" reading No.</summary>
    public string Recovered { get; init; } = "";
    /// <summary>The kind of the record by <see cref="ConversationBuilder.RecoveryOf"/>, and how it was obtained
    /// ("backup", "carving", "" when not recorded).</summary>
    public RecoveryKind Recovery { get; init; }
    public string RecoveredVia { get; init; } = "";
    /// <summary>The row's Chat In Active Database value as recorded ("" when not stated).</summary>
    public string ChatInActive { get; init; } = "";
    /// <summary>"Edited", or "Edited (time)", when the app records the message as edited; "" otherwise.</summary>
    public string Edited { get; init; } = "";
    /// <summary>The earlier versions of the message, one per line, as the module wrote them.</summary>
    public string EditHistory { get; init; } = "";
    /// <summary>Deleted, chat deleted, recovered or not in the active database; an earlier version or a not-compared row is not.</summary>
    public bool IsRecovered => ConversationBuilder.IsRecoveredKind(Recovery);
    public bool IsVersion => Recovery == RecoveryKind.EarlierVersion;
    public string RecoveredLabel => ConversationBuilder.LabelOf(Recovery, RecoveredVia);
    public IReadOnlyList<string> EditLines => EditHistory.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    /// <summary>Edited and/or the number of earlier versions; "" when neither.</summary>
    public string EditText => string.Join(" · ", new[] { Edited, EditLines.Count switch { 0 => "", 1 => Loc.T("1 earlier version"), var n => Loc.T("{0:N0} earlier versions", n) } }.Where(x => x != ""));
    public string LocationText => Location is { } p ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{p.Lat:0.######}, {p.Lon:0.######}") : "";
}

/// <summary>Someone who wrote in a chat. IsOwner marks the app's local account (the sender of the sent messages).
/// Phone: the phone JID the report links a WhatsApp LID Id to ("" otherwise).</summary>
public sealed record ChatParticipant(string Name, string Id, int Messages, bool IsOwner, string First = "", string Last = "", string Phone = "")
{
    /// <summary>The identifiers shown under the name: the linked phone JID before the LID, else the Id.</summary>
    public string IdText => Phone != "" ? $"{Phone} · {Id}" : Id;
    public string Display => Id != "" && Id != Name ? $"{Name} ({IdText})" : Name;
    /// <summary>The identifier contacts are looked up by: the phone JID a LID is linked to, the sender ID or a phone-shaped
    /// name. Never a display name or the local account, so nobody is given another person's contact record.</summary>
    public string? LookupId => IsOwner ? null : Phone != "" ? Phone : Id != "" ? Id : ContactDirectory.TelKey(Name) is not null ? Name : null;
}

/// <summary>The kind of a record (spec 2026-11-03 §2.1). Only <see cref="Deleted"/> claims a deletion, and only because the
/// module compared it with the active database.</summary>
public enum RecoveryKind { None, Deleted, ChatDeleted, Recovered, NotInActive, NotCompared, EarlierVersion }

public enum ChatStatus { Live, PartlyRecovered, AllRecovered, Deleted, Unassociated }

public sealed class ConversationItem
{
    public required string Key { get; init; }
    public required string Label { get; init; }
    /// <summary>The recovered records with no chat key: one bucket, never a chat.</summary>
    public bool Unassociated { get; init; }
    /// <summary>The Chat In Active Database value of its rows: "Yes", "No", "Not compared", "Mixed" when they differ, "" when none states it.</summary>
    public string ChatInActive => Messages.Select(m => m.ChatInActive).Where(v => v != "").Distinct(StringComparer.OrdinalIgnoreCase).ToList() switch
    {
        [] => "", [var one] => one, _ => "Mixed",
    };
    /// <summary>The messages, earlier versions left out: every count shown uses it.</summary>
    public int MessageCount => Messages.Count(m => !m.IsVersion);
    public int RecoveredCount => Messages.Count(m => m.IsRecovered);
    public int EditedCount => Messages.Count(m => !m.IsVersion && m.EditText != "");
    public ChatStatus Status => Unassociated ? ChatStatus.Unassociated
        : ChatInActive.Equals("No", StringComparison.OrdinalIgnoreCase) ? ChatStatus.Deleted
        : RecoveredCount == 0 ? ChatStatus.Live
        : RecoveredCount >= MessageCount ? ChatStatus.AllRecovered : ChatStatus.PartlyRecovered;
    public string StatusText
    {
        get
        {
            var t = Status switch
            {
                ChatStatus.Unassociated => Loc.T("Recovered records with no chat key: not associated with a chat"),
                ChatStatus.Deleted => Loc.T("Chat not in the active database (as recorded)"), // a backup's chat says only that, not that it was deleted
                ChatStatus.AllRecovered => Loc.T("All {0:N0} messages recovered; whether the chat itself is in the active database is not recorded", MessageCount),
                ChatStatus.PartlyRecovered => Loc.T("{0:N0} of {1:N0} messages recovered", RecoveredCount, MessageCount),
                _ => "",
            };
            return ChatInActive == "Mixed" ? string.Join(" · ", new[] { t, Loc.T("Chat In Active Database differs across its rows") }.Where(x => x != "")) : t;
        }
    }
    /// <summary>The local account the chat belongs to, when the artifact records one ("" otherwise).</summary>
    public string Account { get; init; } = "";
    /// <summary>The local account's name, else another identifier of it the artifact gives (Telegram: Account Username, then
    /// Account Phone); "" when none.</summary>
    public string AccountName { get; init; } = "";
    /// <summary>The app's own user ID of the local account, when the artifact gives it beside a local account key (Telegram:
    /// Account User ID, where Account ID is the number of the account's folder on the device); "" otherwise, and when two
    /// account folders of the list share it, so each keeps its folder number.</summary>
    public string AccountUserId { get; set; } = "";
    /// <summary>The app install the chat belongs to, when the artifact records one (LEXIS "App": WhatsApp, WhatsApp
    /// Business, WhatsApp (Android user 10)…; "" otherwise).</summary>
    public string App { get; init; } = "";
    /// <summary>The artifact the chat was read from, and the columns its messages' values line up with.</summary>
    public ArtifactInfo? Artifact { get; init; }
    public IReadOnlyList<ColumnInfo> Columns { get; init; } = [];
    /// <summary>The chat's type as the artifact states it in a <see cref="ChatTypeColumn"/> ("" when it states none).</summary>
    public string StatedType { get; set; } = "";
    /// <summary>The local account as the chat list shows it: its name with the account, or the account alone; then the App
    /// value when it is not the app's own name (WhatsApp Business under WhatsApp).</summary>
    public string AccountDisplay
    {
        get
        {
            var id = AccountUserId != "" ? AccountUserId : Account;
            var d = id == "" && AccountName == "" ? "" : ConversationBuilder.AccountTitle(id, AccountName); // as the chat tree titles it
            return d != "" && App != "" && App != Artifact?.Category ? $"{d} · {App}" : d;
        }
    }
    public List<MessageItem> Messages { get; } = [];
    public string FirstTime => Messages.Count > 0 ? Messages[0].Time : "";
    public string LastTime => Messages.Count > 0 ? Messages[^1].Time : "";
    public string Preview => Messages.Count > 0 ? Messages[^1].Text : "";
    public int ParticipantCount => Participants.Count;
    /// <summary>The people other than the local account, most messages first.</summary>
    public string ParticipantNames => string.Join(", ", Participants.Where(p => !p.IsOwner).Select(p => p.Name));
    /// <summary>The media of the messages, earlier versions left out.</summary>
    public int AttachmentCount => Messages.Where(m => !m.IsVersion).Sum(m => m.Media.Count);
    /// <summary>The chat's picture (<see cref="ConversationBuilder.SetPhotos"/>); null: the list shows <see cref="Initials"/>.</summary>
    public MediaRef? Photo { get; set; }
    /// <summary>The first letters of the chat name's first two words that start with a letter; "#" for a number.</summary>
    public string Initials => InitialsOf(Label);
    /// <summary>The initials of a name as the chat list draws them (the details header of a chat, person or contact too).</summary>
    public static string InitialsOf(string name) => string.Concat(name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => char.IsLetter(w[0]))
        .Take(2).Select(w => char.ToUpperInvariant(w[0]))) is { Length: > 0 } i ? i : "#";

    /// <summary>A group chat ID: WhatsApp (@g.us), WeChat (@chatroom), or one starting with "group".</summary>
    public static readonly Regex GroupId = new(@"@g\.us$|@chatroom$|^group", RegexOptions.IgnoreCase);
    /// <summary>A column in which the artifact states each chat's type: Chat Type, Conversation Type or Thread Type.</summary>
    public static readonly Regex ChatTypeColumn = new(@"^(chat|conversation|thread) type$", RegexOptions.IgnoreCase);
    /// <summary>The type a <see cref="ChatTypeColumn"/> value names: Channel, Group or Private (Direct); "" for any other value.</summary>
    public static string Stated(string value) => value.Trim().ToLowerInvariant() switch
    {
        "channel" => "Channel", "group" => "Group", "private" or "direct" => "Private", _ => "",
    };
    /// <summary>A chat's type, the one rule of the chat list, the Chats tree and the statistics: the type the artifact states
    /// (<paramref name="stated"/>, see <see cref="Stated"/>), else Channel (a @newsletter ID,
    /// or an artifact of channels), Status (WhatsApp's status@broadcast), Group (a group ID, or more than one person other
    /// than the local account wrote in it) or Private. A group with an unrecognised ID where one other person wrote reads
    /// as private. Without a direction column the local account's messages are among the writers: when the chat ID is
    /// one writer (the other party), another writer is the local account, so it takes three writers to make a group.</summary>
    public static string TypeOf(ArtifactInfo? a, string key, int others, bool unassociated = false, bool keyWrote = false, string stated = "") =>
        unassociated ? "Unassociated"
        : Stated(stated) is { Length: > 0 } t ? t
        : key.EndsWith("@newsletter", StringComparison.OrdinalIgnoreCase) || a?.Name.Contains("Channel", StringComparison.OrdinalIgnoreCase) == true ? "Channel"
        : key.Equals("status@broadcast", StringComparison.OrdinalIgnoreCase) ? "Status"
        : GroupId.IsMatch(key) || others - (keyWrote && a?.Conversation?.Direction is null ? 1 : 0) > 1 ? "Group" : "Private";
    public string Type => TypeOf(Artifact, Key, Participants.Count(p => !p.IsOwner), Unassociated,
        Participants.Any(p => !p.IsOwner && (p.Id.Equals(Key, StringComparison.OrdinalIgnoreCase) || p.Name.Equals(Key, StringComparison.OrdinalIgnoreCase))), StatedType);
    /// <summary>The user's side of the chat: the local account, else the sender of the sent messages ("" when neither is recorded).</summary>
    public string Owner => Participants.FirstOrDefault(p => p.IsOwner) is { } o ? (AccountDisplay != "" ? AccountDisplay : o.Display) : "";

    /// <summary>The local account first, then everyone else by number of messages.</summary>
    public IReadOnlyList<ChatParticipant> Participants => _participants ??= BuildParticipants();
    IReadOnlyList<ChatParticipant>? _participants;

    List<ChatParticipant> BuildParticipants()
    {
        static (string First, string Last) Span(IEnumerable<MessageItem> ms)
        {
            var t = ms.Select(m => m.Time).Where(t => t != "").ToList();
            return t.Count == 0 ? ("", "") : (t.Min()!, t.Max()!);
        }
        var list = Messages.Where(m => !m.IsSent && (m.Sender != "" || m.SenderId != ""))
            .GroupBy(m => m.SenderId != "" ? m.SenderId : m.Sender)
            .Select(g =>
            {
                var (first, last) = Span(g);
                return new ChatParticipant(g.Select(m => m.Sender).FirstOrDefault(n => n != "") ?? g.Key, g.First().SenderId, g.Count(), false, first, last,
                    g.Select(m => m.SenderPhone).FirstOrDefault(p => p != "") ?? "");
            })
            .OrderByDescending(p => p.Messages).ToList();
        var sent = Messages.Where(m => m.IsSent).ToList();
        if (sent.Count > 0 || Account != "")
        {
            var (first, last) = Span(sent);
            list.Insert(0, new ChatParticipant(AccountName != "" ? AccountName : Account != "" ? Account : sent[0].Sender,
                Account, sent.Count, true, first, last));
        }
        return list;
    }
}

public sealed record ConversationSet(List<ConversationItem> Conversations, IReadOnlyList<ColumnInfo> Columns, bool Truncated);

/// <summary>The chats of one local account, App value and chat type in an artifact (<see cref="ConversationBuilder.Groups"/>);
/// "" for an account or App value the artifact does not record. Id: the account's user ID in the app when the artifact gives
/// one beside the account key (<see cref="ConversationItem.AccountUserId"/>), else "".
/// Messages leave earlier versions out; Recovered: the recovered messages; Flagged: the chats whose status is not Live.</summary>
public sealed record ChatGroup(string Account, string Name, string App, string Type, long Chats, long Messages, string Id = "", long Recovered = 0, long Flagged = 0);

/// <summary>Groups the rows of any artifact that declares data_views.conversation into threads.</summary>
public static class ConversationBuilder
{
    static readonly Regex SenderIdColumn = new(@"^(sender|from|sending party)[ _]?(id|address|jid)$", RegexOptions.IgnoreCase);
    static readonly Regex RecordColumn = new(@"^((msg|message)[ _]?id|source (file|table|db|database))$", RegexOptions.IgnoreCase);
    // "Backup" (LEXIS WhatsApp Backups artifacts) splits the chats per backup file as an account column does per account;
    // "SIM" (LEXIS Android SMS/MMS) per SIM card, iOS Messages' "Destination Caller ID" per own number or address used;
    // Telegram Android's "Account Slot" per files/account<N> folder.
    static readonly Regex AccountColumn = new(@"^((account|owner|local account)[ _]?(id|uin|jid)|account[ _]?slot|backup|sim|destination caller id)$", RegexOptions.IgnoreCase);
    static readonly Regex RecoveredColumn = new(@"^recovered( from)?$", RegexOptions.IgnoreCase);
    static readonly Regex InActiveColumn = new(@"^in active database$", RegexOptions.IgnoreCase);
    // LEAPP "Record Origin" (Live, Recovered, Earlier version) with "Recovery Method" and "Recovery Location"
    static readonly Regex OriginColumn = new(@"^record origin$", RegexOptions.IgnoreCase);
    static readonly Regex HowColumn = new(@"^recovery (method|location)$", RegexOptions.IgnoreCase);
    static readonly Regex AccountNameColumn = new(@"^(account|owner|local account|sim)[ _]?name$", RegexOptions.IgnoreCase);
    static readonly Regex AccountUserIdColumn = new(@"^(account|owner)[ _]?user[ _]?id$", RegexOptions.IgnoreCase);
    /// <summary>Identifiers of the local account other than its name, read when the name is not recorded.</summary>
    static readonly Regex AccountOtherColumn = new(@"^(account|owner)[ _]?(username|user name|phone|phone number)$", RegexOptions.IgnoreCase);

    /// <summary>The columns naming the local account, most telling first: its name, then its other identifiers.</summary>
    static List<ColumnInfo> AccountNameColumns(IEnumerable<ColumnInfo> cols) =>
        [.. cols.Where(c => AccountNameColumn.IsMatch(c.Display)), .. cols.Where(c => AccountOtherColumn.IsMatch(c.Display))];
    // Signal "Quoted Message"/"Quoted Author", SimpleX "Quoted Content (as stored)"; GroupMe/meWe/Discord "Reply To Message ID",
    // Potato "Reply (Message-ID)", Signal/Gettr "Quoted Message ID", Snapchat "Quoted Server Message ID".
    static readonly Regex SystemFlagColumn = new(@"^(is )?system( message)?$", RegexOptions.IgnoreCase);
    static readonly Regex TypeColumn = new(@"type|kind", RegexOptions.IgnoreCase);
    static readonly Regex ContainerTypeColumn = new(@"^(chat|conversation|thread|group) type", RegexOptions.IgnoreCase);
    // WhatsApp "System Event": the app event a textless row records, named by the artifact; a value marks the row as system.
    static readonly Regex SystemEventColumn = new(@"^system event( \(as stored\))?$", RegexOptions.IgnoreCase);
    static readonly Regex SystemValue = new(@"^system( message)?$", RegexOptions.IgnoreCase);
    // A file column may hold the source file the row was read from (ChatGPT's File Path): such a value is left out (SourceValue).
    static readonly Regex AttachmentColumn = new(@"^((attachments?|attachment\(s\)|media|image|photo|video|audio|voice|file attachments?|files?|filenames?)( (files?|filenames?|names?|path|persisted|recorded|location|urls?|format|type|mime ?type|mimetype|size|byte size|bytes|count))*|local path to media)( \((bytes|as stored)\))?$", RegexOptions.IgnoreCase);
    /// <summary>A column that qualifies an attachment (its type, format, size, count) without naming a file.</summary>
    static readonly Regex QualifierColumn = new(@"(format|type|mime ?type|mimetype|size|byte size|bytes|count)( \((bytes|as stored)\))?$", RegexOptions.IgnoreCase);
    static readonly Regex SizeColumn = new(@"(size|bytes)( \((bytes|as stored)\))?$", RegexOptions.IgnoreCase);
    /// <summary>A value that names a file: a path, or a name with an extension ("photo, link" or "location" do not).</summary>
    static readonly Regex FileRef = new(@"[/\\]|\.[A-Za-z0-9]{1,5}$");
    /// <summary>A descriptor of the media a message carried, as Telegram's Action Data writes it ("Image: …", "File: …").</summary>
    static readonly Regex MediaDescriptor = new(@"^(image|photo|video( note)?|file|audio|voice( message| note)?|sticker|document|gif|animation)\s*:", RegexOptions.IgnoreCase);
    static readonly HashSet<string> NoValue = new(["", "0", "-1", "n/a", "na", "none", "null", "false", "no", "[]", "{}"], StringComparer.OrdinalIgnoreCase);
    static readonly Regex DescribeColumn = new(@"^(action( data)?|content( \(as stored\))?|description|event|notification|call (type|status|result))$", RegexOptions.IgnoreCase);
    /// <summary>Columns that say what a record with no text held but not what it was: shown with their name (TikTok's tip, the shared item's name and link;
    /// Messenger's pinned place, Instagram's shared media and video chat, GroupMe's venue, IMO's action, Burner's MMS link, Threema's file,
    /// the call fields of Skype, Wire, Discord and Burner, Signal's view-once and remote deletion). Identifiers and timestamps of the row are never used.</summary>
    static readonly Regex NamedDescribeColumn = new(@"^(local response|content display name|content url|title text|subtitle text|video chat title|shared media url|venue name|" +
        @"item action|alert text|mentions|media status|text / filename / address|message attachment \(url\)|attachment source app|attachment count|" +
        @"constructed cdn url \(unverified\)|view once|remotely deleted|call (event|ended|seconds|connected|duration( \(seconds\))?)|approximate call duration \(minutes\))$", RegexOptions.IgnoreCase);
    static readonly Regex QuoteColumn = new(@"^quoted (message|content|text)( \(as stored\))?$", RegexOptions.IgnoreCase);
    static readonly Regex QuoteAuthorColumn = new(@"^quoted (author|sender)$", RegexOptions.IgnoreCase);
    static readonly Regex ReactionsColumn = new(@"^reactions?$", RegexOptions.IgnoreCase);
    static readonly Regex ReplyIdColumn = new(@"^(reply( to)?|in reply to|quoted( server)?) \(?(message|msg)[ _-]?id\)?$", RegexOptions.IgnoreCase);

    static readonly Regex ChatListName = new(@"\b(conversations?|chats|chat list|threads)\b", RegexOptions.IgnoreCase);

    /// <summary>The messages a chat list belongs to: for an artifact named for an app's conversations or chats with no
    /// conversation view of its own ("WeChat - Conversations"), the artifact of its category that has one.</summary>
    public static ArtifactInfo? MessagesOf(IEnumerable<ArtifactInfo> artifacts, ArtifactInfo list) =>
        list.Conversation is null && ChatListName.IsMatch(list.Name)
            ? artifacts.FirstOrDefault(a => a.Conversation is not null && a.Category == list.Category && a.RecordCount > 0)
            : null;

    /// <summary>The recovered mark of each record of a table with these columns, null when the table has no Recovered,
    /// Recovered From, In Active Database or Record Origin column.</summary>
    public static Func<object?[], string>? RecoveredReader(IReadOnlyList<ColumnInfo> cols)
    {
        var list = cols.ToList();
        int r = list.FindIndex(c => RecoveredColumn.IsMatch(c.Display)), a = list.FindIndex(c => InActiveColumn.IsMatch(c.Display)),
            o = list.FindIndex(c => OriginColumn.IsMatch(c.Display));
        var how = list.Select((c, i) => (c, i)).Where(x => HowColumn.IsMatch(x.c.Display)).Select(x => x.i).ToList();
        if (RecoveryReader(cols) is not { } kindOf) return null;
        string S(object?[] v, int i) => i < 0 ? "" : v[i]?.ToString() ?? "";
        // marked only when RecoveryOf calls it recovered: an earlier version or a not-compared row is never shown as a deletion
        return v =>
        {
            var (kind, via) = kindOf(v);
            if (!IsRecoveredKind(kind)) return "";
            return MarkOf(LabelOf(kind, via), RecoveredOf(S(v, r), S(v, a), OriginOf(S(v, o), how.Select(i => S(v, i)))));
        };
    }

    /// <summary>A recovered mark: the label, then the module's note, without saying the same thing twice.</summary>
    public static string MarkOf(string label, string note) =>
        note == "" || label.StartsWith(note, StringComparison.OrdinalIgnoreCase) ? label
        : note.StartsWith(label, StringComparison.OrdinalIgnoreCase) ? note : $"{label}: {note}";

    public static bool IsRecoveredKind(RecoveryKind k) => k is RecoveryKind.Deleted or RecoveryKind.ChatDeleted or RecoveryKind.Recovered or RecoveryKind.NotInActive;

    /// <summary>The recovered mark of a record from its Recovered value, its In Active Database value and its
    /// <see cref="OriginOf">Record Origin</see>; LEXIS's Recovered comes first.</summary>
    public static string RecoveredOf(string recovered, string inActive, string origin = "") =>
        recovered.Trim() is { Length: > 0 } r && r.ToLowerInvariant() is not ("no" or "0" or "false") ? r
        : origin != "" ? origin
        : inActive.Trim().ToLowerInvariant() is "no" or "0" or "false" ? "Not in the active database" : "";

    /// <summary>A LEAPP Record Origin other than Live ("Recovered", "Earlier version") with its recovery method and
    /// location, "" for a live record.</summary>
    public static string OriginOf(string origin, IEnumerable<string> how) =>
        origin.Trim() is { Length: > 0 } o && !o.Equals("live", StringComparison.OrdinalIgnoreCase)
            ? string.Join(" · ", how.Select(h => h.Trim()).Where(h => h != "").Prepend(o)) : "";

    static readonly Regex StatusColumn = new(@"^record status$", RegexOptions.IgnoreCase);
    static readonly Regex ViaColumn = new(@"^recovered via$", RegexOptions.IgnoreCase);
    static readonly Regex RecoveredAsColumn = new(@"^recovered as$", RegexOptions.IgnoreCase);
    static readonly Regex ChatInActiveColumn = new(@"^chat in active database$", RegexOptions.IgnoreCase);
    // Signal's "Edit" ("Replaced by edit") is not an edit mark
    static readonly Regex EditedColumn = new(@"^(edited|edited at)$", RegexOptions.IgnoreCase);
    static readonly Regex EditHistoryColumn = new(@"^edit history$", RegexOptions.IgnoreCase);

    /// <summary>A direction cell that says neither sent nor received: empty, "Unknown", or a module's "Other (record type
    /// 20)". Seen on real reports: Discord's API cache, WeChat, GroupMe, Session, Signal leave such cells.</summary>
    public static bool NoDirection(string v) => v.Trim() is var t && (t == "" || t.StartsWith("unknown", StringComparison.OrdinalIgnoreCase)
        || t.StartsWith("other", StringComparison.OrdinalIgnoreCase));

    /// <summary>The one rule for the kind of a record (spec §2.1): Record Status first, which overrides every other mark;
    /// then, for reports made before it, the fixed LEXIS strings of Recovered As and Recovered, In Active Database = No
    /// (never a deletion: an unreadable active database also wrote No), Record Origin, and any other mark as Recovered.</summary>
    public static (RecoveryKind Kind, string Via) RecoveryOf(string status, string via, string recoveredAs, string recovered, string inActive, string origin)
    {
        via = via.Trim().ToLowerInvariant();
        switch (status.Trim().ToLowerInvariant())
        {
            case "deleted": return (RecoveryKind.Deleted, via);
            case "chat deleted": return (RecoveryKind.ChatDeleted, via);
            case "not compared": return (RecoveryKind.NotCompared, via);
            case "earlier version": return (RecoveryKind.EarlierVersion, via);
        }
        var ras = recoveredAs.Trim().ToLowerInvariant();
        if (ras == "earlier version of a live row") return (RecoveryKind.EarlierVersion, "carving");
        if (ras is "row no longer in table" or "deleted cell, row id lost" || ras.StartsWith("search index entry")) return (RecoveryKind.Deleted, "carving");
        var rec = recovered.Trim();
        if (rec.StartsWith("Deleted:", StringComparison.OrdinalIgnoreCase))
            return (RecoveryKind.Deleted, rec.Contains("carved from", StringComparison.OrdinalIgnoreCase) ? "carving"
                : rec.Contains("from backup", StringComparison.OrdinalIgnoreCase) ? "backup" : via);
        if (inActive.Trim().ToLowerInvariant() is "no" or "0" or "false") return (RecoveryKind.NotInActive, via);
        switch (origin.Trim().ToLowerInvariant())
        {
            case "earlier version": return (RecoveryKind.EarlierVersion, via);
            case "" or "live": break;
            default: return (RecoveryKind.Recovered, via);
        }
        return ras != "" || (rec != "" && rec.ToLowerInvariant() is not ("no" or "0" or "false")) ? (RecoveryKind.Recovered, via) : (RecoveryKind.None, via);
    }

    /// <summary>The short label of a record's kind, as the bubble, the table and the HTML show it.</summary>
    public static string LabelOf(RecoveryKind kind, string via) => kind switch
    {
        RecoveryKind.Deleted => via switch { "backup" => Loc.T("Deleted · recovered from backup"), "carving" => Loc.T("Deleted · carved"), _ => Loc.T("Deleted") },
        RecoveryKind.ChatDeleted => Loc.T("Message live · chat deleted (as recorded)"),
        RecoveryKind.Recovered => Loc.T("Recovered"),
        RecoveryKind.NotInActive => Loc.T("Not in the active database (as recorded)"),
        RecoveryKind.NotCompared => Loc.T("In a backup · active database not compared"),
        RecoveryKind.EarlierVersion => Loc.T("Earlier version (edit)"),
        _ => "",
    };

    /// <summary>Whether the columns carry any recovery mark <see cref="RecoveryOf"/> reads.</summary>
    public static bool HasRecoveryColumns(IEnumerable<ColumnInfo> cols) => cols.Any(c => RecoveredColumn.IsMatch(c.Display) || InActiveColumn.IsMatch(c.Display)
        || OriginColumn.IsMatch(c.Display) || StatusColumn.IsMatch(c.Display) || RecoveredAsColumn.IsMatch(c.Display) || ChatInActiveColumn.IsMatch(c.Display));

    /// <summary>The kind of each record of a table with these columns (by <see cref="RecoveryOf"/>), null when it has no recovery column.</summary>
    public static Func<object?[], (RecoveryKind Kind, string Via)>? RecoveryReader(IReadOnlyList<ColumnInfo> cols)
    {
        if (!HasRecoveryColumns(cols)) return null;
        var list = cols.ToList();
        int Ix(Regex rx) => list.FindIndex(c => rx.IsMatch(c.Display));
        int st = Ix(StatusColumn), via = Ix(ViaColumn), ras = Ix(RecoveredAsColumn), rec = Ix(RecoveredColumn), ina = Ix(InActiveColumn), org = Ix(OriginColumn);
        string S(object?[] v, int i) => i < 0 ? "" : v[i]?.ToString() ?? "";
        return v => RecoveryOf(S(v, st), S(v, via), S(v, ras), S(v, rec), S(v, ina), S(v, org));
    }

    /// <summary>"Edited", "Edited (value)" or "" from an Edited / Edited At value: No, 0, false and empty mean not edited.</summary>
    public static string EditedOf(string value) => value.Trim() is var v && NoValue.Contains(v) ? ""
        : v.ToLowerInvariant() is "yes" or "true" or "1" ? Loc.T("Edited") : Loc.T("Edited ({0})", v);

    /// <summary>The column naming the local account each row belongs to, if the artifact has one.</summary>
    public static ColumnInfo? AccountOf(ArtifactInfo a) => a.Columns.FirstOrDefault(c => AccountColumn.IsMatch(c.Display));

    /// <summary>The column naming the app install each row comes from (LEXIS "App": WhatsApp, WhatsApp Business, WhatsApp
    /// (Android user 10)…), read as AccountsOverview reads it.</summary>
    public static ColumnInfo? AppColumnOf(ArtifactInfo a) => a.Columns.FirstOrDefault(c => AccountRoster.Norm(c) == "app");

    /// <summary>A local account as the chat tree names it: its name, else another identifier of it (<see
    /// cref="ConversationItem.AccountName"/>), with its id; either alone when the other is not recorded, "Unidentified
    /// Account" when neither is.</summary>
    public static string AccountTitle(string account, string name) =>
        (account, name) switch { ("", "") => "Unidentified Account", ("", _) => name, (_, "") => account, _ when name == account => account, _ => $"{name} ({account})" };

    /// <summary>Per local account, App value and chat type (<see cref="ConversationItem.TypeOf"/>): the chats and messages, most
    /// messages first, in one pass over the table. Counts the people other than the local account per chat as Build's
    /// participants do (the sender ID, else the sender, of each message not sent).</summary>
    public static IReadOnlyList<ChatGroup> Groups(SqliteConnection con, ArtifactInfo a)
    {
        var cols = ArtifactQuery.ExistingColumns(con, a);
        if (cols.Count == 0) return []; // no such table
        ColumnInfo? Have(ColumnInfo? c) => c is not null && cols.Contains(c) ? c : null;
        // NULL as '', as the chat key reads it, so one chat's rows sort together
        static string Sql(ColumnInfo? c) => c is null ? "''" : $"COALESCE(CAST({ArtifactQuery.Q(c.Sql)} AS TEXT), '')";
        var cv = a.Conversation!;
        var (acc, app) = (Have(AccountOf(a)), Have(AppColumnOf(a)));
        // the name, else the first other identifier recorded: as Build reads AccountName
        var names = AccountNameColumns(a.Columns).Where(cols.Contains).Select(c => $"NULLIF({Sql(c)}, '')").ToList();
        var name = names.Count == 0 ? "''" : $"COALESCE({string.Join(", ", names)}, '')";
        var userId = Have(a.Columns.FirstOrDefault(c => AccountUserIdColumn.IsMatch(c.Display)));
        var (key, dir, sender) = (Have(a.Column(cv.Discriminator)), Have(a.Column(cv.Direction)), Have(a.Column(cv.Sender)));
        var senderId = cols.FirstOrDefault(c => SenderIdColumn.IsMatch(c.Display));
        var stated = cols.FirstOrDefault(c => ConversationItem.ChatTypeColumn.IsMatch(c.Display));
        // The kind of each row by the same C# rule as Build (RecoveryOf), only when the table carries a recovery mark: the
        // common case keeps its plain query. Keyless recovered rows are their own bucket, ordered apart so no chat counts twice.
        var (src, kind) = (ArtifactQuery.Q(a.TableName), "0");
        if (HasRecoveryColumns(cols))
        {
            ColumnInfo? C(Regex rx) => cols.FirstOrDefault(c => rx.IsMatch(c.Display));
            con.CreateFunction("lexis_kind", (string st, string via, string ras, string rec, string ina, string org) =>
                (int)RecoveryOf(st, via, ras, rec, ina, org).Kind, isDeterministic: true);
            src = $"(SELECT *, lexis_kind({Sql(C(StatusColumn))}, {Sql(C(ViaColumn))}, {Sql(C(RecoveredAsColumn))}, {Sql(C(RecoveredColumn))}, " +
                  $"{Sql(C(InActiveColumn))}, {Sql(C(OriginColumn))}) AS _lexis_kind FROM {src})";
            kind = "_lexis_kind";
        }
        const string recoveredKinds = "(1, 2, 3, 4)"; // Deleted, ChatDeleted, Recovered, NotInActive (MessageItem.IsRecovered)
        var cia = $"NULLIF(LOWER(TRIM({Sql(cols.FirstOrDefault(c => ChatInActiveColumn.IsMatch(c.Display)))})), '')";
        using var cmd = con.CreateCommand();
        cmd.CommandText = $"SELECT {Sql(acc)}, MAX({name}), {Sql(app)}, {Sql(key)}, {Sql(dir)}, {Sql(sender)}, {Sql(senderId)}, " +
                          $"SUM({kind} <> {(int)RecoveryKind.EarlierVersion}), MAX({Sql(userId)}), ({Sql(key)} = '' AND {kind} IN {recoveredKinds}), " +
                          $"SUM({kind} IN {recoveredKinds}), COALESCE(MIN({cia}), ''), COALESCE(MAX({cia}), ''), MAX({Sql(stated)}) " +
                          $"FROM {src} GROUP BY 1, 3, 4, 5, 6, 7, 10 ORDER BY 1, 3, 4, 10";
        // One chat at a time, its rows together: memory follows the groups, not the chats. TypeOf needs no more than none, one,
        // two or several writers and whether the chat ID wrote: the first two senders, not every sender.
        // ponytail: groups grow with the distinct accounts and App values, as the tree's nodes do; cap both if a table needs it
        var groups = new Dictionary<(string Account, string App, string Type), (string Name, string Id, long Chats, long Messages, long Recovered, long Flagged)>();
        (string Account, string App, string Key, bool Unassoc)? k = null;
        (string Name, string Id, string? Other, string? Second, bool Many, bool KeyWrote, long Messages, long Recovered, string CiaMin, string CiaMax, string Stated) chat =
            ("", "", null, null, false, false, 0, 0, "", "", "");
        static string Max(string x, string y) => string.CompareOrdinal(x, y) > 0 ? x : y;
        static string Min(string x, string y) => x == "" ? y : y == "" ? x : string.CompareOrdinal(x, y) < 0 ? x : y;
        void Fold()
        {
            if (k is not { } c) return;
            var g = (c.Account, c.App, ConversationItem.TypeOf(a, c.Key, chat.Many ? 3 : chat.Second is not null ? 2 : chat.Other is null ? 0 : 1, c.Unassoc, chat.KeyWrote, chat.Stated));
            var e = groups.GetValueOrDefault(g, (Name: "", Id: "", Chats: 0L, Messages: 0L, Recovered: 0L, Flagged: 0L));
            // ConversationItem.Status is not Live: the bucket, a chat whose rows all say Chat In Active Database = No, or a recovered message
            var flagged = c.Unassoc || (chat.CiaMin == "no" && chat.CiaMax == "no") || chat.Recovered > 0;
            groups[g] = (Max(chat.Name, e.Name), Max(chat.Id, e.Id), e.Chats + 1, e.Messages + chat.Messages, e.Recovered + chat.Recovered, e.Flagged + (flagged ? 1 : 0));
        }
        using var r = cmd.ExecuteReader();
        string T(int i) => r.GetString(i);
        while (r.Read())
        {
            var unassoc = r.GetInt64(9) != 0;
            if ((T(0), T(2), T(3), unassoc) != k) { Fold(); k = (T(0), T(2), T(3), unassoc); chat = ("", "", null, null, false, false, 0, 0, "", "", ""); }
            chat.Recovered += r.GetInt64(10);
            chat.CiaMin = Min(chat.CiaMin, T(11));
            chat.CiaMax = Max(chat.CiaMax, T(12));
            chat.Stated = Max(chat.Stated, T(13));
            chat.Name = Max(T(1), chat.Name);
            chat.Id = Max(T(8), chat.Id);
            var who = T(6) != "" ? T(6) : T(5);
            if (!(dir is not null && cv.IsSent(T(4))) && who != "")
            {
                if (chat.Other is null) chat.Other = who;
                else if (chat.Other != who && chat.Second is null) chat.Second = who;
                else if (chat.Other != who && chat.Second != who) chat.Many = true;
                chat.KeyWrote |= T(3) != "" && (T(5).Equals(T(3), StringComparison.OrdinalIgnoreCase) || T(6).Equals(T(3), StringComparison.OrdinalIgnoreCase));
            }
            chat.Messages += r.GetInt64(7);
        }
        Fold();
        return [.. groups.Select(x => new ChatGroup(x.Key.Account, x.Value.Name, x.Key.App, x.Key.Type, x.Value.Chats, x.Value.Messages, x.Value.Id, x.Value.Recovered, x.Value.Flagged))
            .OrderByDescending(g => g.Messages)];
    }

    /// <summary>Per local account (one "" entry when the artifact records none): its name, chats and messages, most messages first.</summary>
    public static IReadOnlyList<(string Account, string Name, long Chats, long Messages)> Accounts(SqliteConnection con, ArtifactInfo a) =>
        [.. Groups(con, a).GroupBy(g => g.Account)
            .Select(g => (Account: g.Key, Name: g.Select(x => x.Name).Max(StringComparer.Ordinal) ?? "", Chats: g.Sum(x => x.Chats), Messages: g.Sum(x => x.Messages)))
            .OrderByDescending(x => x.Messages)];

    /// <summary>The row ids of <paramref name="a"/> of that local account and App value ("" = not recorded); null when neither
    /// filter applies. A filter on a column the artifact or its table lacks is ignored, as <see cref="Groups"/> counts those
    /// rows under "".</summary>
    public static IReadOnlyCollection<long>? RowsOf(SqliteConnection con, ArtifactInfo a, string? account, string? app)
    {
        var have = ArtifactQuery.ExistingColumns(con, a);
        List<long>? rowIds = null;
        foreach (var (value, col) in new[] { (Value: account, Col: AccountOf(a)), (Value: app, Col: AppColumnOf(a)) })
        {
            if (value is null || col is null || !have.Contains(col)) continue;
            using var cmd = con.CreateCommand();
            // as text, like Groups and ColumnFilter: an account stored as a number matches its digits
            cmd.CommandText = $"SELECT rowid FROM {ArtifactQuery.Q(a.TableName)} WHERE COALESCE(CAST({ArtifactQuery.Q(col.Sql)} AS TEXT), '') = @v";
            cmd.Parameters.AddWithValue("@v", value);
            var ids = new List<long>();
            using (var r = cmd.ExecuteReader()) while (r.Read()) ids.Add(r.GetInt64(0));
            rowIds = rowIds is null ? ids : rowIds.Intersect(ids).ToList();
        }
        return rowIds;
    }

    /// <summary>Each chat's picture (spec 2026-11-06 §4): the image of a "… Profile Photos" artifact of the chat's app whose JID
    /// is the chat ID and whose App value is the chat's (<see cref="ProfilePhotos.Find"/>: a photo artifact without an App column,
    /// or a chat without an App value and one App value holding the JID, match on the JID alone); else the
    /// picture of the contact record the chat ID matches (<see cref="ContactDirectory"/>); else none, and the list shows initials.</summary>
    public static void SetPhotos(SqliteConnection con, CaseSession s, IEnumerable<ConversationItem> chats)
    {
        var byCategory = new Dictionary<string, ProfilePhotos>();
        foreach (var byArt in chats.Where(c => !c.Unassociated && c.Artifact is not null).GroupBy(c => c.Artifact!))
        {
            var category = byArt.Key.Category;
            if (!byCategory.TryGetValue(category, out var photos)) byCategory[category] = photos = new ProfilePhotos(con, s, category);
            ContactDirectory? dir = null;
            foreach (var c in byArt)
                c.Photo = photos.Find(c.App, c.Key)?.Picture ?? (dir ??= new ContactDirectory(con, s, byArt.Key)).Find(c.Key)?.Picture;
        }
    }

    /// <summary>Groups the rows into chats; with <paramref name="account"/> and <paramref name="app"/> only the rows of that
    /// local account and App value ("" = not recorded). A filter on a column the artifact or its table lacks is ignored, as
    /// <see cref="Groups"/> counts those rows under "".</summary>
    public static ConversationSet Build(SqliteConnection con, CaseSession s, ArtifactInfo a, int max, IReadOnlyCollection<long>? rowIds = null,
        string? account = null, string? app = null)
    {
        var have = ArtifactQuery.ExistingColumns(con, a);
        if (RowsOf(con, a, account, app) is { } mine) rowIds = rowIds is null ? mine : rowIds.Intersect(mine).ToList();
        var cv = a.Conversation!;
        var resolver = new MediaResolver(s);
        var time = a.Column(cv.Time);
        var page = ArtifactQuery.Query(con, a, new PageRequest(0, max, SortColumn: time?.Sql, RowIds: rowIds));
        var cols = page.Columns.ToList();
        int Ix(string? name) => a.Column(name) is { } c ? cols.IndexOf(c) : -1;
        int iKey = Ix(cv.Discriminator), iLabel = Ix(cv.LabelColumn), iText = Ix(cv.Text), iDir = Ix(cv.Direction),
            iTime = Ix(cv.Time), iSender = Ix(cv.Sender), iMedia = Ix(cv.Media);
        var extra = cv.Extra.Select(Ix).Where(i => i >= 0).ToList();
        var iSenderId = cols.FindIndex(c => SenderIdColumn.IsMatch(c.Display));
        var iNames = AccountNameColumns(cols).Select(c => cols.IndexOf(c)).ToArray();
        int iAccount = cols.FindIndex(c => AccountColumn.IsMatch(c.Display)),
            iUserId = cols.FindIndex(c => AccountUserIdColumn.IsMatch(c.Display));
        var iApp = AppColumnOf(a) is { } appCol ? cols.IndexOf(appCol) : -1;
        var record = cols.Select((c, i) => (c, i)).Where(x => RecordColumn.IsMatch(x.c.Display)).Select(x => x.i).ToList();
        string F(object?[] v, int i) => i < 0 ? "" : ValueFormatter.Format(v[i], cols[i]);
        // A chat's ID, account and App value as Groups and the account/App filter read them (CAST AS TEXT), so the tree's counts
        // match this list: Format shows every blob as "<N bytes>", merging distinct IDs of one length, and a datetime column as a date.
        // ponytail: a REAL reads "5" where SQLite's CAST gives "5.0" (same chats, other text); sender and direction still go through
        // F, so a BLOB sender column can count fewer people than Groups. Mirror SQLite's %!.15g / CAST there if such a column turns up.
        string Id(object?[] v, int i) => i < 0 ? "" : v[i] is byte[] b ? System.Text.Encoding.UTF8.GetString(b)
            : Convert.ToString(v[i], System.Globalization.CultureInfo.InvariantCulture) ?? "";
        var geo = GeoExtractor.GeoPairs(a).Select(p => (Lat: cols.IndexOf(p.Lat), Lon: cols.IndexOf(p.Lon))).Where(p => p.Lat >= 0 && p.Lon >= 0).ToList();
        var iMsgId = cols.FindIndex(c => GeoExtractor.MessageIdRx().IsMatch(c.Display));
        var iSysEvent = cols.FindIndex(c => SystemEventColumn.IsMatch(c.Display));
        var iStated = cols.FindIndex(c => ConversationItem.ChatTypeColumn.IsMatch(c.Display));
        int iRecovered = cols.FindIndex(c => RecoveredColumn.IsMatch(c.Display)), iInActive = cols.FindIndex(c => InActiveColumn.IsMatch(c.Display)),
            iOrigin = cols.FindIndex(c => OriginColumn.IsMatch(c.Display));
        var how = cols.Select((c, i) => (c, i)).Where(x => HowColumn.IsMatch(x.c.Display)).Select(x => x.i).ToList();
        var kindOf = RecoveryReader(cols);
        int iChatIn = cols.FindIndex(c => ChatInActiveColumn.IsMatch(c.Display)), iEdited = cols.FindIndex(c => EditedColumn.IsMatch(c.Display)),
            iEditHistory = cols.FindIndex(c => EditHistoryColumn.IsMatch(c.Display));
        int iQuote = cols.FindIndex(c => QuoteColumn.IsMatch(c.Display)), iQuoteBy = cols.FindIndex(c => QuoteAuthorColumn.IsMatch(c.Display)),
            iReply = cols.FindIndex(c => ReplyIdColumn.IsMatch(c.Display)), iReactions = cols.FindIndex(c => ReactionsColumn.IsMatch(c.Display));
        var sysFlag = cols.Select((c, i) => (c, i)).Where(x => x.i != iText && SystemFlagColumn.IsMatch(x.c.Display)).Select(x => x.i).ToList();
        // The message's own type before the chat's (Wire's Conversation Type "One-on-one", Teams' Thread Type "chat"): the kind says what the record was.
        var sysType = cols.Select((c, i) => (c, i)).Where(x => x.i != iText && TypeColumn.IsMatch(x.c.Display))
            .OrderBy(x => ContainerTypeColumn.IsMatch(x.c.Display)).Select(x => x.i).ToList();
        bool IsSystem(object?[] v) => sysFlag.Any(i => F(v, i).Trim().ToLowerInvariant() is "1" or "true" or "yes")
                                      || sysType.Any(i => SystemValue.IsMatch(F(v, i).Trim()));
        var describe = cols.Select((c, i) => (c, i)).Where(x => x.i != iText && DescribeColumn.IsMatch(x.c.Display)).Select(x => x.i).ToList();
        var describeNamed = cols.Select((c, i) => (c, i)).Where(x => x.i != iText && !extra.Contains(x.i) && NamedDescribeColumn.IsMatch(x.c.Display)).Select(x => x.i).ToList();
        var attach = cols.Select((c, i) => (c, i)).Where(x => x.i != iText && !x.c.IsMedia && !extra.Contains(x.i) && AttachmentColumn.IsMatch(x.c.Display)).Select(x => x.i).ToList();
        var sources = (a.SourcePath ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.Replace('\\', '/')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool SourceValue(string v) => sources.Contains(v.Replace('\\', '/'));
        // The attachment a row records when the report holds no file of it: shown, not inferred, so a missing file is not a text message.
        string AttachmentOf(object?[] v, string text)
        {
            var vals = attach.Select(i => (cols[i].Display, V: F(v, i).Trim())).Where(x => !NoValue.Contains(x.V) && !SourceValue(x.V)).ToList();
            var desc = describe.Select(i => F(v, i).Trim()).Where(d => MediaDescriptor.IsMatch(d) && d != text.Trim()).ToList();
            // A type, format or count says what kind of attachment, not that a file was there ("location", "link"):
            // a line needs a file named, a descriptor or a size, and only a named file is said to be missing.
            var named = desc.Count > 0 || vals.Any(x => !QualifierColumn.IsMatch(x.Display) && FileRef.IsMatch(x.V));
            if (!named && !vals.Any(x => SizeColumn.IsMatch(x.Display))) return "";
            return string.Join(" · ", vals.Select(x => $"{x.Display}: {x.V}").Concat(desc)) + (named ? " · file not in the report" : "");
        }
        var wechat = (a.Module + " " + a.Name).Contains("wechat", StringComparison.OrdinalIgnoreCase);
        var linked = geo.Count == 0 && iMsgId >= 0 ? GeoExtractor.ByMessageId(con, s.Manifest, a) : [];
        GeoPoint? Where(RecordRow r)
        {
            foreach (var (la, lo) in geo)
                if (GeoExtractor.Coord(r.Values[la], r.Values[lo]) is var (lat, lon))
                    return new GeoPoint(lat, lon, a.Name, a.TableName, r.RowId, F(r.Values, iTime), "");
            return linked.Count > 0 ? linked.GetValueOrDefault(F(r.Values, iMsgId)) : null;
        }

        var lids = new Lazy<IReadOnlyDictionary<string, CrossDevice.LidContact>>(() => CrossDevice.Lids(s, con));
        CrossDevice.LidContact? LidOf(string v) => v.EndsWith("@lid", StringComparison.OrdinalIgnoreCase)
            && CrossDevice.Identify(v, false, false, null, false) is { Kind: "WhatsApp LID" } k ? lids.Value.GetValueOrDefault(k.Key) : null;

        var groups = new Dictionary<(string, string, string, bool), ConversationItem>();
        foreach (var r in page.Rows)
        {
            var key = Id(r.Values, iKey);
            var acct = Id(r.Values, iAccount);
            var rowApp = Id(r.Values, iApp);
            var (kind, via) = kindOf?.Invoke(r.Values) ?? (RecoveryKind.None, "");
            // keyless recovered rows are one bucket, never a chat; live keyless rows stay "(no thread)"
            var unassoc = key == "" && IsRecoveredKind(kind);
            if (!groups.TryGetValue((acct, rowApp, key, unassoc), out var conv))
            {
                var label = F(r.Values, iLabel);
                groups[(acct, rowApp, key, unassoc)] = conv = new ConversationItem { Key = key, Account = acct, AccountName = iNames.Select(i => F(r.Values, i)).FirstOrDefault(v => v != "") ?? "",
                    AccountUserId = Id(r.Values, iUserId), App = rowApp, Artifact = a, Columns = cols, Unassociated = unassoc,
                    Label = unassoc ? "Not associated with a chat" : label != "" ? label : (key != "" ? key : "(no thread)") };
            }
            if (string.CompareOrdinal(F(r.Values, iStated), conv.StatedType) > 0) conv.StatedType = F(r.Values, iStated); // as Groups: MAX
            var sent = iDir >= 0 && cv.IsSent(F(r.Values, iDir));
            var sender = sent && !string.IsNullOrEmpty(cv.SentStaticLabel) ? cv.SentStaticLabel : F(r.Values, iSender);
            var senderId = F(r.Values, iSenderId);
            // A WhatsApp LID sender the report links to a phone (iOS LID.sqlite, Android jid_map) is named by it; the LID stays its ID.
            var lid = sent ? null : LidOf(senderId != "" ? senderId : sender);
            if (lid is not null && (sender == "" || sender == senderId || LidOf(sender) is not null))
                (senderId, sender) = (senderId != "" ? senderId : sender, lid.Name != "" ? lid.Name : "+" + lid.PhoneJid.Split('@')[0]);
            var media =iMedia >= 0 ? resolver.Resolve(con, r.Values[iMedia]) : [];
            // An empty body takes its text from the row's stored markup (WeChat keeps voice, calls, cards… in another column),
            // unless the media shown already says what it is.
            var text = MessageText.Readable(F(r.Values, iText), media.Count > 0 ? null : r.Values.Where((_, i) => i != iText).OfType<string>());
            if (wechat) text = MessageText.WeChatEmoji(text);
            // Still nothing to show: a column describing the record (Telegram's Action Data, WeChat's stored content,
            // WhatsApp's Call Result), or the app event the artifact names in its System Event column.
            var sysEvent = F(r.Values, iSysEvent).Trim();
            if (text.Trim() == "" && media.Count == 0 && sysEvent != "") text = $"System Message: {sysEvent}";
            if (text.Trim() == "" && media.Count == 0 && describe.Select(i => F(r.Values, i)).FirstOrDefault(v => v.Trim() != "" && !v.TrimStart().StartsWith('<') && !MediaDescriptor.IsMatch(v.Trim())) is { } d) text = d;
            var kindText = sysType.Select(i => F(r.Values, i).Trim()).FirstOrDefault(v => v != "") is { } k ? (long.TryParse(k, out _) ? $"Type {k}" : k) : "";
            // Named values say what the record held, the kind (when stated) what it was: "Call · Call Duration (seconds): 95".
            if (text.Trim() == "" && media.Count == 0
                && string.Join(" · ", describeNamed.Select(i => (cols[i].Display, V: F(r.Values, i).Trim())).Where(x => !NoValue.Contains(x.V)).Select(x => $"{x.Display}: {x.V}")) is { Length: > 0 } named)
                text = kindText != "" ? $"{kindText} · {named}" : named;
            conv.Messages.Add(new MessageItem
            {
                RowId = r.RowId, Raw = r.Values, Text = text, Sender = sender, Time = F(r.Values, iTime), IsSent = sent,
                DirectionUnknown = iDir < 0 || NoDirection(F(r.Values, iDir)),
                Epoch = iTime >= 0 && cols[iTime].IsDateTime && ValueFormatter.TryEpoch(r.Values[iTime], out var epoch) ? epoch.ToUnixTimeSeconds() : null,
                IsSystem = sysEvent != "" || IsSystem(r.Values),
                Kind = kindText,
                SenderId = senderId, SenderPhone = lid?.PhoneJid ?? "",
                SourceRecord = string.Join(" · ", record.Select(i => (cols[i].Display, V: F(r.Values, i))).Where(x => x.V != "").Select(x => $"{x.Display} {x.V}")),
                Extra = string.Join(" · ", extra.Select(i => $"{cols[i].Display}: {F(r.Values, i)}").Where(x => !x.EndsWith(": "))),
                Media = media,
                Attachment = media.Count > 0 ? "" : AttachmentOf(r.Values, text),
                Location = Where(r),
                MessageId = F(r.Values, iMsgId),
                ReplyToId = F(r.Values, iReply) is var rid && rid != "0" ? rid : "",
                Recovered = RecoveredOf(F(r.Values, iRecovered), F(r.Values, iInActive), OriginOf(F(r.Values, iOrigin), how.Select(i => F(r.Values, i)))),
                Recovery = kind, RecoveredVia = via, ChatInActive = F(r.Values, iChatIn).Trim(),
                Edited = EditedOf(F(r.Values, iEdited)), EditHistory = F(r.Values, iEditHistory).Trim(),
                Quote = F(r.Values, iQuote) is { Length: > 0 } q ? (F(r.Values, iQuoteBy) is { Length: > 0 } by ? $"{by}: {q}" : q) : "",
                Reactions = F(r.Values, iReactions).Trim(),
            });
        }
        // ponytail: shared within one artifact's list; a list joining artifacts relies on each holding its own folders
        foreach (var shared in groups.Values.Where(c => c.AccountUserId != "").GroupBy(c => c.AccountUserId)
                     .Where(g => g.Select(c => c.Account).Distinct().Count() > 1))
            foreach (var c in shared) c.AccountUserId = "";
        if (iReply >= 0 && iMsgId >= 0)
            foreach (var c in groups.Values)
            {
                var byId = c.Messages.Where(m => m.MessageId != "").GroupBy(m => m.MessageId).ToDictionary(g => g.Key, g => g.First());
                foreach (var m in c.Messages.Where(m => m.ReplyToId != "")) m.ReplyTo = byId.GetValueOrDefault(m.ReplyToId);
            }
        // Label-less threads take the first counterpart that is not the local user.
        foreach (var c in groups.Values.Where(c => !c.Unassociated && c.Label == c.Key).ToList())
            if (c.Messages.FirstOrDefault(m => !m.IsSent && m.Sender != "") is { } m) groups[(c.Account, c.App, c.Key, false)] = Relabel(c, m.Sender);
        return new ConversationSet(groups.Values.OrderByDescending(c => c.LastTime).ToList(), cols, page.Total > max);
    }

    static ConversationItem Relabel(ConversationItem c, string label)
    {
        var n = new ConversationItem { Key = c.Key, Account = c.Account, AccountName = c.AccountName, AccountUserId = c.AccountUserId, App = c.App, Artifact = c.Artifact,
            Columns = c.Columns, Label = $"{label} ({c.Key})", Unassociated = c.Unassociated, StatedType = c.StatedType };
        n.Messages.AddRange(c.Messages);
        return n;
    }
}

/// <summary>A picture as a "… Profile Photos" record states it: the image, and the artifact, row, JID and App value of the record.</summary>
public sealed record ProfilePhoto(MediaRef Picture, ArtifactInfo Artifact, long RowId, string Jid, string App);

/// <summary>The records of the "… Profile Photos" artifacts of one category (spec 2026-11-06 §4), by App value and JID; an
/// artifact without an App column is keyed on App "". The chat list, the chat details and the participants read the same records.</summary>
public sealed class ProfilePhotos
{
    readonly SqliteConnection _con;
    readonly MediaResolver _media;
    readonly Dictionary<(string App, string Jid), (ArtifactInfo A, long Row, object? Raw)> _by = [];
    readonly ILookup<string, string> _apps; // JID → the App values holding a record of it

    public ProfilePhotos(SqliteConnection con, CaseSession s, string category)
    {
        _con = con;
        _media = new MediaResolver(s);
        foreach (var p in s.Manifest.Artifacts.Where(x => x.Category == category && x.Name.EndsWith("Profile Photos", StringComparison.OrdinalIgnoreCase)))
        {
            var cols = ArtifactQuery.ExistingColumns(con, p).ToList();
            int jid = cols.FindIndex(c => c.Display == "JID"), app = cols.FindIndex(c => c.Display == "App"), pic = cols.FindIndex(c => c.IsMedia);
            if (jid < 0 || pic < 0) continue;
            foreach (var r in ArtifactQuery.All(con, p))
                _by.TryAdd((app < 0 ? "" : ValueFormatter.Format(r.Values[app], cols[app]), ValueFormatter.Format(r.Values[jid], cols[jid])), (p, r.RowId, r.Values[pic]));
        }
        _apps = _by.Keys.ToLookup(k => k.Jid, k => k.App);
    }

    /// <summary>The record whose JID is <paramref name="jid"/> and whose App value is <paramref name="app"/>, else the record of an
    /// artifact without an App column; for a chat that records no App value (WhatsApp's backups), the record of the one App
    /// value holding that JID, none when two do. Null when there is none or its file is not an image.</summary>
    public ProfilePhoto? Find(string app, string jid)
    {
        var at = _by.ContainsKey((app, jid)) ? app : _by.ContainsKey(("", jid)) ? "" : app == "" && _apps[jid].ToList() is [var only] ? only : null;
        if (at is null) return null;
        var hit = _by[(at, jid)];
        return _media.Resolve(_con, hit.Raw).FirstOrDefault(m => m.IsImage) is { } pic ? new ProfilePhoto(pic, hit.A, hit.Row, jid, at) : null;
    }

    /// <summary>The record of a party as the COE keys it (CrossDevice.Identify: "tel:+" and every digit of a phone JID).</summary>
    public ProfilePhoto? FindParty(string app, string party) =>
        _apps.Select(x => x.Key).FirstOrDefault(j => CrossDevice.Identify(j, false, false, null, false)?.Key == party) is { } jid ? Find(app, jid) : null;
}
