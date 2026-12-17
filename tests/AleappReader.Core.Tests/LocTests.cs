using System.Text.Json;
using System.Text.RegularExpressions;
using AleappReader.Core;

namespace AleappReader.Core.Tests;

/// <summary>Tests that set LEXIS's process-wide display settings (language, date format, time zone) run alone.</summary>
[CollectionDefinition("Display settings", DisableParallelization = true)]
public sealed class DisplaySettings;

/// <summary>Every LEXIS text marked for translation has one in each language, with the same placeholders.</summary>
[Collection("Display settings")]
public sealed class LocTests
{
    internal static readonly string Src = FindSrc();
    static readonly string[] Codes = ["it", "de", "fr"];

    static string FindSrc()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "src", "AleappReader.Core", "Loc.cs"))) return Path.Combine(d.FullName, "src");
        throw new DirectoryNotFoundException("src");
    }

    static IEnumerable<string> SourceFiles(params string[] patterns) => patterns
        .SelectMany(p => Directory.EnumerateFiles(Src, p, SearchOption.AllDirectories))
        .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));

    /// <summary>The keys the source asks for: Loc.T("…"), Loc.Tc("ctx", "…") as "ctx|…", and {local:T '…'} in XAML.</summary>
    static HashSet<string> Keys()
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in SourceFiles("*.cs"))
        {
            var text = File.ReadAllText(f);
            foreach (Match m in Regex.Matches(text, @"Loc\.T\(\s*""((?:[^""\\]|\\.)*)""")) keys.Add(Regex.Unescape(m.Groups[1].Value));
            foreach (Match m in Regex.Matches(text, @"Loc\.Tc\(\s*""([^""]*)""\s*,\s*""((?:[^""\\]|\\.)*)""")) keys.Add(m.Groups[1].Value + "|" + Regex.Unescape(m.Groups[2].Value));
            foreach (Match m in Regex.Matches(text, @"/\*choice\*/""((?:[^""\\]|\\.)*)""")) keys.Add("choice|" + Regex.Unescape(m.Groups[1].Value));
        }
        foreach (var f in SourceFiles("*.xaml"))
            foreach (Match m in Regex.Matches(File.ReadAllText(f), @"\{local:T\s+'((?:[^'\\]|\\.)*)'\}"))
                keys.Add(System.Net.WebUtility.HtmlDecode(Regex.Replace(m.Groups[1].Value, @"^\{\}|\\(.)", "$1")));
        return keys;
    }

    static Dictionary<string, string> Dictionary(string code) =>
        JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(Src, "AleappReader.Core", "Resources", "Lang", $"ui.{code}.json")))!;

    static string[] Placeholders(string s) => [.. Regex.Matches(s, @"\{\d+(?:[,:][^}]*)?\}").Select(m => m.Value).Order()];

    [Fact]
    public void Marked_texts_are_literals_the_test_can_read()
    {
        var bad = SourceFiles("*.cs").Where(f => !f.EndsWith("TExtension.cs") && Regex.IsMatch(File.ReadAllText(f), @"Loc\.Tc?\(\s*[$@]|Loc\.T\(\s*[^""\s]")).ToList();
        Assert.True(bad.Count == 0, "Loc.T without a plain literal first (use Loc.T(\"… {0}\", x), one call per text): " + string.Join(", ", bad));
    }

    [Fact]
    public void Every_marked_text_has_a_translation_in_each_language_and_no_entry_is_left_over()
    {
        var keys = Keys();
        Assert.NotEmpty(keys);
        foreach (var code in Codes)
        {
            var d = Dictionary(code);
            var missing = keys.Where(k => !d.TryGetValue(k, out var t) || string.IsNullOrWhiteSpace(t)).ToList();
            Assert.True(missing.Count == 0, $"{code}: {missing.Count} missing, e.g. " + string.Join(" | ", missing.Take(10)));
            var unused = d.Keys.Where(k => !keys.Contains(k)).ToList();
            Assert.True(unused.Count == 0, $"{code}: {unused.Count} not used, e.g. " + string.Join(" | ", unused.Take(10)));
        }
    }

    [Fact]
    public void Each_translation_keeps_the_placeholders_of_its_english_text()
    {
        foreach (var code in Codes)
        {
            var wrong = Dictionary(code).Where(p => !Placeholders(p.Key).SequenceEqual(Placeholders(p.Value))).Select(p => p.Key).ToList();
            Assert.True(wrong.Count == 0, $"{code}: " + string.Join(" | ", wrong.Take(10)));
        }
    }

    [Fact]
    public void English_and_missing_entries_show_the_english_text()
    {
        try
        {
            Loc.Init("en");
            Assert.Equal("Language", Loc.T("Language"));
            Loc.Init("it");
            Assert.Equal("it", Loc.Language);
            Assert.Equal("Lingua", Loc.T("Language"));
            Assert.Equal("not a LEXIS text {0}", Loc.T("not a LEXIS text {0}"));
            Assert.Equal("not a LEXIS text 3", Loc.T("not a LEXIS text {0}", 3));
            Assert.Equal("Language", Loc.Tc("nowhere", "Language"));
            Loc.Init("xx");
            Assert.Equal("en", Loc.Language);
        }
        finally { Loc.Init("en"); }
    }
}

/// <summary>Dates LEXIS shows follow the format chosen; what it keeps, compares and exports stays yyyy-MM-dd.</summary>
[Collection("Display settings")]
public sealed class DateFormatTests
{
    static readonly ColumnInfo Time = new("t", "Time", "datetime");
    static readonly ColumnInfo Text = new("x", "Text", null);

    [Fact]
    public void European_format_applies_only_to_what_is_shown()
    {
        var at = DateTimeOffset.Parse("2026-06-21T12:05:00Z");
        try
        {
            ValueFormatter.DateFormat = "dd/MM/yyyy";
            Assert.Equal("21/06/2026 12:05:00 UTC", ValueFormatter.ShowTime(at));
            Assert.Equal("2026-06-21 12:05:00 UTC", ValueFormatter.FormatTime(at)); // kept, sorted, exported
            Assert.Equal("2026-06-21 12:05:00 UTC", ValueFormatter.Format(at.ToUnixTimeSeconds(), Time));
            Assert.Equal("21/06/2026 12:05:00 UTC", ValueFormatter.ShownValue(at.ToUnixTimeSeconds(), Time));
            Assert.Equal("21/06/2026", ValueFormatter.Shown("2026-06-21"));
            Assert.Equal("21/06/2026", ValueFormatter.Shown(new DateOnly(2026, 6, 21)));
            // what the report holds as text is shown as it is
            Assert.Equal("2026-06-21 meeting", ValueFormatter.ShownValue("2026-06-21 meeting", Text));
            Assert.Equal("2026-06-21T10:00", ValueFormatter.ShownValue("2026-06-21T10:00", Text));
            Assert.Equal("20260621", ValueFormatter.Shown("20260621"));
            Assert.Equal("2026-13-45 x", ValueFormatter.Shown("2026-13-45 x"));
        }
        finally { ValueFormatter.DateFormat = "yyyy-MM-dd"; }
        Assert.Equal("2026-06-21 12:05:00 UTC", ValueFormatter.ShowTime(at));
    }

    [Theory]
    [InlineData("21/06/2026", 2026, 6, 21, 0, 0)]
    [InlineData("1/6/2026", 2026, 6, 1, 0, 0)]
    [InlineData("2026-06-21", 2026, 6, 21, 0, 0)]
    [InlineData("21/06/2026 14:30", 2026, 6, 21, 14, 30)]
    [InlineData(" 2026-06-21 9:05 ", 2026, 6, 21, 9, 5)]
    public void Typed_dates_are_read_in_both_forms(string typed, int y, int mo, int d, int h, int mi)
    {
        Assert.True(ValueFormatter.TryParseTyped(typed, out var t));
        Assert.Equal(new DateTime(y, mo, d, h, mi, 0), t);
    }

    [Theory]
    [InlineData("06/21/2026")]
    [InlineData("21.06.2026")]
    [InlineData("tomorrow")]
    [InlineData("")]
    public void Other_typed_dates_are_refused(string typed) => Assert.False(ValueFormatter.TryParseTyped(typed, out _));
}
