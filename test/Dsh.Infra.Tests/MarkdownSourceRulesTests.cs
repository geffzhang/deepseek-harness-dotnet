namespace Dsh.Infra.Tests;

public class MarkdownSourceRulesTests
{
    private static string Shape(MarkdownTextNode node) =>
        node.Children is null
            ? node.Type
            : node.Type + "(" + string.Join(",", node.Children.Select(Shape)) + ")";

    [Fact]
    public void T1369MathIsOnlyEnabledInTheSettledArm()
    {
        Assert.False(MarkdownSourceRules.UsesMath(MarkdownParseArm.Streaming));
        Assert.True(MarkdownSourceRules.UsesMath(MarkdownParseArm.Settled));
        Assert.Equal(3, MarkdownSourceRules.MaximumIndent);
    }

    [Fact]
    public void T1370BlocksKeepAbsoluteOffsetsAndSkipBlankLines()
    {
        var blocks = MarkdownSourceRules.ParseBlocks("a\n\nb");

        Assert.Equal(2, blocks.Count);
        Assert.Equal(0, blocks[0].StartOffset);
        Assert.Equal(1, blocks[0].EndOffset);
        Assert.Equal(3, blocks[1].StartOffset);
        Assert.Equal(4, blocks[1].EndOffset);
        Assert.All(blocks, block => Assert.Equal("paragraph", block.Node.Type));
    }

    [Fact]
    public void T1371AtxHeadingTrimsHashesAndKeepsInlineChildren()
    {
        var blocks = MarkdownSourceRules.ParseBlocks("###   标题 ###");

        var heading = Assert.Single(blocks).Node;
        Assert.Equal("heading", heading.Type);
        Assert.Equal("标题", MarkdownPlainTextProjection.InlineText(heading));
        Assert.Equal("heading(text)", Shape(heading));
    }

    [Fact]
    public void T1372SevenHashesStayAParagraph()
    {
        var block = Assert.Single(MarkdownSourceRules.ParseBlocks("####### nope"));

        Assert.Equal("paragraph", block.Node.Type);
        Assert.Equal("####### nope", MarkdownPlainTextProjection.InlineText(block.Node));
    }

    [Fact]
    public void T1373ThematicBreakIsNotAListItem()
    {
        var breakBlock = Assert.Single(MarkdownSourceRules.ParseBlocks("- - -"));
        var listBlock = Assert.Single(MarkdownSourceRules.ParseBlocks("- item"));

        Assert.Equal("thematicBreak", breakBlock.Node.Type);
        Assert.Equal("list", listBlock.Node.Type);
        Assert.Equal("list(listItem(text))", Shape(listBlock.Node));
    }

    [Fact]
    public void T1374FenceKeepsInfoStringAndBodyVerbatim()
    {
        var block = Assert.Single(MarkdownSourceRules.ParseBlocks("```ts\nconst a=1\n```"));

        Assert.Equal("code", block.Node.Type);
        Assert.Equal("ts", block.Node.Alt);
        Assert.Equal("const a=1", block.Node.Value);
    }

    [Fact]
    public void T1375UnclosedFenceCollectsTheRestAndInlineMarkersStayText()
    {
        var backtick = Assert.Single(MarkdownSourceRules.ParseBlocks("```\n**x**\nmore"));
        var tilde = Assert.Single(MarkdownSourceRules.ParseBlocks("~~~\n~~x~~\n~~~   "));

        Assert.Equal("**x**\nmore", backtick.Node.Value);
        Assert.Equal("~~x~~", tilde.Node.Value);
    }

    [Fact]
    public void T1376ParagraphJoinsLinesAndStopsAtBlankLine()
    {
        var blocks = MarkdownSourceRules.ParseBlocks("first\nsecond\n\nthird");

        Assert.Equal(2, blocks.Count);
        Assert.Equal("first\nsecond", MarkdownPlainTextProjection.InlineText(blocks[0].Node));
        Assert.Equal("third", MarkdownPlainTextProjection.InlineText(blocks[1].Node));
    }

    [Fact]
    public void T1377HardBreakRequiresTwoTrailingSpaces()
    {
        var hard = MarkdownSourceRules.ParseInline("a  \nb");
        var soft = MarkdownSourceRules.ParseInline("a\nb");

        Assert.Equal("inline(text,break,text)", Shape(hard));
        Assert.Equal("a", hard.Children![0].Value);
        Assert.Equal("text", Shape(soft));
    }

    [Fact]
    public void T1378StrongEmphasisAndDeleteProduceDifferentNodes()
    {
        var node = MarkdownSourceRules.ParseInline("a **b** *c* ~~d~~");

        Assert.Equal("inline(text,strong(text),text,emphasis(text),text,delete(text))", Shape(node));
    }

    [Fact]
    public void T1379InlineCodePreservesInnerText()
    {
        var node = MarkdownSourceRules.ParseInline("use `**x**` now");

        Assert.Equal("inline(text,inlineCode,text)", Shape(node));
        Assert.Equal("**x**", node.Children![1].Value);
    }

    [Fact]
    public void T1380CjkPunctuationCanCloseAsteriskStrong()
    {
        var node = MarkdownSourceRules.ParseInline("**注意。**继续");

        Assert.Equal("inline(strong(text),text)", Shape(node));
        Assert.Equal("注意。", node.Children![0].Children![0].Value);
        Assert.Equal("继续", node.Children![1].Value);
    }

    [Fact]
    public void T1381AsteriskStrongAlsoClosesBeforePunctuation()
    {
        var node = MarkdownSourceRules.ParseInline("**注意**，后面");

        Assert.Equal("inline(strong(text),text)", Shape(node));
        Assert.Equal("注意", node.Children![0].Children![0].Value);
    }

    [Fact]
    public void T1382LinksKeepDestinationAndInlineLabel()
    {
        var node = MarkdownSourceRules.ParseInline("[标签](https://x.example)");

        Assert.Equal("link(text)", Shape(node));
        Assert.Equal("https://x.example", node.Alt);
        Assert.Equal("标签", MarkdownPlainTextProjection.InlineText(node));
    }

    [Fact]
    public void T1383ImageUsesAltAsVisibleText()
    {
        var node = MarkdownSourceRules.ParseInline("![图](./my image.png)");

        Assert.Equal("image", Shape(node));
        Assert.Equal("图", node.Alt);
        Assert.Equal("./my image.png", node.Value);
    }

    [Fact]
    public void T1384BackslashEscapeSuppressesEmphasis()
    {
        var node = MarkdownSourceRules.ParseInline("\\*not emphasis\\*");

        Assert.Equal("text", Shape(node));
        Assert.Equal("*not emphasis*", node.Value);
    }

    [Fact]
    public void T1385MathArmsDifferForInlineAndBlockDelimiters()
    {
        var streamingInline = MarkdownSourceRules.ParseInline("$x$", MarkdownParseArm.Streaming);
        var settledInline = MarkdownSourceRules.ParseInline("$x$", MarkdownParseArm.Settled);
        var streamingBlock = Assert.Single(MarkdownSourceRules.ParseBlocks("$$x$$", MarkdownParseArm.Streaming));
        var settledBlock = Assert.Single(MarkdownSourceRules.ParseBlocks("$$x$$", MarkdownParseArm.Settled));

        Assert.Equal("text", Shape(streamingInline));
        Assert.Equal("inlineMath", Shape(settledInline));
        Assert.Equal("paragraph", streamingBlock.Node.Type);
        Assert.Equal("math", settledBlock.Node.Type);
        Assert.Equal("x", settledBlock.Node.Value);
    }

    [Fact]
    public void T1386BlockquoteParsesItsInnerLines()
    {
        var block = Assert.Single(MarkdownSourceRules.ParseBlocks("> a\n> b"));

        Assert.Equal("blockquote", block.Node.Type);
        Assert.Equal("blockquote(paragraph(text))", Shape(block.Node));
        Assert.Equal("a\nb", MarkdownPlainTextProjection.InlineText(block.Node));
    }

    [Fact]
    public void T1387UnorderedAndOrderedListsAreDistinctBlocks()
    {
        var bullets = Assert.Single(MarkdownSourceRules.ParseBlocks("- a\n- b"));
        var ordered = Assert.Single(MarkdownSourceRules.ParseBlocks("1. x\n2. y"));

        Assert.Equal("list(listItem(text),listItem(text))", Shape(bullets.Node));
        Assert.Equal("list(listItem(text),listItem(text))", Shape(ordered.Node));
        Assert.Equal("x", MarkdownPlainTextProjection.InlineText(ordered.Node.Children![0]));
    }

    [Fact]
    public void T1388IndentedContinuationStaysInTheSameListItem()
    {
        var block = Assert.Single(MarkdownSourceRules.ParseBlocks("- a\n  b"));

        Assert.Equal("list(listItem(text,text))", Shape(block.Node));
        Assert.Equal("a\nb", MarkdownPlainTextProjection.InlineText(block.Node.Children![0]));
    }

    [Fact]
    public void T1389ParsedTreeFeedsTheExistingPlainTextProjection()
    {
        var root = MarkdownSourceRules.Parse("# 标题\n\n- 一\n- 二");

        Assert.Equal("标题\n\n一\n二", MarkdownPlainTextProjection.FullText(root));
    }

    [Fact]
    public void T1390CrlfOffsetsFollowRawSource()
    {
        var blocks = MarkdownSourceRules.ParseBlocks("a\r\n\r\n## b");

        Assert.Equal(2, blocks.Count);
        Assert.Equal(0, blocks[0].StartOffset);
        Assert.Equal(5, blocks[1].StartOffset);
        Assert.Equal("b", MarkdownPlainTextProjection.InlineText(blocks[1].Node));
    }

    [Fact]
    public void T1391HeadingInterruptsAParagraphWithoutABlankLine()
    {
        var blocks = MarkdownSourceRules.ParseBlocks("前\n## 后");

        Assert.Equal(2, blocks.Count);
        Assert.Equal("paragraph", blocks[0].Node.Type);
        Assert.Equal("heading", blocks[1].Node.Type);
        Assert.Equal("后", MarkdownPlainTextProjection.InlineText(blocks[1].Node));
    }

    [Fact]
    public void T1392LoneCarriageReturnAlsoSplitsBlocks()
    {
        var blocks = MarkdownSourceRules.ParseBlocks("a\r\rb");

        Assert.Equal(2, blocks.Count);
        Assert.Equal(0, blocks[0].StartOffset);
        Assert.Equal(3, blocks[1].StartOffset);
        Assert.Equal("b", MarkdownPlainTextProjection.InlineText(blocks[1].Node));
    }
}
