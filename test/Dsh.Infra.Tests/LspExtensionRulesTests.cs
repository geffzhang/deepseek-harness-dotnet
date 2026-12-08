namespace Dsh.Infra.Tests;

public sealed class LspExtensionRulesTests
{
    [Fact]
    public void T685FinalExtensionAndProviderBrand()
    {
        Assert.Equal(".ts", LspExtensionRules.FinalExtension("src/Foo.TS"));
        Assert.Equal(".ts", LspExtensionRules.FinalExtension("a/b/foo.d.ts"));
        Assert.Equal(".cs", LspExtensionRules.FinalExtension("C:\\proj\\Main.CS"));
        Assert.Equal(string.Empty, LspExtensionRules.FinalExtension("Makefile"));
        Assert.Equal(string.Empty, LspExtensionRules.FinalExtension(".bashrc"));
        Assert.Equal(string.Empty, LspExtensionRules.FinalExtension("dir.d/file"));
        Assert.Equal("ts", LspExtensionRules.ProviderId("ts"));
    }

    [Fact]
    public void T686NormalizesExtensionsAndRejectsMalformedOnes()
    {
        Assert.Equal(".ts", LspExtensionRules.NormalizeExtension("TS"));
        Assert.Equal(".ts", LspExtensionRules.NormalizeExtension(".Ts"));
        Assert.True(LspExtensionRules.IsValidExtension(".ts"));
        Assert.True(LspExtensionRules.IsValidExtension(".a"));

        Assert.False(LspExtensionRules.IsValidExtension(""));
        Assert.False(LspExtensionRules.IsValidExtension("."));
        Assert.False(LspExtensionRules.IsValidExtension(".."));
        Assert.False(LspExtensionRules.IsValidExtension("./x"));
        Assert.False(LspExtensionRules.IsValidExtension("a/b"));
        Assert.False(LspExtensionRules.IsValidExtension("a\\b"));
    }

    [Fact]
    public void T687RegistrationNormalizesRoutesAndRejectsEmptyInput()
    {
        var routes = LspExtensionRules.ValidateRegistration(
            "ts",
            [new("TS", "typescript"), new("cs", "csharp")],
            []);

        Assert.Equal([new LspRouteInput(".ts", "typescript"), new LspRouteInput(".cs", "csharp")], routes);

        var blank = Assert.Throws<LspRuleException>(() =>
            LspExtensionRules.ValidateRegistration("  ", [new("ts", "typescript")], []));
        Assert.Equal("LSP_INVALID_PROVIDER", blank.Code);

        var empty = Assert.Throws<LspRuleException>(() =>
            LspExtensionRules.ValidateRegistration("ts", [], []));
        Assert.Contains("registers no file extensions", empty.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void T688RegistrationRejectsInvalidEmptyDuplicateAndConflictingRoutes()
    {
        var invalid = Assert.Throws<LspRuleException>(() =>
            LspExtensionRules.ValidateRegistration("ts", [new("a/b", "typescript")], []));
        Assert.Equal("LSP_INVALID_PROVIDER", invalid.Code);
        Assert.Contains("invalid extension \"a/b\"", invalid.Message, StringComparison.Ordinal);

        var emptyLanguage = Assert.Throws<LspRuleException>(() =>
            LspExtensionRules.ValidateRegistration("ts", [new("ts", "  ")], []));
        Assert.Contains("extension \".ts\" to an empty language id", emptyLanguage.Message, StringComparison.Ordinal);

        var duplicate = Assert.Throws<LspRuleException>(() =>
            LspExtensionRules.ValidateRegistration("ts", [new(".TS", "a"), new("ts", "b")], []));
        Assert.Contains("extension \".ts\" more than once", duplicate.Message, StringComparison.Ordinal);

        var conflict = Assert.Throws<LspRuleException>(() =>
            LspExtensionRules.ValidateRegistration("other", [new("ts", "typescript")], [".ts"]));
        Assert.Equal("LSP_CONFLICT", conflict.Code);
        Assert.Contains("already handled by another LSP provider", conflict.Message, StringComparison.Ordinal);
    }
}
