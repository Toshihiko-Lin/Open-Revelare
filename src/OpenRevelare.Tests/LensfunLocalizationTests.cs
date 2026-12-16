using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia.Platform;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class LensfunLocalizationTests
{
    [Fact]
    public void English_covers_the_Chinese_table_and_preserves_lensfun_format_arguments()
    {
        Dictionary<string, string> Read(string language)
        {
            var loader = new StandardAssetLoader(typeof(OpenRevelare.Gui.Views.ImportDialog).Assembly);
            using var stream = loader.Open(new Uri($"avares://OpenRevelare/Assets/i18n/{language}.json"));
            return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!;
        }
        var english = Read("en");
        var chinese = Read("zh-CN");
        // Chinese is the source language. C# strings can use it directly when there
        // is no override in zh-CN.json, but every bundled Chinese key needs English.
        Assert.Subset(english.Keys.ToHashSet(StringComparer.Ordinal), chinese.Keys.ToHashSet(StringComparer.Ordinal));
        foreach (var key in english.Keys.Where(k => k.Contains("Lensfun") || k.Contains("首张") || k.Contains("暗角")))
        {
            Assert.False(string.IsNullOrWhiteSpace(english[key]));
            Assert.Equal(key, chinese[key]);
            string[] Arguments(string text) => Regex.Matches(text, @"\{\d+(?:[^{}]*)\}")
                .Select(m => m.Value).Order().ToArray();
            Assert.Equal(Arguments(key), Arguments(english[key]));
        }
    }
}
