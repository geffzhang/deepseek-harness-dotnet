namespace Dsh.Infra.Tests;

/// <summary>
/// ANSI 行重放与 run 投影的规则判据。这些只证明规则层，不上浮为 TerminalBlock 视觉等价；
/// Avalonia 接线由 MainWindowMarkdownSliceTests 的 Headless 判据另判。
/// </summary>
public sealed class AnsiLineRulesTests
{
    private const string Esc = "\u001b";
    private const string Backspace = "\b";

    [Fact]
    public void T1414PlainTextStaysOneUnstyledSpanAndEmptyInputKeepsOneLine()
    {
        var line = Assert.Single(AnsiLineRules.ParseLines("hello"));
        var span = Assert.Single(line);
        Assert.Equal("hello", span.Text);
        Assert.Null(span.Style);

        Assert.Empty(Assert.Single(AnsiLineRules.ParseLines(string.Empty)));
    }

    [Fact]
    public void T1415CarriageReturnRedrawLeavesTheOlderTailStanding()
    {
        var line = Assert.Single(AnsiLineRules.ParseLines("100%\rOK"));
        Assert.Equal("OK0%", string.Concat(line.Select(span => span.Text)));
        Assert.All(line, span => Assert.Null(span.Style));
    }

    [Fact]
    public void T1416BackspaceOverwriteKeepsTheUncoveredCellStyle()
    {
        var line = Assert.Single(AnsiLineRules.ParseLines(
            $"{Esc}[31mbad{Esc}[0m{Backspace}{Backspace}{Backspace}ok"));

        Assert.Equal(2, line.Count);
        Assert.Equal("ok", line[0].Text);
        Assert.Null(line[0].Style);
        Assert.Equal("d", line[1].Text);
        Assert.Equal("var(--dsw-alias-state-error-primary)", line[1].Style!.Color);
    }

    [Fact]
    public void T1417ResetAfterTheLastWriteDoesNotLeakColorToTheNextLine()
    {
        var lines = AnsiLineRules.ParseLines($"{Esc}[32mdone\rok{Esc}[0m\nplain");

        Assert.Equal(2, lines.Count);
        var colored = Assert.Single(lines[0]);
        Assert.Equal("okne", colored.Text);
        Assert.Equal("var(--dsw-alias-state-success-primary)", colored.Style!.Color);
        var plain = Assert.Single(lines[1]);
        Assert.Equal("plain", plain.Text);
        Assert.Null(plain.Style);
    }

    [Fact]
    public void T1418BasicPaletteAndExtendedColorsResolveToTheirOwnForms()
    {
        var basic = Assert.Single(Assert.Single(AnsiLineRules.ParseLines($"{Esc}[31mx{Esc}[0m")));
        Assert.Equal("var(--dsw-alias-state-error-primary)", basic.Style!.Color);

        var palette = Assert.Single(Assert.Single(AnsiLineRules.ParseLines($"{Esc}[38;5;208mx{Esc}[0m")));
        Assert.Equal("rgb(255, 135, 0)", palette.Style!.Color);

        var truecolor = Assert.Single(Assert.Single(AnsiLineRules.ParseLines($"{Esc}[38;2;10;20;30mx{Esc}[0m")));
        Assert.Equal("rgb(10, 20, 30)", truecolor.Style!.Color);
    }

    [Fact]
    public void T1419BackgroundAndReverseSwapForegroundWithBackground()
    {
        var background = Assert.Single(Assert.Single(AnsiLineRules.ParseLines($"{Esc}[44mx{Esc}[0m")));
        Assert.Equal("rgb(0, 0, 187)", background.Style!.BackgroundColor);
        Assert.Null(background.Style.Color);

        var pair = Assert.Single(Assert.Single(AnsiLineRules.ParseLines($"{Esc}[41;37mx{Esc}[0m")));
        Assert.Equal("rgb(187, 0, 0)", pair.Style!.BackgroundColor);
        Assert.Equal("rgb(255, 255, 255)", pair.Style.Color);

        var reversed = Assert.Single(Assert.Single(AnsiLineRules.ParseLines($"{Esc}[31;7mx{Esc}[0m")));
        Assert.Equal("rgb(187, 0, 0)", reversed.Style!.BackgroundColor);
        Assert.Equal("rgb(0, 0, 0)", reversed.Style.Color);
    }

    [Fact]
    public void T1420DecorationsCombineAndLaterTextDecorationWins()
    {
        var combined = Assert.Single(Assert.Single(AnsiLineRules.ParseLines($"{Esc}[1;3;31mx{Esc}[0m")));
        Assert.Equal("var(--dsw-alias-state-error-primary)", combined.Style!.Color);
        Assert.Equal(700, combined.Style.FontWeight);
        Assert.Equal("italic", combined.Style.FontStyle);

        var strikeLast = Assert.Single(Assert.Single(AnsiLineRules.ParseLines($"{Esc}[4;9mx{Esc}[0m")));
        Assert.Equal("line-through", strikeLast.Style!.TextDecoration);
        var underlineLast = Assert.Single(Assert.Single(AnsiLineRules.ParseLines($"{Esc}[9;4mx{Esc}[0m")));
        Assert.Equal("underline", underlineLast.Style!.TextDecoration);
        Assert.Null(Assert.Single(Assert.Single(AnsiLineRules.ParseLines($"{Esc}[5mx{Esc}[0m"))).Style);
    }

    [Fact]
    public void T1421StateOpenedAfterTheLastWriteCarriesToTheNextLine()
    {
        var lines = AnsiLineRules.ParseLines($"ab\rX{Esc}[31m\nnext");

        Assert.Equal(2, lines.Count);
        var redraw = Assert.Single(lines[0]);
        Assert.Equal("Xb", redraw.Text);
        Assert.Null(redraw.Style);
        var next = Assert.Single(lines[1]);
        Assert.Equal("next", next.Text);
        Assert.Equal("var(--dsw-alias-state-error-primary)", next.Style!.Color);
    }
}
