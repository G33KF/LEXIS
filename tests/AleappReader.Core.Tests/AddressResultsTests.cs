using System.Net;
using System.Text.Json;

namespace AleappReader.Core.Tests;

public class AddressResultsTests : IDisposable
{
    readonly SyntheticCase _c = new();
    public void Dispose() => _c.Dispose();

    static readonly DateTimeOffset At = new(2026, 11, 2, 10, 0, 0, TimeSpan.Zero);

    // synthetic street and ids: no case data
    static OnlineAddress Online(string key) => new(key, At, "Via di Prova", "12", "40100", "Bologna", "Bologna", "Emilia-Romagna", "Italia",
        "12, Via di Prova, Bologna, Emilia-Romagna, 40100, Italia", "way", 123456, "Data © OpenStreetMap contributors, ODbL 1.0. http://osm.org/copyright");

    static OfflineAddress Offline() => new("Via di Prova", "12", null, "Bologna", "Bologna", "Emilia-Romagna", "IT",
        new CapResult("40100", CapQuality.Deduced, CapBasis.Places, 7, 8), 3.5, "08f1ea4c6d6a4a1b0001", ["it/countrywide"], "2026-10-21.0");

    [Fact]
    public void The_best_saved_address_is_the_online_one_else_the_offline_one()
    {
        var key = GeoKey.Of(44.4938, 11.3387);
        var off = AddressRecord.Of(Offline(), key, At);
        var on = AddressRecord.Of(Online(key));
        Assert.Null(ExportAddress.Of([]));
        var a = ExportAddress.Of([off])!;
        Assert.Equal((off.AsOffline()!.Text, false, "offline, indicative"), (a.Text, a.Online, a.Source));
        var b = ExportAddress.Of([off, on])!;
        Assert.Equal((on.AsOnline()!.Text, true, "online"), (b.Text, b.Online, b.Source));
        Assert.Equal([off, on], b.Saved);
    }

    [Fact]
    public void A_tables_saved_addresses_are_read_by_row_and_reading_creates_no_address_base()
    {
        using var s = CaseSession.Open(_c.Report);
        var chat = s.Manifest.Artifacts.Single(a => a.TableName == "get_chat");
        var store = GeoStore.For(s);
        Assert.Empty(ExportAddress.For(s, chat.TableName));
        Assert.Null(ExportAddress.At(s, 44.4938, 11.3387));
        Assert.False(File.Exists(store.Path));                     // a grid or an export only reads

        var key = GeoKey.Of(44.4938, 11.3387);
        store.Save(AddressRecord.Of(Online(key)));
        store.Link(GeoRef.Row(chat, 2), key);
        store.Link(new GeoRef("row", "get_chat_old#3"), key);      // another table whose name begins the same
        store.Link(GeoRef.Row(chat, 4), GeoKey.Of(45.0, 9.0));      // a position with nothing saved
        var d = ExportAddress.For(s, chat.TableName);
        Assert.Equal([2L], d.Keys);
        Assert.True(d[2].Online);
        Assert.Equal(d[2].Text, ExportAddress.At(s, 44.4938, 11.3387)!.Text);
    }

    [Fact]
    public void Exports_carry_each_records_derived_address_and_the_html_report_ends_with_its_sources()
    {
        using var s = CaseSession.Open(_c.Report);
        using var con = s.OpenDb();
        var chat = s.Manifest.Artifacts.Single(a => a.TableName == "get_chat");
        var cols = ArtifactQuery.ExistingColumns(con, chat);
        var on = AddressRecord.Of(Online(GeoKey.Of(44.4938, 11.3387)));
        var ad = new Dictionary<long, ExportAddress> { [1] = ExportAddress.Of([on])! };
        ExportSection Section(IReadOnlyDictionary<long, ExportAddress>? addresses) =>
            new(chat.Name, cols, ArtifactQuery.All(con, chat), Artifact: chat, Addresses: addresses);

        var csv = Path.Combine(_c.Root, "a.csv");
        CsvExporter.Write(csv, Section(ad));
        var lines = File.ReadAllLines(csv);
        Assert.EndsWith(",Address (derived),Address source", lines[0]);
        // a CSV handed on keeps the credit of the address's sources in its source cell
        Assert.EndsWith("," + CsvExporter.Cell(ad[1].Text) + "," + CsvExporter.Cell("online · " + string.Join("; ", AddressLookup.Attributions([on]))), lines[1]);
        Assert.Contains("© OpenStreetMap contributors, ODbL", lines[1]);

        var json = Path.Combine(_c.Root, "a.json");
        JsonExporter.Write(json, [Section(ad)]);
        var doc = JsonDocument.Parse(File.ReadAllText(json)).RootElement[0];
        var row = doc.GetProperty("rows").EnumerateArray().Single(r => r.GetProperty("rowid").GetInt64() == 1);
        Assert.Equal((ad[1].Text, "online"), (row.GetProperty("_address").GetString(), row.GetProperty("_address_source").GetString()));
        Assert.Equal(AddressLookup.Attributions([on]), doc.GetProperty("address_sources").EnumerateArray().Select(e => e.GetString()!));

        var html = Path.Combine(_c.Root, "a.html");
        HtmlReportExporter.Write(html, s, [Section(ad)], "r");
        var page = File.ReadAllText(html);
        Assert.Contains($"<tr class=\"tr\"><td colspan=\"{cols.Count}\">Address (derived): {WebUtility.HtmlEncode(ad[1].Text)}<span class=\"by\">online</span></td></tr>", page);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(page, "<h2>Address sources</h2>"));               // once, after every section
        Assert.True(page.IndexOf("<h2>Address sources</h2>", StringComparison.Ordinal) > page.LastIndexOf("</table>", StringComparison.Ordinal));
        Assert.All(AddressLookup.Attributions([on]), line => Assert.Contains(WebUtility.HtmlEncode(line), page));

        var plain = Path.Combine(_c.Root, "p.html");
        HtmlReportExporter.Write(plain, s, [Section(null)], "r");
        Assert.DoesNotContain("Address (derived)", File.ReadAllText(plain));
        Assert.DoesNotContain("Address sources", File.ReadAllText(plain));
    }

    [Fact]
    public void A_chat_page_gives_the_saved_address_under_its_shared_location_and_credits_its_sources()
    {
        var lava = Path.Combine(_c.Report, "_lava_data.lava");
        File.WriteAllText(lava, File.ReadAllText(lava).Replace("\"Contacts\": [{", """
            "Places": [{"artifact_key": "get_places", "name": "Shared Locations", "tablename": "get_places", "module": "chat",
              "column_map": {"lat": "Latitude", "lon": "Longitude", "mid": "Message ID"}, "record_count": 1}],
            "Contacts": [{
            """));
        using (var w = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(_c.Report, "_lava_artifacts.db")};Pooling=False"))
        {
            w.Open();
            w.Exec("CREATE TABLE get_places (lat TEXT, lon TEXT, mid TEXT); INSERT INTO get_places VALUES ('45.4642','9.19','502');");
        }
        using var s = CaseSession.Open(_c.Report);
        using var con = s.OpenDb();
        var chat = s.Manifest.Artifacts.Single(a => a.TableName == "get_chat");
        var one = ConversationBuilder.Build(con, s, chat, 100).Conversations.Single(c => c.Key == "1");
        string Page()
        {
            var p = Path.Combine(_c.Root, $"c{Guid.NewGuid():N}.html");
            ChatHtmlExporter.Write(p, s, chat, one);
            return File.ReadAllText(p);
        }

        var before = Page();
        Assert.Contains("Location 45.4642, 9.19", before);
        Assert.DoesNotContain("Address (derived)", before);
        Assert.DoesNotContain("Address sources", before);
        Assert.False(File.Exists(GeoStore.For(s).Path));

        var on = AddressRecord.Of(Online(GeoKey.Of(45.4642, 9.19)));
        GeoStore.For(s).Save(on);                                   // saved by position only: the location is a sibling's row
        var page = Page();
        Assert.Contains($"map</a></div><div class=\"extra\">Address (derived): {WebUtility.HtmlEncode(on.AsOnline()!.Text)} (online)</div>", page);
        Assert.Contains("<h2>Address sources</h2>", page);
        Assert.All(AddressLookup.Attributions([on]), line => Assert.Contains(WebUtility.HtmlEncode(line), page));
    }
}
