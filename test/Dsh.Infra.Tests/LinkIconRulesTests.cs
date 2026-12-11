namespace Dsh.Infra.Tests;

public class LinkIconRulesTests
{
    [Theory]
    [InlineData("src/markdown/render.tsx", LinkIconKind.Code)]
    [InlineData("styles/site.scss", LinkIconKind.Code)]
    [InlineData("site/index.html", LinkIconKind.Code)]
    [InlineData("data/export.CSV", LinkIconKind.Document)]
    [InlineData("data/export.tsv", LinkIconKind.Document)]
    [InlineData("shots/hero.png", LinkIconKind.Image)]
    [InlineData("report.xlsm", LinkIconKind.Document)]
    [InlineData("report.xlsb", LinkIconKind.Document)]
    [InlineData("template.xltx", LinkIconKind.Document)]
    [InlineData("sheet.ods", LinkIconKind.Document)]
    [InlineData("template.ots", LinkIconKind.Document)]
    [InlineData("budget.numbers", LinkIconKind.Document)]
    [InlineData("deck.key", LinkIconKind.Document)]
    [InlineData("letter.rtf", LinkIconKind.Document)]
    [InlineData("letter.odt", LinkIconKind.Document)]
    [InlineData("letter.pages", LinkIconKind.Document)]
    [InlineData("report.pdf", LinkIconKind.Document)]
    [InlineData("budget.xlsx", LinkIconKind.Document)]
    [InlineData("deck.pptx", LinkIconKind.Document)]
    [InlineData("notes.md", LinkIconKind.Other)]
    [InlineData("clip.mp4", LinkIconKind.Other)]
    [InlineData("notes.unknownext", LinkIconKind.Other)]
    [InlineData("Makefile", LinkIconKind.Other)]
    [InlineData("README", LinkIconKind.Other)]
    [InlineData("C:\\work\\summary.docx", LinkIconKind.Document)]
    [InlineData("archive.tar/.hidden", LinkIconKind.Other)]
    [InlineData("src/folder", LinkIconKind.Other)]
    [InlineData("Dockerfile", LinkIconKind.Other)]
    public void T1251ClassifyPathFollowsUpstreamCategories(string path, LinkIconKind expected)
    {
        Assert.Equal(expected, LinkIconRules.ClassifyPath(path));
    }

    [Fact]
    public void T1252ClassifyPathNeverInventsUrlOrFolder()
    {
        Assert.Equal(LinkIconKind.Image, LinkIconRules.ClassifyPath("https://example.com/a.png"));
        Assert.Equal(LinkIconKind.Other, LinkIconRules.ClassifyPath("docs/"));
        Assert.Equal(LinkIconKind.Image, LinkIconRules.ClassifyPath("C:\\pics\\hero.PNG"));
    }

    [Fact]
    public void T1253SiteHostsAreCaseInsensitiveAndNeedAbsoluteHttp()
    {
        Assert.Equal(SiteMark.Github, LinkIconRules.SiteOf("https://GitHub.com/org/repo"));
        Assert.Equal(SiteMark.Github, LinkIconRules.SiteOf("http://github.com/org/repo"));
        Assert.Null(LinkIconRules.SiteOf(null));
        Assert.Null(LinkIconRules.SiteOf(string.Empty));
        Assert.Null(LinkIconRules.SiteOf("mailto:owner@example.com"));
        Assert.Null(LinkIconRules.SiteOf("src/index.ts"));
        Assert.Null(LinkIconRules.SiteOf("https:///a"));
        Assert.Null(LinkIconRules.SiteOf("https://example.com/a"));
    }

    [Fact]
    public void T1254AliasesLandOnTheirSiteMark()
    {
        var github = LinkIconRules.SiteOf("https://github.com/org/repo");
        Assert.Equal(github, LinkIconRules.SiteOf("https://gist.github.com/abc"));
        Assert.Equal(github, LinkIconRules.SiteOf("https://org.github.io/repo"));
        Assert.Equal(github, LinkIconRules.SiteOf("https://raw.githubusercontent.com/org/repo/main/a.ts"));

        Assert.Equal(LinkIconRules.SiteOf("https://x.com/x"), LinkIconRules.SiteOf("https://twitter.com/x"));
        Assert.Equal(LinkIconRules.SiteOf("https://telegram.org/x"), LinkIconRules.SiteOf("https://t.me/x"));
        Assert.Equal(LinkIconRules.SiteOf("https://whatsapp.com/x"), LinkIconRules.SiteOf("https://wa.me/1"));
        Assert.Equal(LinkIconRules.SiteOf("https://youtu.be/dQw4w9WgXcQ"), LinkIconRules.SiteOf("https://m.youtube.com/watch?v=1"));
    }

    [Fact]
    public void T1255LongestMatchingSuffixWins()
    {
        Assert.Equal(SiteMark.Wechat, LinkIconRules.SiteOf("https://weixin.qq.com/x"));
        Assert.Equal(SiteMark.Qq, LinkIconRules.SiteOf("https://im.qq.com/x"));
        Assert.Equal(SiteMark.Github, LinkIconRules.SiteOf("https://gist.github.com/abc"));
        Assert.Null(LinkIconRules.SiteOf("https://notgithub.com/a"));
        Assert.Null(LinkIconRules.SiteOf("https://qq.com.evil.test/a"));
    }

    [Fact]
    public void T1256UpstreamSiteCasesResolveToThirtyFourMarks()
    {
        string[] urls =
        [
            "https://github.com/org/repo",
            "https://gist.github.com/abc",
            "https://org.github.io/repo",
            "https://raw.githubusercontent.com/org/repo/main/a.ts",
            "https://gitlab.com/org/repo",
            "https://www.npmjs.com/package/x",
            "https://pypi.org/project/x",
            "https://stackoverflow.com/q/1",
            "https://developer.mozilla.org/en-US/docs/Web",
            "https://en.wikipedia.org/wiki/Harness",
            "https://news.ycombinator.com/item?id=1",
            "https://youtu.be/dQw4w9WgXcQ",
            "https://x.com/x",
            "https://www.bilibili.com/video/BV1",
            "https://zhuanlan.zhihu.com/p/1",
            "https://juejin.cn/post/1",
            "https://blog.csdn.net/post/1",
            "https://www.google.com/search?q=1",
            "https://baike.baidu.com/item/1",
            "https://duckduckgo.com/?q=1",
            "https://www.tiktok.com/@x",
            "https://www.netflix.com/title/1",
            "https://open.spotify.com/track/1",
            "https://www.facebook.com/x",
            "https://www.instagram.com/x",
            "https://www.reddit.com/r/x",
            "https://t.me/x",
            "https://weixin.qq.com/x",
            "https://im.qq.com/x",
            "https://wa.me/1",
            "https://weibo.com/x",
            "https://item.taobao.com/item.htm?id=1",
            "https://www.aliexpress.com/item/1",
            "https://www.ebay.com/itm/1",
            "https://www.quora.com/q/1",
            "https://www.v2ex.com/t/1",
            "https://www.apple.com/mac",
        ];

        Assert.Equal(34, Enum.GetValues<SiteMark>().Length);
        Assert.Equal(37, urls.Length);
        var marks = urls.Select(LinkIconRules.SiteOf).ToArray();
        Assert.All(marks, mark => Assert.NotNull(mark));
        Assert.Equal(34, marks.Distinct().Count());
    }

    [Fact]
    public void T1257RegularProjectionUsesTheSharedInlineSeat()
    {
        Assert.Equal(14, LinkIconRules.DefaultSize);
        Assert.Equal(1d, LinkIconRules.RegularStroke);
        Assert.Equal("0 0 16 16", LinkIconRules.ArtworkViewBox);
        Assert.Equal("-2 -2 28 28", LinkIconRules.SiteViewBox);
        foreach (var kind in Enum.GetValues<LinkIconKind>())
        {
            var projected = LinkIconRules.ProjectRegular(kind);
            Assert.Equal(kind, projected.Kind);
            Assert.Equal(14, projected.Size);
            Assert.Equal(1d, projected.StrokeWidth);
            Assert.True(projected.AriaHidden);
            Assert.Equal("0 0 16 16", projected.ViewBox);
        }
    }

    [Fact]
    public void T1258ExplicitSizeAndClassNameUseTheSharedSeat()
    {
        var sized = LinkIconRules.ProjectRegular(LinkIconKind.Folder, size: 20, className: "x");
        Assert.Equal(20, sized.Size);
        Assert.Equal("x", sized.ClassName);
        Assert.Null(LinkIconRules.ProjectRegular(LinkIconKind.Folder, className: string.Empty).ClassName);
        Assert.Null(LinkIconRules.ProjectRegular(
            LinkIconKind.Url, "https://github.com/a", className: string.Empty).ClassName);
    }

    [Fact]
    public void T1259MediumProjectionUsesOnePointThreeStroke()
    {
        Assert.Equal(1.3d, LinkIconRules.MediumStroke);
        Assert.Equal(1.3d, LinkIconRules.ProjectMedium(LinkIconKind.Code).StrokeWidth);
        Assert.Equal(1d, LinkIconRules.ProjectRegular(LinkIconKind.Code).StrokeWidth);
        var site = LinkIconRules.ProjectMedium(LinkIconKind.Url, "https://github.com/a");
        Assert.Equal(1.3d, site.StrokeWidth);
        Assert.Null(site.Stroke);
    }

    [Fact]
    public void T1260KnownSiteUsesItsMarkSeat()
    {
        var site = LinkIconRules.ProjectRegular(
            LinkIconKind.Url, "https://github.com/a", 20, "x");
        Assert.Equal(SiteMark.Github, site.Site);
        Assert.Equal("github", site.Artwork);
        Assert.Equal("-2 -2 28 28", site.ViewBox);
        Assert.Equal("currentColor", site.Fill);
        Assert.Null(site.Stroke);
        Assert.Equal(20, site.Size);
        Assert.Equal("x", site.ClassName);
        Assert.True(site.AriaHidden);
    }

    [Fact]
    public void T1261UrlWithoutAKnownSiteUsesGlobeArtwork()
    {
        foreach (var href in new string?[] { null, "https://example.com/a", "mailto:a@b.com", "src/a.ts" })
        {
            var projected = LinkIconRules.ProjectRegular(LinkIconKind.Url, href);
            Assert.Null(projected.Site);
            Assert.Equal("globe", projected.Artwork);
            Assert.Equal("0 0 16 16", projected.ViewBox);
            Assert.Equal("none", projected.Fill);
            Assert.Equal("currentColor", projected.Stroke);
        }
    }

    [Fact]
    public void T1262EachFileCategoryDrawsItsOwnToken()
    {
        var tokens = Enum.GetValues<LinkIconKind>()
            .Select(kind => LinkIconRules.ProjectRegular(kind).Artwork)
            .ToArray();
        Assert.Equal(6, tokens.Length);
        Assert.Equal(6, tokens.Distinct().Count());
        Assert.Equal("folder", LinkIconRules.ProjectRegular(LinkIconKind.Folder).Artwork);
        Assert.Equal("code-brackets", LinkIconRules.ProjectRegular(LinkIconKind.Code).Artwork);
        Assert.Equal("photo", LinkIconRules.ProjectRegular(LinkIconKind.Image).Artwork);
        Assert.Equal("paper-doc", LinkIconRules.ProjectRegular(LinkIconKind.Document).Artwork);
        Assert.Equal("paper", LinkIconRules.ProjectRegular(LinkIconKind.Other).Artwork);
    }

    [Fact]
    public void T1263FileCategoriesIgnoreTheDestination()
    {
        foreach (var kind in Enum.GetValues<LinkIconKind>().Where(kind => kind != LinkIconKind.Url))
        {
            Assert.Equal(
                LinkIconRules.ProjectRegular(kind),
                LinkIconRules.ProjectRegular(kind, "https://github.com/a"));
        }
    }
}
