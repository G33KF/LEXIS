using System.Text.RegularExpressions;

namespace AleappReader.Core.Coe;

/// <summary>The kinds of the Device lane (spec §5). A rule looks at the artifact name, at the row's values (never its headers)
/// or both; a value rule anchored with ^ wants a cell that starts with the event, so a word inside a package, a tag or a header
/// is not an event. Rule order is priority: the bulk Hidden kinds first, since their names hold words of the Primary kinds;
/// the last rule, "other", takes everything.</summary>
public static partial class CoeKinds
{
    /// <param name="Also">a second cell the row must hold too (an event type and a package in other cells)</param>
    sealed record Rule(CoeKindInfo Info, Regex? Name, Regex? Value, Regex? Also = null);

    static CoeKindInfo D(string kind, CoeTier tier, string glyph) => new(kind, CoeLane.Device, tier, glyph);
    static Regex Rx(string p) => new(p, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    const string MessagingPackagePattern =
        @"\b(com\.whatsapp|org\.telegram|org\.thoughtcrime\.securesms|com\.facebook\.orca|com\.snapchat|com\.tencent\.mm|com\.viber|jp\.naver\.line|com\.discord|com\.instagram|ch\.threema\.app|org\.thunderdog\.challegram|com\.google\.android\.apps\.messaging|com\.samsung\.android\.messaging|com\.android\.mms" +
        // iOS bundle ids (Biome Notification Usage, In Focus)
        @"|net\.whatsapp\.WhatsApp(SMB)?|com\.apple\.MobileSMS|ph\.telegra\.Telegraph|org\.whispersystems\.signal|com\.facebook\.Messenger|com\.toyopagroup\.picaboo|com\.tencent\.xin|com\.hammerandchisel\.discord|com\.burbn\.instagram|ch\.threema\.iapp)(\.[a-z0-9_]+)*\b";
    /// <summary>Log artifacts (logcat, telephony, radio): the calls and SMS they mention are system traces, not the call log.
    /// Not any "Log": Bug Report - System Log, Health Connect - Access Logs, Magisk - Superuser Log are no telephony.</summary>
    const string LogName = @"logcat|telephony|radio|\bril\b|device usage";
    /// <summary>Artifacts whose rows are device events: the LEXIS logcat module and the usage events (Event Type).</summary>
    const string EventName = @"device usage|usage ?stats|usage events|logcat|wellbeing";

    // two rules each (by name, by value): one instance, so All lists them once.
    // UsageEvents constants are matched in upper case, as printed (?-i:): the logcat sessions' rule ids (keyguard_hidden) are not events.
    static readonly CoeKindInfo Foreground = D("app-foreground", CoeTier.Secondary, "\uE71D");
    static readonly CoeKindInfo Power = D("power", CoeTier.Primary, "\uE7E8");
    static readonly CoeKindInfo ScreenOn = D("screen-on", CoeTier.Primary, "\uE7F4");
    static readonly CoeKindInfo ScreenOff = D("screen-off", CoeTier.Primary, "\uE708");
    static readonly CoeKindInfo Airplane = D("airplane", CoeTier.Primary, "\uE709");
    static readonly CoeKindInfo Notification = D("notification", CoeTier.Primary, "\uEA8F");
    static readonly CoeKindInfo NotificationOther = D("notification-other", CoeTier.Secondary, "\uEA8F");
    const string NotificationEvent = @"^(?-i:NOTIFICATION_INTERRUPTION)$";

    static readonly Rule[] Rules =
    [
        new(D("netstats", CoeTier.Hidden, "\uE9F9"), Rx(@"\bnetstats?\b"), null),
        new(D("batterystats", CoeTier.Hidden, "\uE9F9"), Rx(@"battery ?stats"), null),
        new(D("unlock", CoeTier.Primary, "\uE785"), Rx(EventName + @"|screen|keyguard|lock"),
            Rx(@"^(unlock(ed)?|keyguard (gone|hidden|dismissed)|(?-i:KEYGUARD_HIDDEN)|user[ _]present)\b")),
        // iOS: Biome Screen Locked / Keybag Locked, knowledgeC Device Lock Status ("Locked"); before the screen rules, whose
        // names (screen) would take the row by its raw value 1
        new(D("lock", CoeTier.Primary, "\uE72E"), Rx(@"lock"), Rx(@"^locked$")),
        // Biome Backlight: the state as stored, 1 or 0, in an artifact named for it
        // ponytail: any cell 1 or 0 counts (the record offset too, never 0 or 1 past the SEGB header); a State column if that changes
        new(ScreenOn, Rx(@"backlight"), Rx(@"^1$")),
        new(ScreenOff, Rx(@"backlight"), Rx(@"^0$")),
        new(ScreenOn, Rx(EventName + @"|screen|power|display"),
            Rx(@"^(screen[ _-]?on|(?-i:SCREEN_INTERACTIVE)|display on|waking up|backlight on)\b")),
        new(ScreenOff, Rx(EventName + @"|screen|power|display"),
            Rx(@"^(screen[ _-]?off|(?-i:SCREEN_NON_INTERACTIVE)|display off|(going to )?sleep|backlight off)\b")),
        // iOS Biome Text Input Session: the keyboard in use in an app (bundle id, duration)
        new(D("typing", CoeTier.Primary, "\uE765"), Rx(@"text ?input"), null),
        new(Notification, Rx(@"notification"), Rx("^" + MessagingPackagePattern)),
        new(NotificationOther, Rx(@"notification"), null),
        // usage events (Digital Wellbeing, Usage Stats): the event type in one cell, the app's package in another
        new(Notification, Rx(EventName), Rx(NotificationEvent), Rx("^" + MessagingPackagePattern + "$")),
        new(NotificationOther, Rx(EventName), Rx(NotificationEvent)),
        // iOS Biome In Focus: Foreground and Background rows; an app leaving the screen is no use of it
        new(D("app-background", CoeTier.Hidden, "\uE71D"), Rx(@"in focus"), Rx(@"^background$")),
        new(Foreground, Rx(@"activity resumed|foreground|recent (tasks|apps)|app ?usage|in focus"), null),
        new(Foreground, null, Rx(@"^(activity resumed|resumed activity set|moved? to foreground|(?-i:ACTIVITY_RESUMED|MOVE_TO_FOREGROUND))\b")),
        new(Power, null, Rx(@"^(shutdown|reboot|boot completed|(?-i:DEVICE_SHUTDOWN|DEVICE_STARTUP))\b")),
        // after the event rules: only the rows that are no event of theirs (aggregates, other event types) stay bulk
        new(D("usagestats", CoeTier.Hidden, "\uE9F9"), Rx(@"usage ?stats"), null),
        new(Power, Rx(@"\b(boot|shutdown|reboot)\b|power ?off"), null),
        new(Airplane, Rx(@"settings|airplane"), Rx(@"airplane")),
        new(Airplane, Rx(@"airplane"), null), // Biome Airplane Mode: On or Off
        new(D("time-zone", CoeTier.Primary, "\uE775"), Rx(@"time ?zone"), null),
        new(D("carplay", CoeTier.Primary, "\uE804"), Rx(@"carplay"), null),
        new(D("cell-change", CoeTier.Primary, "\uE8EA"), Rx(@"cell (tower|id|history)|cellular|\bcid\b|tower"), null),
        // telephony signs only: "call", "dial\u2026", "sms" or "mms" alone are in a binder call, a dialog, an MMS config;
        // the start of a call only (R2 looks for its record within \u00B1N s): CALL_STATE_IDLE, its end, is none
        new(D("call-log", CoeTier.Primary, "\uE717"), Rx(LogName),
            Rx(@"(?<![\w.])(incoming call|outgoing call|missed call|dial(ing|led|ed)?|ringing|offhook|CALL_STATE_(RINGING|OFFHOOK))(?![\w.])")),
        new(D("sms-log", CoeTier.Primary, "\uE8BD"), Rx(LogName), Rx(@"(?<![\w.])(sms|mms) (received|sent)(?![\w.])")),
        new(D("wifi", CoeTier.Secondary, "\uE701"), Rx(@"wi-?fi|wlan|ssid"), null),
        new(D("bluetooth", CoeTier.Secondary, "\uE702"), Rx(@"bluetooth"), null),
        new(D("charger", CoeTier.Secondary, "\uE945"), Rx(@"battery|charg|device usage|logcat"), Rx(@"^charg")),
        // not any "App" artifact: a snapshot's or a permission's date is no installation
        new(D("app-install", CoeTier.Secondary, "\uE896"), Rx(@"install|package manager"), null),
        new(D("other", CoeTier.Hidden, "\uE712"), null, null),
    ];

    public static IReadOnlyList<CoeKindInfo> All { get; } = Rules.Select(r => r.Info).Distinct().ToList();

    /// <summary>The kind of a row from its artifact name and its cell values (all of them, without headers).</summary>
    public static CoeKindInfo Of(string artifactName, IReadOnlyList<string> values) =>
        Rules.First(r => (r.Name is null || r.Name.IsMatch(artifactName)) && (r.Value is null || values.Any(r.Value.IsMatch))
            && (r.Also is null || values.Any(r.Also.IsMatch))).Info;

    public static CoeKindInfo? ByName(string kind) => All.FirstOrDefault(k => k.Kind == kind);

    /// <summary>A Device kind's glyph; for the other lanes the kind is their macro category in lower case ("messages", "media").</summary>
    public static string GlyphOf(string kind) =>
        ByName(kind)?.Glyph ?? MacroCategories.All.FirstOrDefault(m => m.Name.Equals(kind, StringComparison.OrdinalIgnoreCase))?.Glyph ?? "\uE712";

    /// <summary>An event's glyph: a call as a call, a media by its kind (photo, video, audio, file), else its kind's.</summary>
    public static string GlyphOf(CoeEvent e) => e.Kind == "calls" ? GlyphOf(e.Kind) : MediaGlyph(e.MediaKind) ?? GlyphOf(e.Kind);

    public static string? MediaGlyph(string mediaKind) => mediaKind switch
    {
        "image" => "", "video" => "", "audio" => "", "file" => "", _ => null,
    };

    public static string LaneText(CoeLane lane) => lane switch
    {
        CoeLane.Device => Loc.T("Device"),
        CoeLane.Positions => Loc.T("Positions"),
        CoeLane.Communications => Loc.T("Communications"),
        _ => Loc.T("Media"),
    };

    public static string TierText(CoeTier tier) => tier switch
    {
        CoeTier.Primary => Loc.T("Primary"),
        CoeTier.Secondary => Loc.T("Secondary"),
        _ => Loc.T("Hidden"),
    };

    /// <summary>A kind as the Types panel, the tooltip and the link explanations show it. Device: the catalogue kind in the language of the interface.
    /// The other lanes: the macro category as the artifact tree names it (MacroCategory.Name, not translated there either).</summary>
    public static string KindText(CoeLane lane, string kind) => lane != CoeLane.Device
        ? MacroCategories.All.FirstOrDefault(m => m.Name.Equals(kind, StringComparison.OrdinalIgnoreCase))?.Name ?? kind
        : kind switch
        {
            "netstats" => Loc.T("Network statistics"),
            "usagestats" => Loc.T("Usage statistics"),
            "batterystats" => Loc.T("Battery statistics"),
            "unlock" => Loc.T("Screen unlock"),
            "screen-on" => Loc.T("Screen on"),
            "screen-off" => Loc.T("Screen off"),
            "lock" => Loc.T("Screen lock"),
            "typing" => Loc.T("Text typed"),
            "app-background" => Loc.T("App in background"),
            "time-zone" => Loc.T("Time zone"),
            "carplay" => Loc.T("CarPlay"),
            "notification" => Loc.T("Messaging app notification"),
            "notification-other" => Loc.T("Other notification"),
            "app-foreground" => Loc.T("App in foreground"),
            "power" => Loc.T("Power on or off"),
            "airplane" => Loc.T("Airplane mode"),
            "cell-change" => Loc.T("Cell change"),
            "call-log" => Loc.T("Call in the logs"),
            "sms-log" => Loc.T("SMS in the logs"),
            "wifi" => Loc.T("Wi-Fi"),
            "bluetooth" => Loc.T("Bluetooth"),
            "charger" => Loc.T("Charger"),
            "app-install" => Loc.T("App installed"),
            "other" => Loc.T("Other device event"),
            _ => kind,
        };

    // a dotted token not in an e-mail address, not a file name, not a www. host; first part two characters at least ("e.g" is not one)
    // ponytail: the extensions are a list, so a file with another one (VID_001.m2ts) still reads as a package; AppOf reads whole cells only
    [GeneratedRegex(@"(?<![\w.@])(?!www\.)[a-z][a-z0-9_]+(\.[a-z][a-z0-9_]*)+(?<!\.(jpe?g|png|gif|webp|heic|mp4|mov|3gp|mp3|m4a|wav|opus|amr|pdf|txt|log|db|sqlite3?|crypt\d+|xml|json|html?|zip|apk))(?![\w@]|\.\w)", RegexOptions.IgnoreCase)]
    private static partial Regex PackageRx();
    public static string PackageIn(string text) => PackageRx().Match(text) is { Success: true } m ? m.Value : "";
    /// <summary>The first cell that is a package as a whole (a Package column); free text is not read, so details=android.policy:POWER is no app.</summary>
    /// A package followed by its uid, as netstats writes it ("com.facebook.orca (10234)"), is that package.
    public static string AppOf(IReadOnlyList<string> values) =>
        values.Select(v => UidSuffixRx().Replace(v, "")).FirstOrDefault(v => v != "" && PackageIn(v) == v) ?? "";

    [GeneratedRegex(@" \(-?\d+\)$")]
    private static partial Regex UidSuffixRx();

    static readonly Regex Messaging = Rx("^" + MessagingPackagePattern + "$");
    public static bool IsMessagingPackage(string package) => Messaging.IsMatch(package);
}
