namespace Dsh.Infra.Tests;

public sealed class SessionQueryRulesTests
{
    [Fact]
    public void T569PortableAndPredicateBudgetsFailLoud()
    {
        SessionQueryRules.AssertPortableBindingCount(SessionQueryRules.PortableVariableLimit);
        SessionQueryRules.AssertFts5OuterPredicateCount(SessionQueryRules.OuterPredicateLimit);

        Assert.Equal("SESSION_QUERY_INVALID_FILTER",
            Assert.Throws<SessionQueryException>(() => SessionQueryRules.AssertPortableBindingCount(32_767)).Code);
        Assert.Equal("SESSION_QUERY_INVALID_FILTER",
            Assert.Throws<SessionQueryException>(() => SessionQueryRules.AssertFts5OuterPredicateCount(15)).Code);
    }

    [Fact]
    public void T570FtsQueryIsQuotedAndMarkersAreSanitized()
    {
        Assert.Equal("\"a \"\"b\"\" c\"", SessionQueryRules.QuoteFtsData("a \"b\" c"));
        Assert.Equal("\uFFFDok\uFFFD\uFFFD",
            SessionQueryRules.SanitizeFtsText("\0ok" + SessionQueryRules.HighlightStart + SessionQueryRules.HighlightEnd));
    }

    [Fact]
    public void T571SnippetCollapsesMarkersAndWhitespace()
    {
        const string marked = "alpha   beta \uFDD0gamma\uFDD1  delta";
        Assert.Equal("alpha beta gamma delta", SessionQueryRules.MakeSnippet(marked, 100));
        Assert.Equal("alpha beta gamma delta", SessionQueryRules.MakeSnippet(marked, 22));
        Assert.Equal("…", SessionQueryRules.MakeSnippet(marked, 1));
    }

    [Fact]
    public void T572SnippetWindowFocusesOnTheMatchAndStaysBounded()
    {
        const string marked = "alpha beta \uFDD0gamma\uFDD1 delta";
        var snippet = SessionQueryRules.MakeSnippet(marked, 12);
        Assert.Equal("…eta gamma …", snippet);
        Assert.Equal(12, snippet.Length);
    }
}
