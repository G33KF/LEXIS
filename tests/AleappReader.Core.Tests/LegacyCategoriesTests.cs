namespace AleappReader.Core.Tests;

public class LegacyCategoriesTests
{
    static LavaManifest Read(string leapp, string category, string table, string module, string name) =>
        LavaManifest.Parse(System.Text.Json.JsonDocument.Parse(
            $$$"""{"parser_info":{"leapp_name":"{{{leapp}}}"},"artifacts":{"{{{category}}}":[{"tablename":"{{{table}}}","module":"{{{module}}}","name":"{{{name}}}"}]}}""")
            .RootElement);

    static (string Category, string Report) Of(LavaManifest m) => (m.Artifacts[0].Category, m.Artifacts[0].ReportCategory);

    [Fact]
    public void An_artifact_of_a_known_table_keeps_the_category_it_had_beside_the_reports_one()
        => Assert.Equal(("Accounts", "Accounts & Credentials"), Of(Read("ALEAPP", "Accounts & Credentials", "accounts_ce", "accountsCe", "Accounts_ce")));

    [Fact]
    public void An_unknown_table_of_a_known_module_takes_the_modules_category()
        => Assert.Equal(("Zangi", "Messaging"), Of(Read("ALEAPP", "Messaging", "zangi_new_table", "ZangiChats", "New table")));

    [Fact]
    public void An_unknown_artifact_under_a_new_generic_category_is_filed_by_the_app_its_name_starts_with()
        => Assert.Equal(("Signal", "Messaging"), Of(Read("ALEAPP", "Messaging", "lexis_signal_x", "LEXIS_Signal", "Signal - Stories")));

    [Fact]
    public void A_report_made_before_the_regrouping_reads_as_it_did()
    {
        Assert.Equal(("WhatsApp", "WhatsApp"), Of(Read("ALEAPP", "WhatsApp", "lexis_new", "LEXIS_X", "WhatsApp - New")));
        Assert.Equal(("Messaging", "Messaging"), Of(Read("", "Messaging", "accounts_ce", "accountsCe", "Signal - Stories"))); // no LEAPP named
    }

    [Fact]
    public void Each_core_reads_its_own_earlier_categories()
        => Assert.Equal(("Messaging", "Messaging"), Of(Read("iLEAPP", "Messaging", "accounts_ce", "accountsCe", "Accounts_ce"))); // an ALEAPP table

    [Fact]
    public void What_the_rules_do_not_place_goes_where_the_reports_category_says_and_the_rules_still_come_first()
    {
        static (MacroCategory, string) C(string name, string report) =>
            MacroCategories.Classify(new ArtifactInfo { Category = name.Split(" - ")[0], ReportCategory = report, Name = name, TableName = "t", Columns = [] });
        Assert.Equal((MacroCategories.Social, "Dating"), C("Hinge - Prompt Answers", "Dating"));
        Assert.Equal((MacroCategories.Networks, "Connected Devices"), C("Dahua CCTV - Channels", "Smart Home & Connected Devices"));
        Assert.Equal((MacroCategories.Calls, "Call Log"), C("Zangi - Calls", "Messaging")); // the rules first
        Assert.Equal((MacroCategories.Other, "Other"), C("Nova Launcher Layout", "Nova Launcher")); // a report from before
    }

    [Fact]
    public void Every_category_a_LEXIS_module_declares_has_a_group()
    {
        var root = Path.GetDirectoryName(LocTests.Src)!;
        var declared = new[] { "ALEAPP", "ILEAPP" }
            .SelectMany(core => Directory.EnumerateFiles(Path.Combine(root, core, "scripts", "lexis_artifacts"), "*.py", SearchOption.AllDirectories))
            .SelectMany(f => System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(f), """["']category["']\s*:\s*["']([^"']+)["']"""))
            .Select(m => m.Groups[1].Value).Distinct().ToList();
        Assert.NotEmpty(declared);
        var other = declared.Where(c => MacroCategories.Classify(new ArtifactInfo
            { Category = c, ReportCategory = c, Name = "Zq - Zq", TableName = "t", Columns = [] }).Macro == MacroCategories.Other);
        Assert.Empty(other);
    }
}
