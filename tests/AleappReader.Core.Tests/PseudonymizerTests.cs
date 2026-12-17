using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AleappReader.Core.Tests;

/// <summary>Synthetic names and numbers only.</summary>
public sealed class PseudonymizerTests : IDisposable
{
    readonly SyntheticCase _c = new();
    readonly string _db = Path.Combine(Path.GetTempPath(), "AleappReaderTests", Guid.NewGuid().ToString("N") + "-ai.db");
    public void Dispose() { Pseudonymizer.Forget(_db); _c.Dispose(); try { File.Delete(_db); } catch (IOException) { } }

    const string Text = "Anna Example wrote to 3331111111 and anna@example.com, IBAN IT60X0542811101000000123456, see [get_chat#2]; " +
                        "+44 20 7946 0958 called mario.r_88. Annamaria is someone else. At 2024-05-01 10:00:00 (1714557600), order 123456.";

    Pseudonymizer New(AiStore store) => new(store, ["Anna Example", "Al"], ["mario.r_88", "true"], ["333 111 1111"]);

    [Fact]
    public void Values_become_placeholders_and_come_back()
    {
        var p = New(new AiStore(_db));
        var masked = p.Mask(Text);
        foreach (var v in new[] { "Anna Example", "3331111111", "anna@example.com", "IT60X0542811101000000123456", "7946", "mario.r_88" })
            Assert.DoesNotContain(v, masked);
        foreach (var v in new[] { "[get_chat#2]", "Annamaria", "2024-05-01 10:00:00", "1714557600", "123456", "PERSON_1", "EMAIL_1", "IBAN_1", "ID_1" })
            Assert.Contains(v, masked);
        Assert.Equal(2, Regex.Matches(masked, @"PHONE_\d+").Count);
        Assert.Equal(Text, p.Restore(masked));
        Assert.Equal(masked, p.Mask(masked)); // placeholders are not masked again
    }

    [Fact]
    public void Numbers_of_two_countries_ending_alike_are_two_placeholders_and_a_national_one_is_its_number()
    {
        var p = new Pseudonymizer(new AiStore(_db), [], [], ["+39 333 111 1111"]);
        var masked = p.Mask("from +39 333 111 1111 to +44 333 111 1111, again 3331111111");
        var ph = Regex.Matches(masked, @"PHONE_\d+").Select(m => m.Value).ToList();
        Assert.Equal(3, ph.Count);
        Assert.NotEqual(ph[0], ph[1]);   // two countries: two numbers
        Assert.Equal(ph[0], ph[2]);      // without its country code: the only known number ending with it
        Assert.Equal("from +39 333 111 1111 to +44 333 111 1111, again +39 333 111 1111", p.Restore(masked));
    }

    [Fact]
    public void Another_process_shares_the_placeholders_through_the_base()
    {
        var store = new AiStore(_db);
        var first = New(store).Mask(Text);
        var other = New(new AiStore(_db));
        Assert.Equal(first, other.Mask(Text));
        var known = new Pseudonymizer(new AiStore(_db), [], [], []); // knows no value: reads them back from the base
        Assert.Equal(Text, known.Restore(first));
        Assert.Equal("PERSON_999 stays", known.Restore("PERSON_999 stays"));
    }

    [Fact]
    public void A_placeholder_with_a_number_too_long_for_the_base_stays_as_written()
    {
        var p = New(new AiStore(_db));
        p.Mask(Text); // the base exists and holds placeholders
        Assert.Equal("PERSON_99999999999 and ID_123456789012345678901 stay",
                     p.Restore("PERSON_99999999999 and ID_123456789012345678901 stay"));
    }

    [Fact]
    public void A_name_that_is_a_category_or_an_app_of_the_case_is_not_a_person()
    {
        // as an Android account named after its app: a "person" Messages (a category) and Trips (an artifact's app part)
        using (var con = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(_c.Report, "_lava_artifacts.db")};Pooling=False"))
        {
            con.Open();
            using var cmd = con.CreateCommand();
            cmd.CommandText = "INSERT INTO get_contacts VALUES ('Messages','',NULL), ('Trips','',NULL)";
            cmd.ExecuteNonQuery();
        }
        using var s = CaseSession.Open(_c.Report);
        var masked = Pseudonymizer.For(s, new AiStore(_db)).Mask("Chat Messages · Messages · Trips; Anna Example");
        Assert.StartsWith("Chat Messages · Messages · Trips; PERSON_", masked);
    }

    [Fact]
    public void Mcp_answers_go_pseudonymized_and_its_arguments_are_read_back()
    {
        using var s = CaseSession.Open(_c.Report);
        var store = new AiStore(_db);
        var mcp = new McpServer(s, store) { Masking = new(() => Pseudonymizer.For(s, store)) };
        string Call(string json) => (string)mcp.Handle("tools/call", JsonNode.Parse(json))["content"]![0]!["text"]!;

        var record = Call("""{"name":"read_record","arguments":{"table":"get_contacts","row":1}}""");
        Assert.DoesNotContain("Anna Example", record);
        Assert.DoesNotContain("333 111 1111", record);
        var person = Regex.Match(record, @"PERSON_\d+").Value;
        Assert.NotEqual("", person);

        var found = Call("{\"name\":\"search\",\"arguments\":{\"query\":\"" + person + "\"}}");
        Assert.Contains("[get_contacts#1]", found);
        Assert.Contains(store.Sends(), x => x.Purpose.EndsWith("· pseudonymized") && !x.Sent.Contains("Anna Example"));
    }
}
