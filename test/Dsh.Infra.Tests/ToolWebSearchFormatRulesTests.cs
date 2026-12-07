namespace Dsh.Infra.Tests;

public sealed class ToolWebSearchFormatRulesTests
{
    [Fact]
    public void T649SearchArgsAreBoundedNonEmptyAndDeduped()
    {
        Assert.Equal(["a", "b"], ToolWebSearchFormatRules.ParseSearchArgs(["a", "b", "a"], 4));
        Assert.Throws<ArgumentException>(() => ToolWebSearchFormatRules.ParseSearchArgs([], 4));
        Assert.Throws<ArgumentException>(() => ToolWebSearchFormatRules.ParseSearchArgs(["a"], 0));
        Assert.Throws<ArgumentException>(() => ToolWebSearchFormatRules.ParseSearchArgs(["a", "  "], 4));
    }

    [Fact]
    public void T650SourceLabelPrefersTitleThenHostname()
    {
        Assert.Equal("A", ToolWebSearchFormatRules.SourceLabel("https://a.test/x", "A"));
        Assert.Equal("a.test", ToolWebSearchFormatRules.SourceLabel("https://a.test/x", ""));
        Assert.Equal("bad url", ToolWebSearchFormatRules.SourceLabel("bad url", null));
    }

    [Fact]
    public void T651FormatsContentSourcesMetadataAndTruncation()
    {
        var result = new WebSearchResult(
            [new WebSearchSource("https://a.test/x", "A", "snippet", "2026-01-01")],
            true,
            "answer");
        var text = ToolWebSearchFormatRules.FormatSearchOutput(result);
        Assert.StartsWith(ToolWebSearchFormatRules.ExternalWebContentNotice + "\n\nanswer", text, StringComparison.Ordinal);
        Assert.Contains("- [A](https://a.test/x) — snippet (2026-01-01)", text, StringComparison.Ordinal);
        Assert.Contains("(Showing the first 1 sources. Refine the query for more.)", text, StringComparison.Ordinal);
        Assert.EndsWith("Cite the relevant URLs above as markdown links in your answer.", text, StringComparison.Ordinal);
    }

    [Fact]
    public void T652NoResultsNoticeIsOmittedWhenContentExists()
    {
        var empty = ToolWebSearchFormatRules.FormatSearchOutput(new WebSearchResult([], false));
        Assert.Contains("No results found.", empty, StringComparison.Ordinal);

        var contentOnly = ToolWebSearchFormatRules.FormatSearchOutput(
            new WebSearchResult([], false, "answer"));
        Assert.DoesNotContain("No results found.", contentOnly, StringComparison.Ordinal);
        Assert.Contains("answer", contentOnly, StringComparison.Ordinal);
    }
}
