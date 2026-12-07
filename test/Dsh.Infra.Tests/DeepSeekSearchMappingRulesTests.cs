namespace Dsh.Infra.Tests;

public sealed class DeepSeekSearchMappingRulesTests
{
    private static DeepSeekContentBlock Text(params DeepSeekCitation[] citations) =>
        new("text", Citations: citations);

    private static DeepSeekContentBlock Results(params DeepSeekSearchItem[] items) =>
        new("web_search_tool_result", Content: items);

    [Fact]
    public void T637CitationSnippetsKeepFirstOccurrenceFromTextBlocks()
    {
        var blocks = new[]
        {
            Text(new DeepSeekCitation("https://a.test", "first"), new DeepSeekCitation("", "ignored")),
            new DeepSeekContentBlock("web_search_tool_result",
                Citations: [new DeepSeekCitation("https://a.test", "second")]),
            Text(new DeepSeekCitation("https://a.test", "third"), new DeepSeekCitation("https://b.test", "  ")),
        };
        var snippets = DeepSeekSearchMappingRules.CitationSnippets(blocks);
        Assert.Equal("first", snippets["https://a.test"]);
        Assert.Equal("  ", snippets["https://b.test"]);
        Assert.Equal(2, snippets.Count);
    }

    [Fact]
    public void T638ResponseJoinsSnippetsAndDedupesByUrl()
    {
        var response = new DeepSeekAnthropicResponse([
            Text(new DeepSeekCitation("https://a.test", "salient")),
            Results(
                new DeepSeekSearchItem("web_search_result", "https://a.test", "A", "2026-01-01"),
                new DeepSeekSearchItem("web_search_result", "https://a.test", "A again")),
        ]);
        var result = DeepSeekSearchMappingRules.MapAnthropicResponse(response);
        Assert.False(result.Truncated);
        Assert.Equal(new WebSearchSource("https://a.test", "A", "salient", "2026-01-01"),
            Assert.Single(result.Sources));
    }

    [Fact]
    public void T639ResponseWithoutResultBlockIsRejected()
    {
        Assert.Throws<ArgumentException>(() => DeepSeekSearchMappingRules.MapAnthropicResponse(
            new DeepSeekAnthropicResponse([Text(new DeepSeekCitation("https://a.test", "x"))])));
        Assert.Throws<ArgumentException>(() => DeepSeekSearchMappingRules.MapAnthropicResponse(
            new DeepSeekAnthropicResponse()));
    }

    [Fact]
    public void T640NonResultItemsAndEmptyOptionalFieldsAreSkipped()
    {
        var result = DeepSeekSearchMappingRules.MapAnthropicResponse(new DeepSeekAnthropicResponse([
            Results(
                new DeepSeekSearchItem("other", "https://skip.test"),
                new DeepSeekSearchItem("web_search_result", "", "empty"),
                new DeepSeekSearchItem("web_search_result", "https://a.test", "", "  ")),
        ]));
        var source = Assert.Single(result.Sources);
        Assert.Null(source.Title);
        Assert.Equal("  ", source.PublishedAt);
        Assert.Null(source.Snippet);
    }
}
