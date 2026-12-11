namespace Dsh.Infra.Tests;

public class WebBlockRulesTests
{
    [Fact]
    public void T1073KindWritesProtocolDataWeb()
    {
        Assert.Equal("search", WebBlockRules.DataWeb(WebBlockKind.Search));
        Assert.Equal("fetch", WebBlockRules.DataWeb(WebBlockKind.Fetch));
        Assert.Equal(WebBlockRules.SearchDataWeb, WebBlockRules.ProjectSearch("answer", 1, false).DataWeb);
        Assert.Equal(WebBlockRules.FetchDataWeb, WebBlockRules.ProjectFetch("HTTP", 200, false).DataWeb);
    }

    [Fact]
    public void T1074EmptySearchNeedsNoAnswerAndNoSources()
    {
        Assert.True(WebBlockRules.EmptySearch(null, 0));
        Assert.True(WebBlockRules.EmptySearch(string.Empty, 0));
        Assert.False(WebBlockRules.EmptySearch(" ", 0));
        Assert.False(WebBlockRules.EmptySearch(null, 1));
    }

    [Fact]
    public void T1075AnswerOnlyShowsForNonEmptyText()
    {
        Assert.False(WebBlockRules.HasAnswer(null));
        Assert.False(WebBlockRules.HasAnswer(string.Empty));
        Assert.True(WebBlockRules.HasAnswer(" "));
        Assert.True(WebBlockRules.HasAnswer("answer"));

        Assert.False(WebBlockRules.ProjectSearch(null, 2, false).AnswerVisible);
        Assert.True(WebBlockRules.ProjectSearch(" ", 2, false).AnswerVisible);
    }

    [Fact]
    public void T1076SourceOrdinalIsOneBased()
    {
        Assert.Equal(1, WebBlockRules.SourceOrdinal(0));
        Assert.Equal(10, WebBlockRules.SourceOrdinal(9));
    }

    [Fact]
    public void T1077SnippetAndPublishedNeedNonEmptyText()
    {
        Assert.False(WebBlockRules.SnippetVisible(null));
        Assert.False(WebBlockRules.SnippetVisible(string.Empty));
        Assert.True(WebBlockRules.SnippetVisible("snippet"));
        Assert.False(WebBlockRules.PublishedVisible(null));
        Assert.False(WebBlockRules.PublishedVisible(string.Empty));
        Assert.True(WebBlockRules.PublishedVisible(" "));
    }

    [Fact]
    public void T1078TruncatedMarkerPassesThrough()
    {
        Assert.True(WebBlockRules.TruncatedVisible(true));
        Assert.False(WebBlockRules.TruncatedVisible(false));
        Assert.True(WebBlockRules.ProjectSearch("answer", 1, true).TruncatedVisible);
        Assert.False(WebBlockRules.ProjectFetch("HTTP", 200, false).TruncatedVisible);
        Assert.True(WebBlockRules.ProjectFetch("HTTP", 404, true).TruncatedVisible);
    }

    [Fact]
    public void T1079FetchStatusTextJoinsLabelAndCode()
    {
        Assert.Equal("HTTP 200", WebBlockRules.StatusText("HTTP", 200));
        Assert.Equal("HTTP 404", WebBlockRules.StatusText("HTTP", 404));
        Assert.Equal("HTTP 200", WebBlockRules.ProjectFetch("HTTP", 200, false).StatusText);
        Assert.Equal("HTTP 404", WebBlockRules.ProjectFetch("HTTP", 404, true).StatusText);
    }

    [Fact]
    public void T1080SearchProjectionSeparatesEmptyAndVisibleFlags()
    {
        var empty = WebBlockRules.ProjectSearch(null, 0, false);
        Assert.True(empty.Empty);
        Assert.False(empty.AnswerVisible);
        Assert.False(empty.SourcesVisible);
        Assert.False(empty.TruncatedVisible);

        var filled = WebBlockRules.ProjectSearch("answer", 3, true);
        Assert.False(filled.Empty);
        Assert.True(filled.AnswerVisible);
        Assert.True(filled.SourcesVisible);
        Assert.True(filled.TruncatedVisible);
    }
}
