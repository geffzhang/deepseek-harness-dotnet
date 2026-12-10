namespace Dsh.Infra.Tests;

public class WebLinkRulesTests
{
    [Fact]
    public void T894OnlyHttpAndHttpsProduceHref()
    {
        Assert.Equal("https://example.com/a", WebLinkRules.SafeHref("https://example.com/a"));
        Assert.Equal("http://plain.example.org/b", WebLinkRules.SafeHref("http://plain.example.org/b"));
        Assert.Null(WebLinkRules.SafeHref("javascript:alert(1)"));
        Assert.Null(WebLinkRules.SafeHref("file:///etc/passwd"));
        Assert.Null(WebLinkRules.SafeHref("mailto:dev@example.com"));
        Assert.Null(WebLinkRules.SafeHref("not a url"));
    }

    [Fact]
    public void T895TitleWinsWhenPresentAndNonEmpty()
    {
        Assert.Equal("Titled", WebLinkRules.LinkLabel("https://example.com/a", "Titled"));
        Assert.Equal("example.com", WebLinkRules.LinkLabel("https://example.com/a", ""));
        Assert.Equal("example.com", WebLinkRules.LinkLabel("https://example.com/a", null));
    }

    [Fact]
    public void T896HostnameLabelsHttpSourcesAndLowercases()
    {
        Assert.Equal("plain.example.org", WebLinkRules.LinkLabel("https://plain.example.org/b", null));
        Assert.Equal("example.com", WebLinkRules.LinkLabel("https://EXAMPLE.COM:8443/path", null));
    }

    [Fact]
    public void T897RawUrlFallsBackWhenHostnameIsEmptyOrParseFails()
    {
        // 这些协议在 JS URL 里 hostname 为空，即使 .NET Uri 对 mailto 解析出 host 也不采用。
        Assert.Equal("file:///etc/passwd", WebLinkRules.LinkLabel("file:///etc/passwd", null));
        Assert.Equal("javascript:alert(1)", WebLinkRules.LinkLabel("javascript:alert(1)", null));
        Assert.Equal("mailto:dev@example.com", WebLinkRules.LinkLabel("mailto:dev@example.com", null));
        Assert.Equal("data:image/png;base64,AAAA", WebLinkRules.LinkLabel("data:image/png;base64,AAAA", null));
        Assert.Equal("not a url", WebLinkRules.LinkLabel("not a url", null));
    }
}
