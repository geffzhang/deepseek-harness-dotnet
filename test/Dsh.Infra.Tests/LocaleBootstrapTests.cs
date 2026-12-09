namespace Dsh.Infra.Tests;

using System.Text.Json.Nodes;

public sealed class LocaleBootstrapTests
{
    [Fact]
    public void T777ParsesNativeLanguagesAndPreference()
    {
        var value = LocaleBootstrapRules.Parse(J("""
            { "languages": ["en-US", "zh-Hant"], "preference": null }
            """));
        Assert.Equal(new[] { "en-US", "zh-Hant" }, value.Languages);
        Assert.Null(value.Preference);

        var stored = LocaleBootstrapRules.Parse(J("""
            { "languages": [], "preference": "zh" }
            """));
        Assert.Empty(stored.Languages);
        Assert.Equal("zh", stored.Preference);
    }

    [Fact]
    public void T778RejectsMalformedNativeInitialization()
    {
        string[] invalid =
        [
            "null",
            "{}",
            """{ "languages": "en", "preference": null }""",
            """{ "languages": [42], "preference": null }""",
            """{ "languages": [], "preference": 42 }""",
            """{ "languages": [] }""",
        ];
        foreach (var raw in invalid)
        {
            var error = Assert.Throws<InvalidDataException>(() => LocaleBootstrapRules.Parse(J(raw)));
            Assert.Equal("locale: invalid native initialization data", error.Message);
        }
    }

    [Fact]
    public void T779ValidatesBcp47StyleIds()
    {
        Assert.True(LocaleBootstrapRules.IsValidId("zh"));
        Assert.True(LocaleBootstrapRules.IsValidId("zh-Hant"));
        Assert.True(LocaleBootstrapRules.IsValidId("en-US-x-private"));
        Assert.True(LocaleBootstrapRules.IsValidId("aa-1"));
        Assert.False(LocaleBootstrapRules.IsValidId(""));
        Assert.False(LocaleBootstrapRules.IsValidId("a"));
        Assert.False(LocaleBootstrapRules.IsValidId("en_"));
        Assert.False(LocaleBootstrapRules.IsValidId("en-"));
    }

    [Fact]
    public void T780SelectsExactRegionBeforePrimaryAndFallsBackToEnglish()
    {
        string[] locales = ["zh", "en", "zh-Hant"];
        Assert.Equal("zh-Hant", LocaleBootstrapRules.ResolveInitial(locales, ["ZH-hant", "zh"]));
        Assert.Equal("zh", LocaleBootstrapRules.ResolveInitial(locales, ["zh-CN", "en-US"]));
        Assert.Equal("en", LocaleBootstrapRules.ResolveInitial(locales, ["fr-FR"]));
        Assert.Equal("en", LocaleBootstrapRules.ResolveInitial(locales, null));
    }

    private static JsonNode J(string raw) => JsonNode.Parse(raw)!;
}
