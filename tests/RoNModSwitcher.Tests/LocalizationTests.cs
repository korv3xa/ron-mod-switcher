using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using RoNModSwitcher.App.Bridge;
using RoNModSwitcher.Core.Services;

namespace RoNModSwitcher.Tests;

public sealed class LocalizationTests
{
    private static readonly string[] ExpectedLanguages =
    [
        "en", "tr", "de", "fr", "es", "it", "pt", "pl", "ru", "zh", "ja", "ko"
    ];

    private static readonly Regex PlaceholderRegex = new(@"\{[A-Za-z0-9_]+\}", RegexOptions.Compiled);

    private static Dictionary<string, string> LoadEmbeddedLocale(string lang)
    {
        var asm = typeof(AppBridge).Assembly;
        var resourceName = $"RoNModSwitcher.App.wwwroot.locales.{lang}.json";
        using var stream = asm.GetManifestResourceStream(resourceName);
        Assert.NotNull(stream);
        var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(stream!);
        Assert.NotNull(dict);
        return dict!;
    }

    [Fact]
    public void AllTwelveEmbeddedLocaleFiles_AreValidJson_Complete_AndHaveMatchingPlaceholders()
    {
        var enDict = LoadEmbeddedLocale("en");
        Assert.True(enDict.Count >= 250);

        foreach (var lang in ExpectedLanguages)
        {
            var dict = LoadEmbeddedLocale(lang);

            foreach (var (key, enVal) in enDict)
            {
                Assert.True(dict.TryGetValue(key, out var val), $"Locale '{lang}.json' is missing key '{key}'.");
                Assert.False(string.IsNullOrWhiteSpace(val), $"Locale '{lang}.json' has empty value for key '{key}'.");

                var enPlaceholders = PlaceholderRegex.Matches(enVal).Select(m => m.Value).OrderBy(x => x).ToArray();
                var locPlaceholders = PlaceholderRegex.Matches(val!).Select(m => m.Value).OrderBy(x => x).ToArray();
                Assert.Equal(enPlaceholders, locPlaceholders);
            }
        }
    }

    [Theory]
    [InlineData("auto", "tr-TR", "tr")]
    [InlineData("auto", "de-DE", "de")]
    [InlineData("auto", "zh-CN", "zh")]
    [InlineData("auto", "pt-BR", "pt")]
    [InlineData("auto", "ja-JP", "ja")]
    [InlineData("auto", "ko-KR", "ko")]
    [InlineData("auto", "sv-SE", "en")]
    [InlineData("pl", "en-US", "pl")]
    [InlineData("ru", "en-US", "ru")]
    public void ResolveLanguage_HandlesAutoAndExplicitLocalesCorrectly(string configured, string cultureName, string expected)
    {
        var culture = CultureInfo.GetCultureInfo(cultureName);
        var resolved = AppController.ResolveLanguage(configured, culture);
        Assert.Equal(expected, resolved);
    }
}
