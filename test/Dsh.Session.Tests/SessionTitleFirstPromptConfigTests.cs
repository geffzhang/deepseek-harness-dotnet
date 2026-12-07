namespace Dsh.Session.Tests;

using System.Text.Json.Nodes;

public sealed class SessionTitleFirstPromptConfigTests
{
    private static JsonObject Config() => new()
    {
        ["targetWords"] = 6,
        ["targetCjkCharacters"] = 12,
        ["maxInputBytes"] = 4096,
        ["maxOutputTokens"] = 64,
        ["timeoutMs"] = 1000,
    };

    private static JsonObject With(JsonObject config, string key, JsonNode? value)
    {
        var clone = (JsonObject)JsonNode.Parse(config.ToJsonString())!;
        clone[key] = value;
        return clone;
    }

    [Fact]
    public void T449TargetWordsMustBeAPositiveInteger()
    {
        var error = Assert.Throws<ArgumentOutOfRangeException>(() =>
            SessionTitleFirstPromptConfigRules.Validate(With(Config(), "targetWords", JsonValue.Create(0))));
        Assert.Contains("targetWords must be a positive integer", error.Message);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            SessionTitleFirstPromptConfigRules.Validate(With(Config(), "targetWords", JsonValue.Create(1.5))));
    }

    [Fact]
    public void T450TargetCjkCharactersMustBeAPositiveInteger()
    {
        var error = Assert.Throws<ArgumentOutOfRangeException>(() =>
            SessionTitleFirstPromptConfigRules.Validate(With(Config(), "targetCjkCharacters", JsonValue.Create(1.5))));
        Assert.Contains("targetCjkCharacters must be a positive integer", error.Message);
    }

    [Fact]
    public void T451UnknownConfigKeysAreRejected()
    {
        var error = Assert.Throws<ArgumentException>(() =>
            SessionTitleFirstPromptConfigRules.Validate(With(Config(), "extra", JsonValue.Create(true))));
        Assert.Contains("unknown config key \"extra\"", error.Message);
    }

    [Fact]
    public void T452ProviderAndModelArePairedAndOptional()
    {
        var error = Assert.Throws<ArgumentException>(() =>
            SessionTitleFirstPromptConfigRules.Validate(With(Config(), "provider", JsonValue.Create("deepseek"))));
        Assert.Contains("provider and model must be supplied together", error.Message);

        var config = Config();
        config["provider"] = "deepseek";
        config["model"] = "deepseek-chat";
        var resolved = SessionTitleFirstPromptConfigRules.Validate(config);
        Assert.Equal("deepseek", resolved.Provider);
        Assert.Equal("deepseek-chat", resolved.Model);
        Assert.Equal(6, resolved.TargetWords);
        Assert.Equal(12, resolved.TargetCjkCharacters);
    }
}
