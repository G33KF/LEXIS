using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace AleappReader.Core.Tests;

/// <summary>A {StaticResource} that is not in reach throws only when WPF draws it (the Device tab once asked for a style kept
/// in the Overview tab's resources): every one must be defined in an ancestor's Resources, in its dictionary or globally.</summary>
public sealed class XamlResourceTests
{
    static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void Every_static_resource_is_in_reach()
    {
        var app = Path.Combine(LocTests.Src, "AleappReader.App");
        var files = Directory.EnumerateFiles(app, "*.xaml", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .ToDictionary(f => f, f => XDocument.Load(f));
        static IEnumerable<string> Keys(IEnumerable<XElement> els) => els.Select(e => (string?)e.Attribute(X + "Key")).OfType<string>();
        // App.xaml and the dictionaries it merges are global
        var global = Keys(files[Path.Combine(app, "App.xaml")].Descendants()).ToHashSet();
        foreach (var d in files.Values.Where(d => d.Root!.Name.LocalName == "ResourceDictionary")) global.UnionWith(Keys(d.Root!.Elements()));

        var missing = new List<string>();
        foreach (var (file, doc) in files)
            foreach (var el in doc.Descendants())
                foreach (var a in el.Attributes())
                    foreach (Match m in Regex.Matches(a.Value, @"\{StaticResource\s+([^\s}]+)\}"))
                    {
                        var key = m.Groups[1].Value;
                        var found = global.Contains(key) || el.AncestorsAndSelf().Any(p =>
                            Keys(p.Elements().Where(c => c.Name.LocalName.EndsWith(".Resources")).SelectMany(c => c.Descendants())).Contains(key) ||
                            p.Name.LocalName == "ResourceDictionary" && Keys(p.Elements()).Contains(key));
                        if (!found) missing.Add($"{Path.GetFileName(file)}: {key} (on {el.Name.LocalName})");
                    }
        Assert.Empty(missing);
    }

    /// <summary>The palettes of the themes (Classic, ModernLight, ModernDark) are loaded one at a time: a key one of them lacks
    /// would throw only in that theme.</summary>
    [Fact]
    public void Every_palette_has_the_same_keys()
    {
        var palettes = Directory.EnumerateFiles(Path.Combine(LocTests.Src, "AleappReader.App", "Themes"), "*.xaml")
            .ToDictionary(Path.GetFileNameWithoutExtension, f => XDocument.Load(f).Root!.Elements().Select(e => (string?)e.Attribute(X + "Key")).OfType<string>().ToHashSet());
        Assert.Equal(["Classic", "ModernDark", "ModernLight"], palettes.Keys.Order());
        foreach (var (name, keys) in palettes)
            Assert.True(keys.SetEquals(palettes["Classic"]), $"{name}: {string.Join(", ", keys.Except(palettes["Classic"]).Concat(palettes["Classic"].Except(keys)))}");
    }
}
