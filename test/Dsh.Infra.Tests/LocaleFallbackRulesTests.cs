namespace Dsh.Infra.Tests;

public sealed class LocaleFallbackRulesTests
{
    [Fact]
    public void T781ExpandsFallbackChainsAndAlwaysEndsAtEnglish()
    {
        var builtIns = LocaleFallbackRules.BuiltIns();
        Assert.Equal(new[] { "zh", "en" }, LocaleFallbackRules.Chain(builtIns, "zh"));
        Assert.Equal(new[] { "en" }, LocaleFallbackRules.Chain(builtIns, "en"));

        var withJapanese = new Dictionary<string, LocaleDefinition>(builtIns, StringComparer.OrdinalIgnoreCase)
        {
            ["ja"] = new("ja", "日本語", "zh"),
        };
        Assert.Equal(new[] { "ja", "zh", "en" }, LocaleFallbackRules.Chain(withJapanese, "ja"));

        var terminal = new Dictionary<string, LocaleDefinition>(StringComparer.OrdinalIgnoreCase)
        {
            ["xx"] = new("xx", "X", null),
        };
        Assert.Equal(new[] { "xx", "en" }, LocaleFallbackRules.Chain(terminal, "xx"));
    }

    [Fact]
    public void T782ResolvesTextWithStrongestChainEntryAndKeepsEmptyTranslation()
    {
        var catalog = LocaleFallbackRules.BuiltIns();
        var dictionaries = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal)
        {
            ["common"] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["en:cancel"] = "Cancel",
                ["zh:cancel"] = "",
            },
        };
        Assert.Equal("", LocaleFallbackRules.ResolveText(catalog, dictionaries, "zh", "common", "cancel", "key"));
        Assert.Equal("Cancel", LocaleFallbackRules.ResolveText(catalog, dictionaries, "en", "common", "cancel", "key"));
        Assert.Equal("key", LocaleFallbackRules.ResolveText(catalog, dictionaries, "zh", "common", "missing", "key"));
    }

    [Fact]
    public void T783ValidatesLanguagePackAdditions()
    {
        var builtIns = LocaleFallbackRules.BuiltIns();
        var accepted = LocaleFallbackRules.ValidateAddition(builtIns, new LocaleDefinition("ja", "日本語", "zh"));
        Assert.Equal("ja", accepted.Id);
        Assert.Equal("zh", accepted.Fallback);

        Assert.Throws<InvalidDataException>(() => LocaleFallbackRules.ValidateAddition(
            builtIns, new LocaleDefinition("a", "A", "en")));
        Assert.Throws<InvalidDataException>(() => LocaleFallbackRules.ValidateAddition(
            builtIns, new LocaleDefinition("ja", "  ", "en")));
        var unknownFallback = Assert.Throws<InvalidDataException>(() => LocaleFallbackRules.ValidateAddition(
            builtIns, new LocaleDefinition("ja", "日本語", "fr")));
        Assert.Equal("locale fallback \"fr\" is not registered", unknownFallback.Message);
        Assert.Throws<InvalidDataException>(() => LocaleFallbackRules.ValidateAddition(
            builtIns, new LocaleDefinition("ZH", "中文", "en")));

        var cycle = new Dictionary<string, LocaleDefinition>(builtIns, StringComparer.OrdinalIgnoreCase)
        {
            ["ja"] = new("ja", "日本語", "ko"),
            ["ko"] = new("ko", "한국어", "ja"),
        };
        Assert.Throws<InvalidDataException>(() => LocaleFallbackRules.ValidateAddition(
            cycle, new LocaleDefinition("fr", "Français", "ja")));
    }

    [Fact]
    public void T784AppliesOnlyRegisteredExplicitPreferences()
    {
        var catalog = LocaleFallbackRules.BuiltIns();
        Assert.Equal("zh", LocaleFallbackRules.ResolveActive(catalog, "ZH", "en"));
        Assert.Equal("en", LocaleFallbackRules.ResolveActive(catalog, "ja", "en"));
        Assert.Equal("zh", LocaleFallbackRules.ResolveActive(catalog, null, "zh"));
    }
}
