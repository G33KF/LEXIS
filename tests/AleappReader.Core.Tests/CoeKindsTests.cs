using AleappReader.Core.Coe;

namespace AleappReader.Core.Tests;

public sealed class CoeKindsTests
{
    // values: the row's cell values (not its headers), joined here with " | " for readability
    [Theory]
    // Device Usage - Logcat Events (LEXIS_DeviceUsageLogcat.py): Event, Package (as printed), Rule ID, Tag, Message
    [InlineData("Device Usage - Logcat Events", "Keyguard hidden |  | keyguard_hidden | wm_set_keyguard_shown | [0,1,0,0]", "unlock", CoeTier.Primary)]
    [InlineData("Device Usage - Logcat Events", "Screen on (started waking up) |  | screen_toggled_on | screen_toggled | 1", "screen-on", CoeTier.Primary)]
    [InlineData("Device Usage - Logcat Events", "Waking up |  | pms_waking_up | PowerManagerService | Waking up from Unknown (uid=1000, reason=WAKE_REASON_POWER_BUTTON, details=android.policy:POWER)...", "screen-on", CoeTier.Primary)]
    [InlineData("Device Usage - Logcat Events", "Screen off (finished going to sleep) |  | screen_toggled_off | screen_toggled | 0", "screen-off", CoeTier.Primary)]
    [InlineData("Device Usage - Logcat Events", "Going to sleep |  | pms_going_to_sleep | PowerManagerService | Going to sleep due to power_button (uid 1000)...", "screen-off", CoeTier.Primary)]
    [InlineData("Device Usage - Logcat Events", "Activity resumed | com.whatsapp | wm_resume_activity | wm_resume_activity | [0,1234,5,com.whatsapp/.Main,resumeTopActivity]", "app-foreground", CoeTier.Secondary)]
    [InlineData("Device Usage - Logcat Events", "Activity resumed | com.android.mms | am_resume_activity | am_resume_activity | [0,1234,5,com.android.mms/.ui.ConversationList]", "app-foreground", CoeTier.Secondary)]
    [InlineData("Device Usage - Logcat Events", "Resumed activity set | com.whatsapp | wm_set_resumed_activity | wm_set_resumed_activity | [0,com.whatsapp/.Main,resumeTopActivity]", "app-foreground", CoeTier.Secondary)]
    [InlineData("Device Usage - Logcat Events", "Charger connected |  | battery_plugged | battery_status | [100,2,1,2,Li-ion]", "charger", CoeTier.Secondary)]
    [InlineData("Device Usage - Logcat Events", "Charger disconnected |  | battery_unplugged | battery_status | [100,2,0,0,Li-ion]", "charger", CoeTier.Secondary)]
    [InlineData("Device Usage - Logcat Events", "Screen on (interactive change finished) |  | power_screen_state_on | power_screen_state | [1,0,0,0,0]", "screen-on", CoeTier.Primary)]
    [InlineData("Device Usage - Logcat Events", "Screen off (interactive change finished) |  | power_screen_state_off | power_screen_state | [0,2,0,0,0]", "screen-off", CoeTier.Primary)]
    // the module ends a screen session on it, as on Going to sleep
    [InlineData("Device Usage - Logcat Events", "Sleep requested |  | power_sleep_requested | power_sleep_requested | 0", "screen-off", CoeTier.Primary)]
    // a keyguard shown or going away is no unlock (Keyguard hidden is); a power key press is no screen event of its own
    [InlineData("Device Usage - Logcat Events", "Keyguard shown |  | keyguard_shown | wm_set_keyguard_shown | [0,1,0,0,setKeyguardShown]", "other", CoeTier.Hidden)]
    [InlineData("Device Usage - Logcat Events", "Keyguard going away |  | keyguard_going_away | wm_set_keyguard_shown | [0,1,0,1,keyguardGoingAway]", "other", CoeTier.Hidden)]
    [InlineData("Device Usage - Logcat Events", "Power key press |  | intercept_power_key | intercept_power | [ACTION_DOWN,1,0]", "other", CoeTier.Hidden)]
    // Device Usage - Screen Sessions (logcat): pairs of events already in Logcat Events; one row is two times (Start, End), so it stays other
    [InlineData("Device Usage - Screen Sessions (logcat)", "120 | 11-09 10:00:00.000 | 11-09 10:02:00.000 | keyguard_hidden | 10 | screen_toggled_off | 42 | com.whatsapp, com.android.chrome | logcat.txt", "other", CoeTier.Hidden)]
    // Usage Stats (usagestats.py) and Dumpsys - Usagestats Events: event rows by Event Type, aggregates hidden
    [InlineData("Usage Stats", "0 | event-log | com.whatsapp | ACTIVITY_RESUMED | com.whatsapp.Main | daily", "app-foreground", CoeTier.Secondary)]
    [InlineData("Usage Stats", "0 | event-log | com.android.systemui | KEYGUARD_HIDDEN | daily", "unlock", CoeTier.Primary)]
    [InlineData("Usage Stats", "0 | event-log | android | SCREEN_INTERACTIVE | daily", "screen-on", CoeTier.Primary)]
    [InlineData("Usage Stats", "0 | event-log | android | SCREEN_NON_INTERACTIVE | daily", "screen-off", CoeTier.Primary)]
    [InlineData("Usage Stats", "0 | event-log | android | DEVICE_SHUTDOWN | daily", "power", CoeTier.Primary)]
    [InlineData("Usage Stats", "0 | event-log | android | DEVICE_STARTUP | daily", "power", CoeTier.Primary)]
    [InlineData("Usage Stats", "0 | event-log | com.whatsapp | ACTIVITY_PAUSED | com.whatsapp.Main | daily", "usagestats", CoeTier.Hidden)]
    [InlineData("Usage Stats", "0 | packages | 125000 | 125 | 3 | com.whatsapp | daily", "usagestats", CoeTier.Hidden)]
    [InlineData("Dumpsys - Usagestats Events", "MOVE_TO_FOREGROUND | com.whatsapp | {'class': 'com.whatsapp.Main'}", "app-foreground", CoeTier.Secondary)]
    // headers and look-alike words are not events: Samsung Sleep Detection Screen Data, Bug Report - Power Events
    [InlineData("Samsung Sleep Detection Screen Data", "2026-11-09 10:00:00 | 0 | 0 | 0", "other", CoeTier.Hidden)]
    [InlineData("Bug Report - Power Events", "11-09 10:00:00.123 | WakeLock Release | 3 | 10123 | 120ms | PARTIAL_WAKE_LOCK | *alarm*:com.foo/.Sync", "other", CoeTier.Hidden)]
    [InlineData("Bug Report - Power Events", "11-09 10:00:00.123 | WakeUp | 1 | 1000 | 0 | OFF | WAKE_REASON_POWER_BUTTON | com.android.systemui | android.policy:POWER", "other", CoeTier.Hidden)]
    [InlineData("Power Events", "shutdown", "power", CoeTier.Primary)]
    [InlineData("Settings Global", "airplane_mode_on | 1", "airplane", CoeTier.Primary)]
    [InlineData("Cell Tower History", "1234 | 5", "cell-change", CoeTier.Primary)]
    [InlineData("Telephony Log", "incoming call", "call-log", CoeTier.Primary)]
    [InlineData("Telephony Log", "SMS received", "sms-log", CoeTier.Primary)]
    [InlineData("Logcat", "CALL_STATE_RINGING", "call-log", CoeTier.Primary)]
    [InlineData("Logcat", "CALL_STATE_OFFHOOK", "call-log", CoeTier.Primary)]
    [InlineData("Logcat", "CALL_STATE_IDLE", "other", CoeTier.Hidden)]   // the end of a call: no call record starts there (R2)
    [InlineData("Logcat", "Dialing +393331111111", "call-log", CoeTier.Primary)]
    // telephony signs only: a dialog, a binder call, an MMS config are no call or message; a log that is not telephony is no call log
    [InlineData("Logcat", "Showing dialog com.android.internal.app.ChooserActivity", "other", CoeTier.Hidden)]
    [InlineData("Logcat", "Slow Binder call took 120ms", "other", CoeTier.Hidden)]
    [InlineData("Logcat", "Call screening service bound", "other", CoeTier.Hidden)]
    [InlineData("Logcat", "MMS config loaded", "other", CoeTier.Hidden)]
    [InlineData("Bug Report - System Log", "11-09 10:00:00.123 | 1000 | 1234 | I | ActivityTaskManager | Showing dialog com.android.internal.app.ChooserActivity", "other", CoeTier.Hidden)]
    [InlineData("Health Connect - Access Logs", "2026-11-09 10:00:00 | com.fitapp | READ | Steps | incoming call", "other", CoeTier.Hidden)]
    [InlineData("Notifications", "com.whatsapp | x", "notification", CoeTier.Primary)]
    [InlineData("Notifications", "com.google.android.apps.messaging | x", "notification", CoeTier.Primary)]
    [InlineData("Notifications", "com.android.vending | x", "notification-other", CoeTier.Secondary)]
    [InlineData("Wifi Profiles", "home", "wifi", CoeTier.Secondary)]
    [InlineData("Bluetooth Connections", "00:11", "bluetooth", CoeTier.Secondary)]
    [InlineData("Battery Charging", "charger connected", "charger", CoeTier.Secondary)]
    [InlineData("Installed Apps", "com.foo.bar", "app-install", CoeTier.Secondary)]
    [InlineData("App Snapshots", "com.foo.bar", "other", CoeTier.Hidden)]   // an "App" artifact's date is no installation
    [InlineData("Netstats", "100", "netstats", CoeTier.Hidden)]
    [InlineData("Batterystats - History", "80", "batterystats", CoeTier.Hidden)]
    [InlineData("Something Else", "bar", "other", CoeTier.Hidden)]
    // Android (ALEAPP Digital Wellbeing - Events, Turbo_AppUsage, public Android 13): timestamp | package | event type
    [InlineData("Digital Wellbeing - Events", "2026-11-09 10:00:00 | com.android.systemui | KEYGUARD_HIDDEN", "unlock", CoeTier.Primary)]
    [InlineData("Digital Wellbeing - Events", "2026-11-09 10:00:00 | com.whatsapp | ACTIVITY_RESUMED", "app-foreground", CoeTier.Secondary)]
    [InlineData("Digital Wellbeing - Events", "2026-11-09 10:00:00 | com.whatsapp | NOTIFICATION_INTERRUPTION", "notification", CoeTier.Primary)]
    [InlineData("Digital Wellbeing - Events", "2026-11-09 10:00:00 | com.android.vending | NOTIFICATION_INTERRUPTION", "notification-other", CoeTier.Secondary)]
    [InlineData("Usage Stats", "0 | event-log | com.whatsapp | NOTIFICATION_INTERRUPTION | daily", "notification", CoeTier.Primary)]
    [InlineData("Turbo_AppUsage", "2026-11-09 10:00:00 | com.whatsapp", "app-foreground", CoeTier.Secondary)]
    // iOS (iLEAPP Biome and knowledgeC, public iOS 17): cells as the report holds them
    [InlineData("Biome - Screen Locked", "2026-11-09 10:00:00 | Written | Unlocked | 0 | x.segb | 64", "unlock", CoeTier.Primary)]
    [InlineData("Biome - Screen Locked", "2026-11-09 10:00:00 | Written | Locked | 1 | x.segb | 64", "lock", CoeTier.Primary)]
    [InlineData("Biome - Keybag Locked", "2026-11-09 10:00:00 | Deleted | Locked | 1 | x.segb | 64", "lock", CoeTier.Primary)]
    [InlineData("knowledgeC - Device Lock Status", "2026-11-09 10:00:00 | 2026-11-09 10:05:00 | 2026-11-09 10:05:01 | Unlocked", "unlock", CoeTier.Primary)]
    [InlineData("knowledgeC - Device Screen Status", "2026-11-09 10:00:00 | 2026-11-09 10:05:00 | 2026-11-09 10:05:01 | Backlight on", "screen-on", CoeTier.Primary)]
    [InlineData("knowledgeC - Device Screen Status", "2026-11-09 10:00:00 | 2026-11-09 10:05:00 | 2026-11-09 10:05:01 | Backlight off", "screen-off", CoeTier.Primary)]
    [InlineData("Biome - Backlight", "2026-11-09 10:00:00 | 2026-11-09 10:00:00 | Written | 1 | x.segb | 64", "screen-on", CoeTier.Primary)]
    [InlineData("Biome - Backlight", "2026-11-09 10:00:00 | 2026-11-09 10:00:00 | Written | 0 | x.segb | 64", "screen-off", CoeTier.Primary)]
    [InlineData("Biome - In Focus", "2026-11-09 10:00:00 | 2026-11-09 10:00:00 | Written | net.whatsapp.WhatsApp | Foreground |  | x.segb | 64", "app-foreground", CoeTier.Secondary)]
    [InlineData("Biome - In Focus", "2026-11-09 10:00:00 | 2026-11-09 10:00:00 | Written | net.whatsapp.WhatsApp | Background |  | x.segb | 64", "app-background", CoeTier.Hidden)]
    [InlineData("Biome - In Focus DKEvent", "2026-11-09 10:00:00 | 2026-11-09 10:00:00 | 2026-11-09 10:02:00 | 2026-11-09 10:02:01 | Written | /app/inFocus | com.apple.mobilesafari |  |  | x.segb | 64", "app-foreground", CoeTier.Secondary)]
    [InlineData("knowledgeC - App Usage", "2026-11-09 10:00:00 | 2026-11-09 10:02:00 | 2026-11-09 10:02:01 | com.apple.MobileSMS", "app-foreground", CoeTier.Secondary)]
    [InlineData("Biome - Text Input Session", "2026-11-09 10:00:00 | 2026-11-09 10:00:00 | Written | net.whatsapp.WhatsApp | 12.5 | 1 | x.segb | 64", "typing", CoeTier.Primary)]
    [InlineData("Biome - Notification Usage", "2026-11-09 10:00:00 | 2026-11-09 10:00:00 | Written | net.whatsapp.WhatsApp | x |  | x.segb | 64", "notification", CoeTier.Primary)]
    [InlineData("Biome - Notification Usage", "2026-11-09 10:00:00 | 2026-11-09 10:00:00 | Written | com.apple.news | x |  | x.segb | 64", "notification-other", CoeTier.Secondary)]
    [InlineData("Biome - Airplane Mode", "2026-11-09 10:00:00 | Written | On | 1 | x.segb | 64", "airplane", CoeTier.Primary)]
    [InlineData("Biome - Device TimeZone", "2026-11-09 10:00:00 | Europe/Rome | x.segb", "time-zone", CoeTier.Primary)]
    [InlineData("Biome - CarPlay Connected", "2026-11-09 10:00:00 | Written | Connected | 1 |  | x.segb | 64", "carplay", CoeTier.Primary)]
    public void Of_classifies_by_artifact_name_and_row_values(string artifact, string values, string kind, CoeTier tier)
    {
        var k = CoeKinds.Of(artifact, values.Split(" | "));
        Assert.Equal(kind, k.Kind);
        Assert.Equal(tier, k.Tier);
        Assert.Equal(CoeLane.Device, k.Lane);
    }

    [Fact]
    public void Hidden_bulk_kinds_win_over_keywords()
    {
        Assert.Equal("batterystats", CoeKinds.Of("Batterystats - History", ["screen on"]).Kind);
        Assert.Equal("netstats", CoeKinds.Of("Netstats", ["Activity resumed"]).Kind);
    }

    [Fact]
    public void PackageIn_finds_android_packages()
    {
        Assert.Equal("com.whatsapp", CoeKinds.PackageIn("Package: com.whatsapp | Title: x"));
        Assert.Equal("org.thoughtcrime.securesms", CoeKinds.PackageIn("pkg=org.thoughtcrime.securesms/.MainActivity"));
        Assert.Equal("", CoeKinds.PackageIn("no package here 1.2"));
        Assert.Equal("com.whatsapp", CoeKinds.PackageIn("File: IMG_001.jpg | Package: com.whatsapp"));
        Assert.Equal("", CoeKinds.PackageIn("john.doe@gmail.com"));
        Assert.Equal("", CoeKinds.PackageIn("see e.g. this"));
        Assert.Equal("", CoeKinds.PackageIn("VID_001.mov"));
        Assert.Equal("", CoeKinds.PackageIn("msgstore.db.crypt14"));
        Assert.Equal("", CoeKinds.PackageIn("www.google.com"));
    }

    [Fact]
    public void AppOf_takes_a_cell_that_is_a_package_not_free_text()
    {
        Assert.Equal("", CoeKinds.AppOf("Waking up |  | pms_waking_up | PowerManagerService | Waking up from Unknown (uid=1000, reason=WAKE_REASON_POWER_BUTTON, details=android.policy:POWER)...".Split(" | ")));
        Assert.Equal("com.whatsapp", CoeKinds.AppOf("Activity resumed | com.whatsapp | wm_resume_activity | wm_resume_activity | [0,1234,5,com.whatsapp/.Main,resumeTopActivity]".Split(" | ")));
        Assert.Equal("com.whatsapp", CoeKinds.AppOf("MOVE_TO_FOREGROUND | com.whatsapp | {'class': 'com.whatsapp.Main'}".Split(" | ")));
        Assert.Equal("", CoeKinds.AppOf(["VID_001.mov", "audio.wav", "chat.sqlite"]));
    }

    [Fact]
    public void ByName_and_All_are_consistent()
    {
        Assert.Equal(24, CoeKinds.All.Count);
        Assert.Equal(CoeKinds.All.Count, CoeKinds.All.Select(k => k.Kind).Distinct().Count());
        Assert.Equal("other", CoeKinds.All[^1].Kind);
        Assert.NotNull(CoeKinds.ByName("unlock"));
        Assert.Null(CoeKinds.ByName("nope"));
        Assert.True(CoeKinds.IsMessagingPackage("com.whatsapp.w4b"));
        Assert.True(CoeKinds.IsMessagingPackage("com.google.android.apps.messaging"));
        Assert.False(CoeKinds.IsMessagingPackage("com.android.vending"));
        Assert.True(CoeKinds.IsMessagingPackage("net.whatsapp.WhatsApp"));
        Assert.False(CoeKinds.IsMessagingPackage("com.apple.news"));
    }

    [Fact]
    public void Every_kind_has_a_glyph_and_other_lanes_use_their_macro_category()
    {
        Assert.All(CoeKinds.All, k => Assert.False(string.IsNullOrEmpty(k.Glyph)));
        Assert.Equal("\uE785", CoeKinds.GlyphOf("unlock"));
        Assert.Equal(MacroCategories.Messages.Glyph, CoeKinds.GlyphOf("messages"));
        Assert.Equal(MacroCategories.Location.Glyph, CoeKinds.GlyphOf("location related"));
        Assert.Equal("\uE712", CoeKinds.GlyphOf("nope"));
    }
}
