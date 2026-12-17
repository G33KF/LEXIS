using System.Globalization;
using AleappReader.Core.Coe;

namespace AleappReader.Core.Tests;

/// <summary>Task 128: the copies an import or a migration writes again in one table, two artifacts of one database, the app of
/// a system store, and the country a call log or an operator's roaming SMS names. Synthetic data only.</summary>
public sealed class CoeCountryCopiesTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "AleappReaderTests", Guid.NewGuid().ToString("N"));
    const long T0 = CoeCase.T0;
    const string Welcome = "Welcome to Freedonia! Your national offer applies here. To turn data roaming off go to Settings.";

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    static string S(long v) => v.ToString(CultureInfo.InvariantCulture);
    static CoeFocus Period(long from, long to) => new([new CoeAnchor(CoeAnchorKind.Period, [S(from), S(to)], "", "user")], 0, 0);

    string Case()
    {
        var rep = Path.Combine(_root, "ALEAPP_Reports_t128");
        Directory.CreateDirectory(rep);
        const string Sms = "Dump/data/data/com.android.providers.telephony/databases/mmssms.db";
        static string Chat(string table, string name, string source) => $$$"""
            { "artifact_key": "{{{table}}}", "name": "{{{name}}}", "tablename": "{{{table}}}", "module": "smsmms", "source_path": "{{{source}}}",
              "column_map": {"timestamp": "Timestamp", "thread_id": "Thread ID", "body": "Body", "direction": "Direction", "address": "Address"},
              "record_count": 5, "object_columns": [{"name": "timestamp", "type": "datetime"}],
              "data_views": {"conversation": {"conversationDiscriminatorColumn": "thread_id", "textColumn": "body", "directionColumn": "direction",
                "directionSentValue": "Sent", "timeColumn": "timestamp", "senderColumn": "address", "sentMessageStaticLabel": "Local User"}} }
            """;
        File.WriteAllText(Path.Combine(rep, "_lava_data.lava"), $$$"""
        { "lava_schema_version": 2, "parser_info": {"leapp_name": "ALEAPP", "leapp_version": "test"},
          "param_input": "C:/in/z.zip", "param_type": "zip", "param_profile": null, "processing_status": "Complete",
          "lava_db_name": "_lava_artifacts.db", "modules": [{"module_name": "smsmms", "module_status": "Complete"}],
          "artifacts": {
            "Messaging": [{{{Chat("get_sms", "SMS messages", Sms)}}}, {{{Chat("get_sms_combined", "SMS and MMS messages", Sms)}}}],
            "Call Logs": [{ "artifact_key": "get_calllog", "name": "Call log", "tablename": "get_calllog", "module": "calllog",
              "source_path": "Dump/data/data/com.samsung.android.providers.contacts/databases/calllog.db",
              "column_map": {"timestamp": "Timestamp", "number": "Number", "duration": "Duration", "country_iso": "Country ISO"},
              "record_count": 5, "object_columns": [{"name": "timestamp", "type": "datetime"}] }],
            "Email": [{ "artifact_key": "get_imap", "name": "IMAP - Emails", "tablename": "get_imap", "module": "imap",
              "source_path": "Dump/data/data/com.google.android.gm/databases/EmailProvider.db",
              "column_map": {"timestamp": "Timestamp", "from": "From", "to": "To", "subject": "Subject", "direction": "Direction"},
              "record_count": 1, "object_columns": [{"name": "timestamp", "type": "datetime"}] }],
            "Location": [{ "artifact_key": "cells", "name": "Cell Locations", "tablename": "cells", "module": "cells",
              "source_path": "Dump/private/var/root/Library/Caches/locationd/cache_encryptedB.db",
              "column_map": {"timestamp": "Timestamp", "latitude": "Latitude", "longitude": "Longitude", "mcc": "MCC", "mnc": "MNC"},
              "record_count": 3, "object_columns": [{"name": "timestamp", "type": "datetime"}] },
              { "artifact_key": "siminfo", "name": "siminfo", "tablename": "siminfo", "module": "siminfo",
              "source_path": "Dump/data/user_de/0/com.android.providers.telephony/databases/telephony.db",
              "column_map": {"timestamp": "Timestamp", "mcc": "MCC", "mnc": "MNC"},
              "record_count": 1, "object_columns": [{"name": "timestamp", "type": "datetime"}] }]
          } }
        """);
        using var con = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(rep, "_lava_artifacts.db")};Pooling=False");
        con.Open();
        // the operator's welcome three times at one second (a migration wrote it again), a friend's "ok" twice at one second
        var rows = $"({T0},'2','{Welcome}','Received','Operator'), ({T0},'2','{Welcome}','Received','Operator'), ({T0},'2','{Welcome}','Received','Operator'), "
                 + $"({T0 + 60},'3','ok','Received','+393331111111'), ({T0 + 60},'3','ok','Received','+393331111111')";
        con.Exec($"""
            CREATE TABLE get_sms (timestamp INTEGER, thread_id TEXT, body TEXT, direction TEXT, address TEXT);
            INSERT INTO get_sms VALUES {rows};
            CREATE TABLE get_sms_combined (timestamp INTEGER, thread_id TEXT, body TEXT, direction TEXT, address TEXT);
            INSERT INTO get_sms_combined VALUES {rows};
            CREATE TABLE get_calllog (timestamp INTEGER, number TEXT, duration INTEGER, country_iso TEXT);
            INSERT INTO get_calllog VALUES ({T0 + 100},'+393332222222',40,'it'), ({T0 + 100},'+393332222222',40,'it'),
              ({T0 + 200},'+393332222222',10,'IT'), ({T0 + 300},'None',5,'FD'), ({T0 + 400},'+393332222222',7,'FD');
            CREATE TABLE get_imap (timestamp INTEGER, "from" TEXT, "to" TEXT, subject TEXT, direction TEXT);
            INSERT INTO get_imap VALUES ({T0 + 500},'someone@example.com','me@example.com','Hello','Received');
            CREATE TABLE cells (timestamp INTEGER, latitude REAL, longitude REAL, mcc TEXT, mnc TEXT);
            INSERT INTO cells VALUES ({T0 + 150},45.0,9.0,'222','10'), ({T0 + 250},45.1,9.1,'222','10'), ({T0 + 350},1.0,1.0,'999','01');
            CREATE TABLE siminfo (timestamp INTEGER, mcc TEXT, mnc TEXT);
            INSERT INTO siminfo VALUES ({T0 + 160},'262','01');
            """);
        return rep;
    }

    [Fact]
    public void A_long_text_or_a_call_written_again_at_the_same_second_is_one_event_and_a_short_one_is_not()
    {
        using var s = CaseSession.Open(Case());
        var ev = CoeCollector.Collect([s], Period(T0 - 60, T0 + 600)).Events.Where(e => e.Lane == CoeLane.Communications).ToList();
        var welcome = Assert.Single(ev, e => e.Text == Welcome);              // 3 rows in each of two artifacts of one database
        Assert.Equal(5, welcome.Copies.Count);
        Assert.Equal(("get_sms", 1L), (welcome.Ref.TableName, welcome.Ref.RowId));
        Assert.Equal(2, ev.Count(e => e.Text == "ok"));                       // two "ok" are two messages, each with its copy
        Assert.All(ev.Where(e => e.Text == "ok"), e => Assert.Single(e.Copies));
        var call = Assert.Single(ev, e => e.Ref.TableName == "get_calllog" && e.Epoch == T0 + 100);
        Assert.Single(call.Copies);
    }

    [Fact]
    public void Every_communication_names_its_app_and_a_none_party_is_unknown()
    {
        using var s = CaseSession.Open(Case());
        var ev = CoeCollector.Collect([s], Period(T0 - 60, T0 + 600)).Events.Where(e => e.Lane == CoeLane.Communications).ToList();
        Assert.All(ev.Where(e => e.Ref.TableName.StartsWith("get_sms", StringComparison.Ordinal)), e => Assert.Equal("SMS/MMS", e.App));
        Assert.All(ev.Where(e => e.Ref.TableName == "get_calllog"), e => Assert.Equal("Phone call log", e.App));
        Assert.Equal("Gmail", Assert.Single(ev, e => e.Ref.TableName == "get_imap").App);
        var none = Assert.Single(ev, e => e.Epoch == T0 + 300);
        Assert.Equal("", none.PartyShown);
        Assert.Contains("Phone call log", CoeSynopsis.Sentence(none), StringComparison.Ordinal);
    }

    [Fact]
    public void The_country_of_a_roaming_sms_and_of_the_call_log_is_on_the_events_and_in_the_summary()
    {
        using var s = CaseSession.Open(Case());
        var g = CoeCollector.Collect([s], Period(T0 - 60, T0 + 600));
        var welcome = Assert.Single(g.Events, e => e.Text == Welcome);
        Assert.Equal(("Freedonia", "sms"), (welcome.Country, welcome.CountryVia));
        Assert.All(g.Events.Where(e => e.Text == "ok"), e => Assert.Equal("", e.Country));
        Assert.Equal(["IT", "IT", "FD", "FD"], g.Events.Where(e => e.CountryVia == "call").OrderBy(e => e.Epoch).Select(e => e.Country));
        var rows = CoeSynopsis.Build(g, null, _ => true, TimeZoneInfo.Utc);
        var at = rows.ToList().FindIndex(r => r.Role == CoeSynopsisRole.Section && r.Text == "Country indications");
        Assert.True(at >= 0);
        var facts = rows.Skip(at + 1).TakeWhile(r => r.Role != CoeSynopsisRole.Section && r.Role != CoeSynopsisRole.Title)
            .Where(r => r.Role == CoeSynopsisRole.Fact && !r.Text.Contains("mobile country code", StringComparison.Ordinal)).ToList();
        Assert.Equal(3, facts.Count);                                         // the SMS, the IT run, the FD run (the cells' MCC: below)
        Assert.StartsWith("Freedonia: operator SMS", facts[0].Text, StringComparison.Ordinal);
        Assert.Contains("IT: country code of 2 calls", facts[1].Text, StringComparison.Ordinal);
        Assert.Contains("FD: country code of 2 calls", facts[2].Text, StringComparison.Ordinal);
        Assert.All(facts, f => Assert.True(f.Inferred));
    }

    [Fact]
    public void The_mobile_country_code_of_a_network_is_a_country_indication_and_a_sims_own_is_not()
    {
        using var s = CaseSession.Open(Case());
        var g = CoeCollector.Collect([s], Period(T0 - 60, T0 + 600));
        Assert.Equal(["IT (MCC 222)", "IT (MCC 222)", "MCC 999"],
            g.Events.Where(e => e.CountryVia == "mcc").OrderBy(e => e.Epoch).Select(e => e.Country));
        Assert.DoesNotContain(g.Events, e => e.Ref.TableName == "siminfo" && e.Country != "");
        var facts = CoeSynopsis.Build(g, null, _ => true, TimeZoneInfo.Utc).Where(r => r.Role == CoeSynopsisRole.Fact
            && r.Text.Contains("mobile country code", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, facts.Count);                                          // the IT run (2 cells), then the unknown code
        Assert.StartsWith("IT (MCC 222): mobile country code of the network in 2 records", facts[0].Text, StringComparison.Ordinal);
        Assert.StartsWith("MCC 999:", facts[1].Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Benvenuto in Germania! Il roaming dati è attivo.", "Germania")]
    [InlineData("Willkommen in Österreich! Roaming ist aktiv.", "Österreich")]
    [InlineData("Welcome to the United Kingdom. Data roaming charges may apply.", "United Kingdom")]
    [InlineData("Welcome to Rome! See you at dinner.", "")]             // no operator's message: no roaming
    [InlineData("roaming: welcome to my house", "")]
    public void A_roaming_welcome_names_its_country(string text, string country) =>
        Assert.Equal(country, CoeCollector.RoamingCountry(text));
}
