namespace Dsh.Infra.Tests;

public sealed class WebFetchPolicyRulesTests
{
    [Fact]
    public void T641UrlOnlyAllowsHttpHttpsWithoutCredentials()
    {
        Assert.Equal("https://example.test/a", WebFetchPolicyRules.ParseFetchUrl("https://example.test/a").ToString());
        Assert.Equal("WEB_INVALID_URL", Assert.Throws<WebPolicyException>(
            () => WebFetchPolicyRules.ParseFetchUrl("ftp://example.test")).Code);
        Assert.Equal("WEB_INVALID_URL", Assert.Throws<WebPolicyException>(
            () => WebFetchPolicyRules.ParseFetchUrl("not a url")).Code);
        Assert.Equal("WEB_BLOCKED_URL", Assert.Throws<WebPolicyException>(
            () => WebFetchPolicyRules.ParseFetchUrl("https://u:p@example.test")).Code);
    }

    [Fact]
    public void T642LengthAndSameOriginAreEnforced()
    {
        var tooLong = Assert.Throws<WebPolicyException>(
            () => WebFetchPolicyRules.ValidateFetchUrl(new string('a', WebFetchPolicyRules.MaxUrlLength + 1)));
        Assert.Equal("WEB_INVALID_URL", tooLong.Code);
        Assert.Contains("exceeds the maximum length", tooLong.Message, StringComparison.Ordinal);

        var a = WebFetchPolicyRules.ParseFetchUrl("https://example.test/a");
        var same = WebFetchPolicyRules.ParseFetchUrl("https://EXAMPLE.test:443/b");
        var cross = WebFetchPolicyRules.ParseFetchUrl("http://example.test/a");
        Assert.True(WebFetchPolicyRules.IsSameOrigin(a, same));
        Assert.False(WebFetchPolicyRules.IsSameOrigin(a, cross));
    }

    [Fact]
    public void T643ContentTypeClassifiesHtmlAndStructuredText()
    {
        Assert.Equal("html", WebFetchPolicyRules.ClassifyContentType("Text/HTML; charset=UTF-8"));
        Assert.Equal("html", WebFetchPolicyRules.ClassifyContentType("application/xhtml+xml"));
        Assert.Equal("text", WebFetchPolicyRules.ClassifyContentType("text/plain"));
        Assert.Equal("text", WebFetchPolicyRules.ClassifyContentType("application/problem+json"));
        Assert.Null(WebFetchPolicyRules.ClassifyContentType("application/octet-stream"));
        Assert.Null(WebFetchPolicyRules.ClassifyContentType(null));
    }

    [Fact]
    public void T644CharsetIsLowerCasedAndQuoted()
    {
        Assert.Equal("utf-8", WebFetchPolicyRules.ParseCharset("text/html; charset=\"UTF-8\""));
        Assert.Equal("iso-8859-1", WebFetchPolicyRules.ParseCharset("text/plain; foo=bar; Charset=ISO-8859-1"));
        Assert.Null(WebFetchPolicyRules.ParseCharset("text/plain"));
        Assert.Null(WebFetchPolicyRules.ParseCharset(null));
    }
}
