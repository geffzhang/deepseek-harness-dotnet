namespace Dsh.Infra.Tests;

public sealed class HighlightSpanRulesTests
{
    [Fact]
    public void T1393FontStyleBitsMapToCssChannels()
    {
        var plain = HighlightSpanRules.FromToken(new HighlightToken("x", "c"));
        Assert.Equal("c", plain.Color);
        Assert.Null(plain.FontStyle);
        Assert.Null(plain.FontWeight);
        Assert.Null(plain.TextDecoration);

        var italic = HighlightSpanRules.FromToken(new HighlightToken("i", "c", HighlightFontBits.Italic));
        Assert.Equal("italic", italic.FontStyle);
        Assert.Null(italic.FontWeight);
        Assert.Null(italic.TextDecoration);

        var bold = HighlightSpanRules.FromToken(new HighlightToken("b", "c", HighlightFontBits.Bold));
        Assert.Null(bold.FontStyle);
        Assert.Equal("bold", bold.FontWeight);
        Assert.Null(bold.TextDecoration);

        var both = HighlightSpanRules.FromToken(
            new HighlightToken("ib", "c", HighlightFontBits.Italic | HighlightFontBits.Bold));
        Assert.Equal("italic", both.FontStyle);
        Assert.Equal("bold", both.FontWeight);
    }

    [Fact]
    public void T1394DecorationBitsKeepUnderlineBeforeLineThrough()
    {
        var underline = HighlightSpanRules.FromToken(new HighlightToken("u", "c", HighlightFontBits.Underline));
        Assert.Equal("underline", underline.TextDecoration);

        var struck = HighlightSpanRules.FromToken(new HighlightToken("s", "c", HighlightFontBits.LineThrough));
        Assert.Equal("line-through", struck.TextDecoration);

        var both = HighlightSpanRules.FromToken(
            new HighlightToken("us", "c", HighlightFontBits.Underline | HighlightFontBits.LineThrough));
        Assert.Equal("underline line-through", both.TextDecoration);

        var all = HighlightSpanRules.FromToken(
            new HighlightToken("all", "c",
                HighlightFontBits.Italic | HighlightFontBits.Bold
                | HighlightFontBits.Underline | HighlightFontBits.LineThrough));
        Assert.Equal("italic", all.FontStyle);
        Assert.Equal("bold", all.FontWeight);
        Assert.Equal("underline line-through", all.TextDecoration);
    }

    [Fact]
    public void T1395WhitespaceRunFoldsIntoTheFollowingStyle()
    {
        var spans = HighlightSpanRules.LineSpans([
            new HighlightToken("  ", "ws", HighlightFontBits.Italic),
            new HighlightToken("x", "next", HighlightFontBits.Bold),
        ]);

        var span = Assert.Single(spans);
        Assert.Equal("  x", span.Text);
        Assert.Equal("next", span.Color);
        Assert.Null(span.FontStyle);
        Assert.Equal("bold", span.FontWeight);
    }

    [Fact]
    public void T1396WhitespaceRunsResetAfterEachFollowingToken()
    {
        var spans = HighlightSpanRules.LineSpans([
            new HighlightToken(" ", "a"),
            new HighlightToken("\t", "b"),
            new HighlightToken("x", "c"),
            new HighlightToken("\n", "d"),
            new HighlightToken("y", "e"),
        ]);

        Assert.Equal(2, spans.Count);
        Assert.Equal(" \tx", spans[0].Text);
        Assert.Equal("c", spans[0].Color);
        Assert.Equal("\ny", spans[1].Text);
        Assert.Equal("e", spans[1].Color);
    }

    [Fact]
    public void T1397TrailingWhitespaceKeepsItsOwnSpan()
    {
        var spans = HighlightSpanRules.LineSpans([
            new HighlightToken("x", "word", HighlightFontBits.Bold),
            new HighlightToken("  ", "tail", HighlightFontBits.Italic),
        ]);

        Assert.Equal(2, spans.Count);
        Assert.Equal("x", spans[0].Text);
        Assert.Equal("bold", spans[0].FontWeight);
        Assert.Equal("  ", spans[1].Text);
        Assert.Equal("tail", spans[1].Color);
        Assert.Equal("italic", spans[1].FontStyle);
    }

    [Fact]
    public void T1398EmptyTokenIsNotAWhitespaceRun()
    {
        var spans = HighlightSpanRules.LineSpans([
            new HighlightToken("", "empty"),
            new HighlightToken("x", "word"),
        ]);

        Assert.Equal(2, spans.Count);
        Assert.Equal(string.Empty, spans[0].Text);
        Assert.Equal("x", spans[1].Text);
    }

    [Fact]
    public void T1399LongLineBoundaryUsesOneUncoloredSpan()
    {
        Assert.Equal(1000, HighlightSpanRules.TokenizeMaxLineLength);
        Assert.False(HighlightSpanRules.ShouldSkipLine(new string('a', 999)));
        Assert.True(HighlightSpanRules.ShouldSkipLine(new string('a', 1000)));

        var line = new string('a', 1000);
        var span = HighlightSpanRules.PlainLine(line);
        Assert.Equal(line, span.Text);
        Assert.Equal(string.Empty, span.Color);
        Assert.Null(span.FontStyle);
        Assert.Null(span.FontWeight);
        Assert.Null(span.TextDecoration);
    }

    [Fact]
    public void T1400OnlyTheShikiTerminatorLineIsDropped()
    {
        var oneEmpty = new[] { Array.Empty<HighlightSpan>() };
        Assert.Same(oneEmpty, HighlightSpanRules.DropTrailingTerminator(oneEmpty));

        var withTerminator = new IReadOnlyList<HighlightSpan>[]
        {
            [new HighlightSpan("a", "c")],
            [],
        };
        var trimmed = HighlightSpanRules.DropTrailingTerminator(withTerminator);
        Assert.Single(trimmed);
        Assert.Equal("a", trimmed[0][0].Text);

        var noTerminator = new IReadOnlyList<HighlightSpan>[]
        {
            [],
            [new HighlightSpan("b", "c")],
        };
        Assert.Same(noTerminator, HighlightSpanRules.DropTrailingTerminator(noTerminator));
        Assert.Equal(2, noTerminator.Length);
    }
}
