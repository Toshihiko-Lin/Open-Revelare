using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class LocalizationParityTests
{
    private static string GuiRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            string root = Path.Combine(dir.FullName, "OpenRevelare.Gui");
            if (File.Exists(Path.Combine(root, "App.axaml"))) return root;
        }
        throw new DirectoryNotFoundException("OpenRevelare.Gui");
    }

    private static Dictionary<string, string> Catalog(string language)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(GuiRoot(), "Assets", "i18n", language + ".json")));
        return doc.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!, StringComparer.Ordinal);
    }

    private static string[] Placeholders(string text) => Regex.Matches(text, @"[{][0-9]+(?:,[^}:]+)?(?::[^}]*)?[}]")
        .Select(m => m.Value).Order(StringComparer.Ordinal).ToArray();

    [Fact]
    public void Both_catalogs_have_unique_nonempty_keys_and_identical_numbered_formats()
    {
        var zh = Catalog("zh-CN");
        var en = Catalog("en");
        Assert.NotEmpty(zh);
        Assert.Equal(zh.Keys.Order(StringComparer.Ordinal), en.Keys.Order(StringComparer.Ordinal));
        foreach (var key in zh.Keys)
        {
            Assert.False(string.IsNullOrWhiteSpace(key));
            var expected = Placeholders(key);
            foreach (string value in new[] { zh[key], en[key] })
            {
                Assert.False(string.IsNullOrWhiteSpace(value), key);
                Assert.True(expected.SequenceEqual(Placeholders(value)), key);
                if (expected.Length > 0) CompositeFormat.Parse(value);
            }
        }
    }

    [Fact]
    public void Workbench_markup_literals_and_formatted_readouts_are_in_both_catalogs()
    {
        var zh = Catalog("zh-CN");
        var en = Catalog("en");
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (string folder in new[] { "Views", "ViewModels", "Models", "Controls", "Services", "Styles" })
        foreach (string file in Directory.EnumerateFiles(Path.Combine(GuiRoot(), folder), "*", SearchOption.AllDirectories))
        {
            if (Path.GetExtension(file) is not (".axaml" or ".cs")) continue;
            string source = File.ReadAllText(file);
            foreach (Match match in Regex.Matches(source, @"[{]i18n:T '([^']+)'[}]"))
                keys.Add(System.Net.WebUtility.HtmlDecode(match.Groups[1].Value));
            foreach (Match match in Regex.Matches(source, @"Loc[.]T[(][""]([^""]+)[""][)]"))
                keys.Add(Regex.Unescape(match.Groups[1].Value));
            foreach (Match match in Regex.Matches(source, @"Loc[.]F[(][$][""]([^""]+)[""][)]"))
            {
                int index = 0;
                var format = Regex.Replace(match.Groups[1].Value, @"[{]([^{}:,]+)([^{}]*)[}]",
                    hole => "{" + index++ + hole.Groups[2].Value + "}");
                keys.Add(Regex.Unescape(format));
            }
        }
        Assert.Contains("底片建档", keys);
        Assert.Contains("Cineon · <0 {0:F2}% · >1023 {1:F2}%", keys);
        var missing = keys.Where(k => !zh.ContainsKey(k) || !en.ContainsKey(k)).Order().ToList();
        Assert.True(missing.Count == 0, string.Join(Environment.NewLine, missing));
    }

    [Fact]
    public void Primary_brush_declarations_are_flat_in_both_dictionaries()
    {
        var app = XDocument.Load(Path.Combine(GuiRoot(), "App.axaml"));
        XName key = XName.Get("Key", "http://schemas.microsoft.com/winfx/2006/xaml");
        foreach (string theme in new[] { "Dark", "Light" })
        {
            var resources = app.Descendants().Single(n => n.Name.LocalName == "ResourceDictionary" && (string?)n.Attribute(key) == theme);
            foreach (string name in new[] { "PrimaryBgBrush", "PrimaryHoverBgBrush" })
                Assert.Equal("SolidColorBrush", resources.Elements().Single(n => (string?)n.Attribute(key) == name).Name.LocalName);
        }
    }
}
