namespace Dsh.Infra.Tests;

public class GrammarHintsTests
{
    [Fact]
    public void T822JsFamilyUsesTheTypeScriptGrammar()
    {
        foreach (var hint in new[] { "javascript", "js", "jsx", "typescript", "ts", "tsx" })
        {
            Assert.Equal("typescript", GrammarHints.GrammarForHint(hint));
        }
        Assert.True(GrammarHints.SupportsHighlighting("JS"));
    }

    [Fact]
    public void T823EveryRegisteredSuffixResolvesThroughBothProjections()
    {
        foreach (var extension in CodeLanguage.CodeHighlightExtensions)
        {
            var path = $"file.{extension}";
            var readHint = CodeLanguage.ReadLangHintForPath(path);
            var canonical = CodeLanguage.LanguageForPath(path);
            Assert.NotNull(readHint);
            Assert.NotNull(canonical);
            Assert.Equal(
                GrammarHints.GrammarForHint(canonical),
                GrammarHints.GrammarForHint(readHint));
            Assert.True(GrammarHints.SupportsHighlighting(readHint));
        }
    }

    [Fact]
    public void T824PinsTheNonObviousAliases()
    {
        Assert.Equal("verilog", GrammarHints.GrammarForHint("v"));
        Assert.Equal("system-verilog", GrammarHints.GrammarForHint("systemverilog"));
        Assert.Equal("system-verilog", GrammarHints.GrammarForHint("sv"));
        Assert.Equal("system-verilog", GrammarHints.GrammarForHint("svh"));
        Assert.Equal("proto", GrammarHints.GrammarForHint("protobuf"));
        Assert.Equal("vb", GrammarHints.GrammarForHint("vbnet"));
        Assert.Equal("ini", GrammarHints.GrammarForHint("properties"));
    }

    [Fact]
    public void T825FoldsCaseAndRejectsUnknownHints()
    {
        Assert.Equal("yaml", GrammarHints.GrammarForHint("YAML"));
        Assert.Equal("csharp", GrammarHints.GrammarForHint("CS"));
        Assert.Null(GrammarHints.GrammarForHint(null));
        Assert.Null(GrammarHints.GrammarForHint(""));
        Assert.Null(GrammarHints.GrammarForHint("unknown"));
        Assert.Null(GrammarHints.GrammarForHint("constructor"));
        Assert.False(GrammarHints.SupportsHighlighting("unknown"));
    }
}
