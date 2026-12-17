using AleappReader.Core.Coe;
using Microsoft.Data.Sqlite;

namespace AleappReader.Core.Tests;

public sealed class CoeDocumentTests : IDisposable
{
    readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("coedoc");
    static readonly CoeRef CallA = new(0, "get_calls", 1, "start");
    static readonly CoeRef ChatB = new(0, "get_chat", 2, "time");
    public void Dispose() { SqliteConnection.ClearAllPools(); try { _dir.Delete(true); } catch (IOException) { } }

    CoeDocument New()
    {
        var store = new CoeStore(Path.Combine(_dir.FullName, "_reader_coe.db"));
        var (coe, _) = store.CreateCoe("T", ["0"], new CoeFocus([new CoeAnchor(CoeAnchorKind.Period, ["1000", "2000"], "p", "user")], 0, 0), "UTC");
        return new CoeDocument(store, coe);
    }

    [Fact]
    public void Three_changes_make_v2_to_v4_with_change_parent_and_author()
    {
        var doc = New();
        Assert.True(doc.Exclude(CallA, "Call Logs #1", "wrong number"));
        Assert.True(doc.SetWindow(900, 3600));
        Assert.True(doc.SetTier(CoeLane.Device, "wifi", CoeTier.Hidden));
        var vs = doc.Versions;
        Assert.Equal(new[] { 1, 2, 3, 4 }, vs.Select(v => v.Number));
        Assert.Equal(new long?[] { null, vs[0].Id, vs[1].Id, vs[2].Id }, vs.Select(v => v.ParentId));
        Assert.Equal(new[] { "default", "user", "user", "user" }, vs.Select(v => v.Origin));
        Assert.Contains("wrong number", vs[1].Change);
        Assert.Contains("60", vs[2].Change);
        // the type as the Types panel names it and the tiers translated, not the key and the enum's English names
        Assert.Equal(Loc.T("Type {0} ({1}): {2} → {3}", Loc.T("Wi-Fi"), Loc.T("Device"), Loc.T("Secondary"), Loc.T("Hidden")), vs[3].Change);
        Assert.Equal(vs[3].Id, doc.Current.Id);
        Assert.Equal(new[] { "v1", "v2", "v3", "v4" }, doc.Tree.Select(n => n.Name));
    }

    [Fact]
    public void Each_part_is_a_version_and_a_negative_one_is_refused()
    {
        var doc = New();
        Assert.True(doc.SetPart(1));
        Assert.False(doc.SetPart(1));
        Assert.Equal(1, doc.Current.Focus.Part);
        Assert.Equal(Loc.T("Part {0} → {1}", 1, 2), doc.Versions[^1].Change);
        Assert.Throws<ArgumentOutOfRangeException>(() => doc.SetPart(-1));
        Assert.Equal(2, doc.Versions.Count);
    }

    [Fact]
    public void An_open_that_fails_leaves_the_version_shown()
    {
        var doc = New();
        Assert.True(doc.SetWindow(900, 3600));
        var shown = doc.Current.Id;
        using (var con = new SqliteConnection($"Data Source={Path.Combine(_dir.FullName, "_reader_coe.db")};Pooling=False"))
        {
            con.Open();
            using var c = con.CreateCommand();
            c.CommandText = "ALTER TABLE coe_exclusions RENAME COLUMN reason TO r";   // le versioni si leggono, le esclusioni no
            c.ExecuteNonQuery();
        }
        Assert.Throws<SqliteException>(() => doc.Open(doc.Versions[0].Id));
        Assert.Equal(shown, doc.Current.Id);
    }

    [Fact]
    public void V1_never_changes()
    {
        var doc = New();
        doc.Exclude(CallA, "Call Logs #1", "wrong number");
        doc.SetWindow(900, 3600);
        doc.SetTier(CoeLane.Device, "wifi", CoeTier.Hidden);
        doc.SetZone("W. Europe Standard Time");
        doc.Highlight(ChatB, "Chat #2");
        doc.Open(doc.Versions[0].Id);
        var v1 = doc.Current;
        Assert.Equal(("default", 0L, 0L, "{}", "UTC"), (v1.Origin, v1.Focus.Before, v1.Focus.After, v1.LayoutJson, v1.Zone));
        Assert.Equal(new[] { "1000", "2000" }, v1.Focus.Anchors[0].Keys);
        Assert.Empty(doc.Exclusions);
        Assert.Equal(CoeTier.Secondary, doc.Layout.TierOf(CoeLane.Device, "wifi"));
        Assert.Null(doc.Layout.Highlighted);
        Assert.Equal(6, doc.Versions.Count);
    }

    [Fact]
    public void Looking_or_setting_the_same_value_makes_no_version()
    {
        var doc = New();
        doc.SetWindow(900, 900);
        doc.SetTier(CoeLane.Device, "wifi", CoeTier.Hidden);
        doc.Open(doc.Versions[0].Id);
        doc.Open(doc.Versions[1].Id);
        doc.Open();
        Assert.Equal(doc.Versions[^1].Id, doc.Current.Id);
        Assert.False(doc.SetWindow(900, 900));
        Assert.False(doc.SetTier(CoeLane.Device, "wifi", CoeTier.Hidden));
        Assert.False(doc.SetTier(CoeLane.Device, "bluetooth", CoeTier.Secondary));   // già il default del catalogo
        Assert.False(doc.SetZone("UTC"));
        Assert.False(doc.SetRules(CoeRuleSet.Default));
        Assert.Equal(3, doc.Versions.Count);
    }

    [Fact]
    public void A_change_from_an_older_version_starts_a_branch()
    {
        var doc = New();
        doc.Exclude(CallA, "Call Logs #1", "wrong number");                    // v2
        doc.SetWindow(900, 3600);                                              // v3
        var v3 = doc.Current.Id;
        doc.SetTier(CoeLane.Device, "wifi", CoeTier.Hidden);                                   // v4
        Assert.Equal("v4", doc.Tree[^1].Name);
        doc.Open(v3);
        doc.Exclude(ChatB, "Chat #2", "duplicate");                            // sorella di v4: v4 diventa v4a, questa è v4b
        Assert.Equal(new[] { "v1", "v2", "v3", "v4a", "v4b" }, doc.Tree.Select(n => n.Name));
        Assert.Equal(2, doc.Exclusions.Count);                                 // CallA ereditata da v2, ChatB nuova
        Assert.Equal(CoeTier.Secondary, doc.Layout.TierOf(CoeLane.Device, "wifi"));            // il tipo nascosto in v4a non è in v4b
        doc.Open(doc.Tree.Single(n => n.Name == "v4a").Version.Id);
        Assert.True(doc.SetRules(CoeRuleSet.Default with { Sequence = false })); // v5a
        Assert.Contains("Unlock, app, message on → off", doc.Current.Change);
        var v5a = doc.Current.Id;
        doc.Highlight(ChatB, "Chat #2");                                       // figlia di v5a
        doc.Open(v5a);
        doc.SetZone("W. Europe Standard Time");                                // sua sorella: v6aa e v6ab
        Assert.Equal(new[] { "v1", "v2", "v3", "v4a", "v5a", "v6aa", "v6ab", "v4b" }, doc.Tree.Select(n => n.Name));
        Assert.Equal(new[] { 0, 1, 2, 3, 4, 5, 5, 3 }, doc.Tree.Select(n => n.Depth));
        Assert.Equal("v6ab", doc.Tree.Single(n => n.Version.Id == doc.Current.Id).Name);
        Assert.Equal("W. Europe Standard Time", doc.Current.Zone);
        Assert.Single(doc.Exclusions);
        Assert.False(doc.Layout.Rules!.Sequence);
        Assert.Equal(CoeTier.Hidden, doc.Layout.TierOf(CoeLane.Device, "wifi"));
        Assert.Null(doc.Layout.Highlighted);
        doc.Open(doc.Tree[5].Version.Id);                                      // v6aa
        Assert.Equal(new[] { ChatB }, doc.Layout.Highlighted!);
    }

    [Fact]
    public void An_exclusion_needs_a_reason_and_highlight_toggles()
    {
        var doc = New();
        Assert.Throws<ArgumentException>(() => doc.Exclude(CallA, "Call Logs #1", "  "));
        Assert.Single(doc.Versions);
        Assert.True(doc.Exclude(CallA, "Call Logs #1", " wrong number "));
        Assert.Equal("wrong number", Assert.Single(doc.Exclusions).Reason);
        Assert.False(doc.Exclude(CallA, "Call Logs #1", "again"));            // già esclusa: nessuna versione
        Assert.True(doc.Highlight(CallA, "Call Logs #1"));
        Assert.Equal(new[] { CallA }, doc.Layout.Highlighted!);
        Assert.True(doc.Highlight(CallA, "Call Logs #1"));
        Assert.Empty(doc.Layout.Highlighted!);
        Assert.Equal(4, doc.Versions.Count);
    }

    [Fact]
    public void A_highlight_is_the_record_whatever_time_column_its_event_has_now()
    {
        var doc = New();
        Assert.True(doc.Highlight(ChatB, "Chat #2"));
        var moved = ChatB with { TimeColumn = "date_sent" };                   // another window: the record's first time is another column
        Assert.True(doc.Layout.Marks(moved));
        Assert.False(doc.Layout.Marks(ChatB with { RowId = 3 }));
        Assert.True(doc.Highlight(moved, "Chat #2"));                           // "Remove highlight" still takes it away
        Assert.Empty(doc.Layout.Highlighted!);
        Assert.False(doc.Layout.Marks(ChatB));
    }

    [Fact]
    public void A_damaged_layout_is_invalid_data()
    {
        var doc = New();
        using (var con = new SqliteConnection($"Data Source={Path.Combine(_dir.FullName, "_reader_coe.db")};Pooling=False"))
        {
            con.Open();
            using var c = con.CreateCommand();
            c.CommandText = "UPDATE coe_versions SET layout = 'not json'";
            c.ExecuteNonQuery();
        }
        Assert.Throws<InvalidDataException>(() => doc.Open());
    }

    [Fact]
    public void Layout_round_trips_through_json()
    {
        Assert.Equal("{}", new CoeLayout().ToJson());
        var l = new CoeLayout(new Dictionary<string, CoeTier> { ["wifi"] = CoeTier.Hidden }, CoeRuleSet.Default with { SamePlaceMeters = 75 }, [ChatB]);
        var json = l.ToJson();
        Assert.Contains("\"wifi\":\"Hidden\"", json);
        var back = CoeLayout.Parse(json);
        Assert.Equal(CoeTier.Hidden, back.TierOf(CoeLane.Device, "wifi"));
        Assert.Equal(CoeTier.Secondary, back.TierOf(CoeLane.Device, "bluetooth"));
        Assert.Equal(CoeTier.Primary, back.TierOf(CoeLane.Communications, "messages"));             // tipo di un'altra corsia: Primary
        Assert.Equal(l.Rules, back.Rules);
        Assert.Equal(new[] { ChatB }, back.Highlighted!);
    }

    [Fact]
    public void Tiers_are_per_lane_so_other_in_positions_is_not_device_other()
    {
        var doc = New();
        Assert.Equal((CoeTier.Hidden, CoeTier.Primary), (doc.Layout.TierOf(CoeLane.Device, "other"), doc.Layout.TierOf(CoeLane.Positions, "other")));
        Assert.True(doc.SetTier(CoeLane.Positions, "other", CoeTier.Hidden));
        Assert.Equal(2, doc.Versions.Count);
        Assert.Contains("(Positions)", doc.Current.Change);   // the lane is named: "other" exists in Device too
        Assert.True(doc.SetTier(CoeLane.Positions, "other", CoeTier.Secondary));
        Assert.Equal((CoeTier.Hidden, CoeTier.Secondary), (doc.Layout.TierOf(CoeLane.Device, "other"), doc.Layout.TierOf(CoeLane.Positions, "other")));
        Assert.Equal(new[] { "Positions|other" }, doc.Layout.Tiers!.Keys);    // Device "other" untouched: still the catalogue's Hidden
        Assert.False(doc.SetTier(CoeLane.Device, "other", CoeTier.Hidden));
        Assert.Equal(3, doc.Versions.Count);
    }

    [Fact]
    public void The_configuration_window_applies_types_and_rules_as_one_version_named_in_words()
    {
        var doc = New();
        Assert.False(doc.Configure([((CoeLane.Device, "wifi"), CoeTier.Secondary)], CoeRuleSet.Default));   // nothing changed: no version
        Assert.True(doc.Configure([((CoeLane.Device, "wifi"), CoeTier.Hidden), ((CoeLane.Positions, "other"), CoeTier.Secondary)],
            CoeRuleSet.Default with { SamePlaceMeters = 80, CommonParty = false }));
        Assert.Equal(2, doc.Versions.Count);
        Assert.Equal((CoeTier.Hidden, CoeTier.Secondary), (doc.Layout.TierOf(CoeLane.Device, "wifi"), doc.Layout.TierOf(CoeLane.Positions, "other")));
        Assert.Equal(80, doc.Layout.Rules!.SamePlaceMeters);
        Assert.Contains("Same place: distance (m) 50 → 80", doc.Current.Change);
        Assert.Contains("Common contact on more phones on → off", doc.Current.Change);
        Assert.DoesNotContain("SamePlaceMeters", doc.Current.Change);
    }

    [Fact]
    public void Negative_rule_parameters_throw_and_make_no_version()
    {
        var doc = New();
        Assert.Throws<ArgumentOutOfRangeException>(() => doc.SetRules(CoeRuleSet.Default with { SequenceSeconds = -1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => doc.SetRules(CoeRuleSet.Default with { DeletedButLoggedSeconds = -1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => doc.SetRules(CoeRuleSet.Default with { SamePlaceSeconds = -1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => doc.SetRules(CoeRuleSet.Default with { CausedBySeconds = -1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => doc.SetRules(CoeRuleSet.Default with { SamePlaceMeters = -0.5 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => doc.SetRules(CoeRuleSet.Default with { SamePlaceMeters = double.NaN }));
        Assert.Throws<ArgumentOutOfRangeException>(() => doc.SetRules(CoeRuleSet.Default with { OtherSideSeconds = -1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => doc.SetRules(CoeRuleSet.Default with { CoPresentSeconds = -1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => doc.SetRules(CoeRuleSet.Default with { CoPresentMeters = -1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => doc.SetRules(CoeRuleSet.Default with { CoPresentMeters = double.NaN }));
        var e = Assert.Throws<ArgumentOutOfRangeException>(() => doc.SetRules(CoeRuleSet.Default with { SamePlaceMeters = double.PositiveInfinity }));
        Assert.Equal(Loc.T("Seconds and meters cannot be negative."), e.Message);   // the status bar shows it: no " (Parameter 'rules')"
        Assert.Single(doc.Versions);
        Assert.True(doc.SetRules(CoeRuleSet.Default with { SequenceSeconds = 0 }));   // zero is a limit, not an error
        Assert.Equal(2, doc.Versions.Count);
    }

    [Fact]
    public void Window_rejects_negative_minutes_and_zero_around_an_instant_without_a_version()
    {
        var doc = New();
        var e = Assert.Throws<ArgumentOutOfRangeException>(() => doc.SetWindow(-300, 0));
        Assert.Equal(Loc.T("Minutes cannot be negative."), e.Message);           // the status bar shows it: no " (Parameter 'before')"
        Assert.Throws<ArgumentOutOfRangeException>(() => doc.SetWindow(0, -60));
        Assert.True(doc.SetWindow(60, 0));
        Assert.True(doc.SetWindow(0, 0));                                       // a period is a span: 0/0 is the period itself
        Assert.Equal(3, doc.Versions.Count);

        var store = new CoeStore(Path.Combine(_dir.FullName, "_reader_coe.db"));
        var (coe, _) = store.CreateCoe("R", ["0"], new CoeFocus([new CoeAnchor(CoeAnchorKind.Record, ["0", "get_calls", "1"], "r", "user")], 900, 900), "UTC");
        var rec = new CoeDocument(store, coe);
        e = Assert.Throws<ArgumentOutOfRangeException>(() => rec.SetWindow(0, 0)); // the collector would still take ±15 min
        Assert.Equal(Loc.T("An instant needs a window: at least 1 minute before or after."), e.Message);
        Assert.Single(rec.Versions);
        Assert.True(rec.SetWindow(0, 60));
    }

    [Fact]
    public void Window_minutes_are_whole_numbers_up_to_ten_years()
    {
        Assert.Equal(15, CoeDocument.ParseMinutes("15"));
        Assert.Equal(60, CoeDocument.ParseMinutes(" 60 "));
        Assert.Equal(-5, CoeDocument.ParseMinutes("-5"));                      // SetWindow names the sign
        Assert.Equal(CoeDocument.MaxMinutes, CoeDocument.ParseMinutes(CoeDocument.MaxMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        foreach (var bad in new[] { "", " ", "12x", "1,5", "1.5", "1e3", "5270401", "-5270401", "99999999999999999999", "-9223372036854775808" })
            Assert.Equal(Loc.T("Write Before and After as whole minutes, at most 10 years."),
                Assert.Throws<ArgumentException>(() => CoeDocument.ParseMinutes(bad)).Message);
    }

    [Fact]
    public void A_typed_instant_is_read_with_the_minutes_around_it_a_day_whole_and_a_period_to_its_end()
    {
        var at = new DateTime(2026, 6, 21, 9, 2, 0);
        var minute = CoeDocument.ParsePeriod(" 21/06/2026 09:02 ", "", "");
        Assert.Equal(ValueFormatter.ToUnixSeconds(at), minute.From);   // in the display zone (the tests that set it run alone: "Display settings")
        Assert.Equal((59L, 900L, "21/06/2026 09:02"), (minute.To - minute.From, minute.Around, minute.Shown));   // its whole minute, 15 minutes around

        var second = CoeDocument.ParsePeriod("2026-06-21 09:02:30", "", "5");
        Assert.Equal((0L, 300L), (second.To - second.From, second.Around));              // to the second: that instant, the minutes asked
        Assert.Equal(30, second.From - minute.From);

        var day = CoeDocument.ParsePeriod("21/06/2026", "", "");
        Assert.Equal((86_399L, 0L, 9 * 3600 + 120L), (day.To - day.From, day.Around, minute.From - day.From));   // the whole day, nothing around

        var period = CoeDocument.ParsePeriod("21/06/2026", "23/06/2026", "10");
        Assert.Equal((3 * 86_400L - 1, 600L, "21/06/2026 → 23/06/2026"), (period.To - period.From, period.Around, period.Shown));
        var hours = CoeDocument.ParsePeriod("21/06/2026 09:00", "21/06/2026 10:30", "");
        Assert.Equal((5_400L + 59, 0L), (hours.To - hours.From, hours.Around));          // to the end of the last minute typed
    }

    [Theory]
    [InlineData("", "", "", "Write a date in From")]
    [InlineData("yesterday", "", "", "Write the date as")]
    [InlineData("21/06/2026", "32/06/2026", "", "Write the date as")]
    [InlineData("21/06/2026 25:00", "", "", "Write the date as")]
    [InlineData("23/06/2026", "21/06/2026", "", "ends before it starts")]
    [InlineData("21/06/2026 09:02", "21/06/2026 09:01", "", "ends before it starts")]
    [InlineData("21/06/2026 09:02", "", "-5", "cannot be negative")]
    [InlineData("21/06/2026 09:02", "", "soon", "whole minutes")]
    public void A_period_that_cannot_be_read_says_why(string from, string to, string around, string named) =>
        Assert.Contains(named, Assert.Throws<ArgumentException>(() => CoeDocument.ParsePeriod(from, to, around)).Message);

    [Fact]
    public void Rules_panel_numbers_read_comma_or_point_as_decimal_and_reject_the_rest()
    {
        Assert.Equal(1.5, CoeRuleSet.ParseMeters("1,5"));          // en-US binding read it as 15
        Assert.Equal(1.5, CoeRuleSet.ParseMeters(" 1.5 "));
        Assert.Equal(50, CoeRuleSet.ParseMeters("50"));
        Assert.Equal(30, CoeRuleSet.ParseSeconds("30"));
        foreach (var bad in new[] { "1.000", "1,5", "-5", "", "(3)", "1e3" })
            Assert.Equal(Loc.T("Write whole seconds and meters as numbers (decimal point or comma)."),
                Assert.Throws<ArgumentException>(() => CoeRuleSet.ParseSeconds(bad)).Message);
        foreach (var bad in new[] { "NaN", "Infinity", "-1", "1,000.5", "" })
            Assert.Throws<ArgumentException>(() => CoeRuleSet.ParseMeters(bad));
    }

    [Fact]
    public void Rebuilt_adds_a_child_with_the_same_focus_and_exclusions()
    {
        var doc = New();
        doc.Exclude(new CoeRef(0, "get_chat", 1, null), "msg", "noise");
        var parent = doc.Current;
        Assert.True(doc.Rebuilt("02/01/2030 03:04"));
        Assert.Equal(parent.Id, doc.Current.ParentId);
        Assert.Equal("Rebuilt from the report of 02/01/2030 03:04", doc.Current.Change);
        Assert.Equal(parent.Focus.Anchors[0].Keys, doc.Current.Focus.Anchors[0].Keys);
        Assert.Single(doc.Exclusions);
    }
}
