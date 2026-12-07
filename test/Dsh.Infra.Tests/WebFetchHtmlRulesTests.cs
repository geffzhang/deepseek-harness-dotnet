namespace Dsh.Infra.Tests;

public sealed class WebFetchHtmlRulesTests
{
    [Fact]
    public void T657TableCellEscapesNewlinesAndPipes()
    {
        Assert.Equal("| hi  |", WebFetchHtmlRules.RenderTableCell("hi", 0));
        Assert.Equal(" hi  |", WebFetchHtmlRules.RenderTableCell(" hi ", 1));
        Assert.Equal("| a\\|b<br>c |", WebFetchHtmlRules.RenderTableCell("a|b\nc", 0));
    }

    [Fact]
    public void T658TableBorderMapsAlignments()
    {
        Assert.Equal(":---", WebFetchHtmlRules.TableBorder("left"));
        Assert.Equal("---:", WebFetchHtmlRules.TableBorder("RIGHT"));
        Assert.Equal(":---:", WebFetchHtmlRules.TableBorder("center"));
        Assert.Equal("---", WebFetchHtmlRules.TableBorder(null));
    }

    [Fact]
    public void T659RawTextEndTagRequiresBoundary()
    {
        var html = "<script>var x = '</scriptx>';</script>".ToLowerInvariant();
        Assert.Equal(html.LastIndexOf("</script", StringComparison.Ordinal),
            WebFetchHtmlRules.FindRawTextEnd(html, "script", 0));
        Assert.Equal(3, WebFetchHtmlRules.FindRawTextEnd("abc</script/>", "script", 0));
    }

    [Fact]
    public void T660ConversionDepthIgnoresCommentsAndRawText()
    {
        var nested = string.Concat(Enumerable.Repeat("<div>", 512))
            + string.Concat(Enumerable.Repeat("</div>", 512));
        Assert.False(WebFetchHtmlRules.ExceedsConversionDepth(nested));

        var tooDeep = string.Concat(Enumerable.Repeat("<div>", 513));
        Assert.True(WebFetchHtmlRules.ExceedsConversionDepth(tooDeep));

        var raw = "<script>" + string.Concat(Enumerable.Repeat("<div>", 600)) + "</script>";
        Assert.False(WebFetchHtmlRules.ExceedsConversionDepth(raw));
        // 上游只忽略注释里的闭合标签：注释里的 600 个开标签仍保守地算深度。
        Assert.True(WebFetchHtmlRules.ExceedsConversionDepth("<!--" + string.Concat(Enumerable.Repeat("<div>", 600)) + "-->"));
    }
}
