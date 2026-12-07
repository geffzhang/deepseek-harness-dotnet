namespace Dsh.Infra.Tests;

public sealed class ExaSearchMappingRulesTests
{
    [Fact]
    public void T633MapsFullResultWithFirstNonBlankHighlight()
    {
        var source = ExaSearchMappingRules.MapResult(new ExaResult(
            "https://a.test", "A", "2026-01-01", ["  ", "salient sentence", "second"]));
        Assert.Equal(new WebSearchSource("https://a.test", "A", "salient sentence", "2026-01-01"), source);
    }

    [Fact]
    public void T634DropsResultsWithoutUsableHighlight()
    {
        Assert.Null(ExaSearchMappingRules.MapResult(new ExaResult("https://a.test", Highlights: [])));
        Assert.Null(ExaSearchMappingRules.MapResult(new ExaResult("https://a.test")));
        Assert.Null(ExaSearchMappingRules.MapResult(new ExaResult("https://a.test", Highlights: ["  "])));
    }

    [Fact]
    public void T635OmitsEmptyOptionalFieldsAndFiltersResponse()
    {
        var source = ExaSearchMappingRules.MapResult(new ExaResult(
            "https://a.test", "", "", ["hi"]))!;
        Assert.Null(source.Title);
        Assert.Null(source.PublishedAt);

        var result = ExaSearchMappingRules.MapResponse([
            new ExaResult("https://a.test", Highlights: ["one"]),
            new ExaResult("https://b.test"),
        ]);
        Assert.False(result.Truncated);
        Assert.Equal("https://a.test", Assert.Single(result.Sources).Url);
    }

    [Fact]
    public void T636AvailabilityRequiresKeyUrlAndPositiveIntegers()
    {
        Assert.True(ExaSearchMappingRules.IsAvailable("key", "https://api.exa.ai", 1));
        Assert.False(ExaSearchMappingRules.IsAvailable("", "https://api.exa.ai", 1));
        Assert.False(ExaSearchMappingRules.IsAvailable("key", "not a url", 1));
        Assert.False(ExaSearchMappingRules.IsAvailable("key", "https://api.exa.ai", 0));
        Assert.False(ExaSearchMappingRules.IsAvailable("key", "https://api.exa.ai", 1, -1));
    }
}
