namespace Dsh.Infra.Tests;

public sealed class FetchPolicyRulesTests
{
    [Fact]
    public void T565UrlPolicyRejectsBadSchemeCredentialsAndOverlongInput()
    {
        Assert.Equal("https://example.test/a", FetchPolicyRules.ParseFetchUrl("https://example.test/a").AbsoluteUri);

        var badScheme = Assert.Throws<FetchPolicyException>(() => FetchPolicyRules.ParseFetchUrl("ftp://example.test/a"));
        Assert.Equal("WEB_INVALID_URL", badScheme.Code);
        var credentials = Assert.Throws<FetchPolicyException>(() => FetchPolicyRules.ParseFetchUrl("https://u:p@example.test/"));
        Assert.Equal("WEB_BLOCKED_URL", credentials.Code);
        Assert.Equal("WEB_INVALID_URL", Assert.Throws<FetchPolicyException>(() => FetchPolicyRules.ParseFetchUrl("not a url")).Code);

        const string prefix = "https://example.test/";
        var exact = prefix + new string('a', 2048 - prefix.Length);
        Assert.Equal(2048, exact.Length);
        Assert.Equal(exact, FetchPolicyRules.ValidateFetchUrl(exact).AbsoluteUri);

        var tooLong = prefix + new string('a', 2049 - prefix.Length);
        Assert.Equal("WEB_INVALID_URL", Assert.Throws<FetchPolicyException>(() => FetchPolicyRules.ValidateFetchUrl(tooLong)).Code);
    }

    [Fact]
    public void T566SameOriginComparesSchemeHostAndEffectivePort()
    {
        var baseUrl = new Uri("https://example.test:443/a");
        Assert.True(FetchPolicyRules.IsSameOrigin(baseUrl, new Uri("https://example.test/b")));
        Assert.False(FetchPolicyRules.IsSameOrigin(baseUrl, new Uri("http://example.test/b")));
        Assert.False(FetchPolicyRules.IsSameOrigin(baseUrl, new Uri("https://other.test/b")));
        Assert.False(FetchPolicyRules.IsSameOrigin(baseUrl, new Uri("https://example.test:8443/b")));
    }

    [Fact]
    public void T567ContentTypeMapsHtmlTextAndUnsupported()
    {
        Assert.Equal("html", FetchPolicyRules.ClassifyContentType("Text/HTML; charset=UTF-8"));
        Assert.Equal("html", FetchPolicyRules.ClassifyContentType("application/xhtml+xml"));
        Assert.Equal("text", FetchPolicyRules.ClassifyContentType("text/plain"));
        Assert.Equal("text", FetchPolicyRules.ClassifyContentType("application/json"));
        Assert.Equal("text", FetchPolicyRules.ClassifyContentType("application/ld+json"));
        Assert.Equal("text", FetchPolicyRules.ClassifyContentType("application/atom+xml"));
        Assert.Null(FetchPolicyRules.ClassifyContentType("image/png"));
        Assert.Null(FetchPolicyRules.ClassifyContentType(null));
    }

    [Fact]
    public void T568CharsetIsLowercasedAndUnquoted()
    {
        Assert.Null(FetchPolicyRules.ParseCharset(null));
        Assert.Null(FetchPolicyRules.ParseCharset("text/plain"));
        Assert.Equal("utf-8", FetchPolicyRules.ParseCharset("text/plain; charset=\"UTF-8\""));
        Assert.Equal("iso-8859-1", FetchPolicyRules.ParseCharset("text/plain; charset=ISO-8859-1; boundary=x"));
    }
}
