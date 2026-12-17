using System.Text.Json.Serialization;

namespace AleappReader.Core.Coe;

public enum CoeLane { Device, Positions, Communications, Media }

public enum CoeAnchorKind { Period, Subject, App, File, Place, Term, Record }

/// <summary>Period: Keys = [fromEpoch, toEpoch]; Record: Keys = [deviceIndex, tableName, rowid]; numbers in invariant culture.
/// Term (an element: a number, an account, a text): Keys = [the search, in LEXIS' search syntax]. File: Keys = "n:&lt;file name&gt;"
/// (searched on every device) and "r:&lt;deviceIndex&gt;:&lt;media reference&gt;" (the file's references on that device).
/// Place: Keys = [latitude, longitude, radius in metres]. App: Keys = "n:&lt;the name or package as typed&gt;" and then
/// "p:&lt;package or bundle id&gt;" for each app found with it on the devices. Subject: Keys = its identifiers as typed (numbers,
/// accounts, e-mail addresses). See <see cref="CoeAnchorMatch"/>.</summary>
public sealed record CoeAnchor(CoeAnchorKind Kind, IReadOnlyList<string> Keys, string Shown, string Source);

/// <summary>Before/After in seconds around the anchor (a period, the instant of a record, each record of an element, a
/// file, a place or an app). One anchor, or elements together (the records all of them find) with at most one period, which
/// keeps the records dated in it.</summary>
public sealed record CoeFocus(IReadOnlyList<CoeAnchor> Anchors, long Before, long After)
{
    [JsonIgnore] public CoeAnchor? Period => Anchors.FirstOrDefault(a => a.Kind == CoeAnchorKind.Period);
    /// <summary>Task 112: an element followed in the whole extraction (no period) whose dated records are more than
    /// <see cref="CoeAnchorMatch.DatedCap"/> is read a part at a time: <see cref="PartBy"/> divides them, <see cref="Part"/> is the
    /// one read (0 = the earliest). Saved with the version, so each part is a version.</summary>
    public int Part { get; init; }
    public CoePartBy PartBy { get; init; }
}

/// <summary>How the dated records of an element are divided into parts: by <see cref="CoeAnchorMatch.DatedCap"/> records, or by
/// calendar week or month in the COE's zone (a week or month beyond the cap divided by records, empty ones skipped).</summary>
public enum CoePartBy { Records, Week, Month }

public sealed record CoeRef(int Device, string TableName, long RowId, string? TimeColumn);

public enum CoeTier { Primary, Secondary, Hidden }

public sealed record CoeKindInfo(string Kind, CoeLane Lane, CoeTier Tier, string Glyph);

public sealed record CoeEvent(CoeRef Ref, long Epoch, CoeLane Lane, string Kind, string Label,
    string Party, string PartyShown, bool IsSent, RecoveryKind Recovery, string RecoveredVia,
    GeoPoint? Where, IReadOnlyList<MediaRef> Media, string App, bool IsAnchor)
{
    /// <summary>Set by the collector only: tied to the record anchor (same party, same media, place within the radius). The examiner's highlight is CoeLayout.Highlighted.</summary>
    public bool Highlighted { get; init; }
    /// <summary>Why the collector tied it (with Highlighted), the strongest reason found.</summary>
    public CoeTie Tie { get; init; }
    /// <summary>What the tie shares: the name or id both records cite, the party, the metres, the app; "" for the same file.</summary>
    public string TieBy { get; init; } = "";
    /// <summary>The tie in English, {0} for <see cref="TieBy"/>: the AI text writes it, the App translates it (Loc.T).</summary>
    public string TieFormat => Tie switch
    {
        CoeTie.File => "the same file", CoeTie.Identifier => "both records cite {0}", CoeTie.Party => "the same party {0}",
        CoeTie.Place => "a place within {0} m", CoeTie.App => "the same app {0}", _ => "",
    };
    /// <summary>The record's other times in the window, after <see cref="Epoch"/> (its other date columns): R2 looks at all of them.</summary>
    public IReadOnlyList<long> OtherTimes { get; init; } = [];
    /// <summary>The end the record states (CoeCollector.EndOf: an end column, or a duration): a call, an app's time in focus,
    /// a screen or lock state, typing. Null when it states none.</summary>
    public long? End { get; init; }
    /// <summary>The whole text of a message (Label is cut at 120 characters for the lanes); "" for the other events.</summary>
    public string Text { get; init; } = "";
    /// <summary>The same message (or call) recorded again in another artifact of the device, such as each backup of the chat
    /// database: same time, party, direction and text. They are no events of their own.</summary>
    public IReadOnlyList<CoeRef> Copies { get; init; } = [];
    /// <summary>The backup the record was read from (its Backup column), "" for a live database: a backup artifact holds the
    /// same message once per backup file.</summary>
    public string Backup { get; init; } = "";
    /// <summary>The Android package whose data folder holds a communication's source ("com.facebook.orca"), "" when none:
    /// ties the network statistics of that app to the message or call (CoeClusters.LinkedBulk).</summary>
    public string Package { get; init; } = "";
    /// <summary>The hash the app stored with the media of the record (WhatsApp's message_media.file_hash, Media File Hash
    /// (as stored)), "" when it stores none: R5 ties two records carrying the same one, also when neither file is in the report.</summary>
    public string AppHash { get; init; } = "";
    /// <summary>Every filled field of the record, "Header: value" joined by " · " (no media cell, not the message text again):
    /// what a question to the AI reads, where Label holds the first five fields only.</summary>
    public string Detail { get; init; } = "";
    /// <summary>No column of the record says whether it was sent or received (a call log without a direction): IsSent is false
    /// then and says nothing, so the event is written "with" its party, never "received from".</summary>
    public bool DirectionUnknown { get; init; }
    /// <summary>The country a record names for where the phone was (Task 128): the ISO code a call log stores with the call
    /// (Android countryiso, iOS ZISO_COUNTRY_CODE), or the country of an operator's roaming welcome SMS as its text writes it;
    /// "" when it names none. It says which country's network the phone used, not where its user was.</summary>
    public string Country { get; init; } = "";
    /// <summary>Where <see cref="Country"/> comes from: "call" (the call log's code) or "sms" (a roaming welcome SMS); "" with no country.</summary>
    public string CountryVia { get; init; } = "";
    /// <summary>A message received in a group chat: its sender as a <see cref="Party"/> key (Party is the group); "" otherwise.
    /// R6 finds the other side of a group message by it.</summary>
    public string From { get; init; } = "";
    /// <summary>The media the record names: "image", "video", "audio" or "file", from its copy, else from its type column
    /// ("View Once Audio", "Voice note"); "" when it names none.</summary>
    public string MediaKind { get => _mediaKind ?? Media.FirstOrDefault()?.Kind ?? ""; init => _mediaKind = value; }
    readonly string? _mediaKind;
    /// <summary>The record says the message or media is shown once or disappears (view once, ephemeral, disappearing).</summary>
    public bool Ephemeral { get; init; }
    /// <summary>The record names a media whose copy the report does not hold.</summary>
    public bool NoCopy => MediaKind != "" && !Media.Any(m => m.Exists);
    /// <summary>The media the record names and why it cannot be seen, in English for the AI text and the export; "" when it names
    /// no media.</summary>
    public string MediaNote => MediaKind == "" ? "" : MediaKind + (Ephemeral ? ", view once or disappearing: the app keeps no copy"
        : NoCopy ? ", named by the record, no copy in the report" : "");

    /// <summary>The direction and the party as the AI and the export read them: "outgoing call to", "received from"…, "with"
    /// when the record does not say; "party" outside the communications.</summary>
    public string Toward => Lane != CoeLane.Communications ? "party " : DirectionUnknown ? "with (direction not recorded) "
        : Kind == "calls" ? IsSent ? "outgoing call to " : "incoming call from " : IsSent ? "sent to " : "received from ";
}

/// <summary>Why an event is tied to the anchor, strongest first: the same file (ref id or path), a file name or id both records
/// cite on one device, the same party, a place within the radius, the same app (the weakest: every event of the app).</summary>
public enum CoeTie { None, File, Identifier, Party, Place, App }

public enum CoeLinkKind { Sequence, SameParty, SameMedia, SamePlace, OtherSide, DeletedButLogged, CausedBy, AiProposed, CommonParty }

public sealed record CoeLink(CoeRef From, CoeRef To, CoeLinkKind Kind, string Rule, string Explanation, double? Seconds, double? Meters);

public sealed record CoeSegment(long From, long To);

/// <summary>A record that names the anchor's element and holds no time: listed with the COE, never drawn. Label as an event's,
/// Detail every filled field (for a question to the AI).</summary>
public sealed record CoeUndated(CoeRef Ref, string Artifact, string Label, string Detail);

/// <summary>What a Term, File, Place or App anchor found on the devices: how many dated records name the element (each a ★ ANCHOR event)
/// and how many more were left out beyond <see cref="CoeAnchorMatch.DatedCap"/> (the latest); the undated ones, and how many
/// more beyond <see cref="CoeAnchorMatch.UndatedCap"/>.</summary>
public sealed record CoeElement(int Dated, int DatedLeft, IReadOnlyList<CoeUndated> Undated, int UndatedLeft)
{
    /// <summary>The part read of the element's dated records (0 = the earliest), how many parts there are and the dates of
    /// this one; one part when they fit the cap.</summary>
    public int Part { get; init; }
    public int Parts { get; init; } = 1;
    public string PartLabel { get; init; } = "";
    /// <summary>A File anchor: where the file comes from and where it went (<see cref="CoeProvenance"/>); empty otherwise.</summary>
    public IReadOnlyList<CoeFact> Origin { get; init; } = [];
    /// <summary>The events of the windows tied to nothing of the element (not its records, party, file, place or app): left out.</summary>
    public int Unrelated { get; init; }
    /// <summary>A Subject anchor: the devices it owns (one of its identifiers is an account or a SIM line of the device); their
    /// events in the windows are all kept, what the subject did. Empty otherwise.</summary>
    public IReadOnlyList<int> SubjectDevices { get; init; } = [];
}

public sealed record CoeGraph(CoeFocus Focus, IReadOnlyList<int> Devices, IReadOnlyList<CoeSegment> Segments,
    IReadOnlyList<CoeEvent> Events, IReadOnlyList<CoeLink> Links, IReadOnlyList<CoPresenceGroup> CoPresences,
    IReadOnlyList<Zone> Zones, bool Truncated)
{
    /// <summary>The anchor's own span, without Before/After: the part of a segment outside it is a tail, drawn shaded. Null for
    /// an element, a file, a place or an app (also when a period limits it): its records are the anchors, each with its own segment.</summary>
    public CoeSegment? Period { get; init; }
    /// <summary>A Term, File, Place or App anchor: what was found of the element; null for a period or a record alone.</summary>
    public CoeElement? Element { get; init; }
    /// <summary>Per device (with more than one): its owner's identifiers as CoeEvent.Party keys (phone, e-mail), from its
    /// accounts; empty when none is found. R6 compares them.</summary>
    [JsonConverter(typeof(OwnersJson))] public IReadOnlyList<IReadOnlySet<string>> Owners { get; init; } = [];
    /// <summary>Per device: its label in the case, for the explanations of the links between devices (set by the App).</summary>
    public IReadOnlyList<string> Names { get; init; } = [];
    /// <summary>Per device: the artifacts of its report with rows that record the screen, the lock or an app's use
    /// (<see cref="CoeUse.IsUsageSource"/>); empty when it holds none.</summary>
    public IReadOnlyList<IReadOnlyList<string>> UsageSources { get; init; } = [];
}

/// <summary>The owners of a saved COE's devices (Task 180): System.Text.Json cannot build an IReadOnlySet; ordinal sets, as the collector's.</summary>
sealed class OwnersJson : JsonConverter<IReadOnlyList<IReadOnlySet<string>>>
{
    public override IReadOnlyList<IReadOnlySet<string>> Read(ref System.Text.Json.Utf8JsonReader reader, Type type, System.Text.Json.JsonSerializerOptions options) =>
        [.. (System.Text.Json.JsonSerializer.Deserialize<List<HashSet<string>>>(ref reader, options) ?? [])];
    public override void Write(System.Text.Json.Utf8JsonWriter writer, IReadOnlyList<IReadOnlySet<string>> value, System.Text.Json.JsonSerializerOptions options) =>
        System.Text.Json.JsonSerializer.Serialize(writer, value.Select(s => s.ToList()).ToList(), options);
}

public sealed record CoeVersion(long Id, int Number, long? ParentId, string Origin, string Change, CoeFocus Focus,
    string? Request, long? AiResultId, string? AiDb, string LayoutJson, bool IsProposal, string Zone, DateTimeOffset At);
