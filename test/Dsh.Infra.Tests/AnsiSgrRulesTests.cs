namespace Dsh.Infra.Tests;

public class AnsiSgrRulesTests
{
    [Fact]
    public void T844BasicColorsMapToThemeTokens()
    {
        var cases = new (string Rgb, string Token)[]
        {
            ("0,0,0", "var(--dsw-alias-label-primary)"),
            ("255,255,255", "var(--dsw-alias-label-primary)"),
            ("85,85,85", "var(--dsw-alias-label-tertiary)"),
            ("187,0,0", "var(--dsw-alias-state-error-primary)"),
            ("255,85,85", "var(--dsw-alias-state-error-secondary)"),
            ("0,187,0", "var(--dsw-alias-state-success-primary)"),
            ("0,255,0", "var(--dsw-alias-state-success-secondary)"),
            ("187,187,0", "var(--dsw-alias-state-warn-primary)"),
            ("255,255,85", "var(--dsw-alias-state-warn-secondary)"),
            ("0,0,187", "var(--dsw-alias-state-business-primary)"),
            ("85,85,255", "var(--dsw-static-blue-400)"),
            ("0,187,187", "var(--dsw-static-blue-600)"),
            ("85,255,255", "var(--dsw-static-blue-500)"),
        };
        foreach (var (rgb, token) in cases)
        {
            Assert.Equal(token, AnsiSgrRules.ResolveStyle(rgb, null, null)!.Color);
        }
    }

    [Fact]
    public void T845ColorsWithoutTokensAndBackgroundsStayLiteral()
    {
        Assert.Equal("rgb(187, 0, 187)", AnsiSgrRules.ResolveStyle("187, 0, 187", null, null)!.Color);
        Assert.Equal("rgb(255, 135, 0)", AnsiSgrRules.ResolveStyle("255, 135, 0", null, null)!.Color);
        Assert.Equal("rgb(0, 0, 187)", AnsiSgrRules.ResolveStyle(null, "0, 0, 187", null)!.BackgroundColor);

        var both = AnsiSgrRules.ResolveStyle("255,255,255", "187, 0, 0", null)!;
        Assert.Equal("rgb(255,255,255)", both.Color);
        Assert.Equal("rgb(187, 0, 0)", both.BackgroundColor);
    }

    [Fact]
    public void T846DecorationsUseTheLaterTextDecorationAndIgnoreBlink()
    {
        Assert.Equal(700, AnsiSgrRules.ResolveStyle(null, null, ["bold"])!.FontWeight);
        Assert.Equal(0.7d, AnsiSgrRules.ResolveStyle(null, null, ["dim"])!.Opacity);
        Assert.Equal("italic", AnsiSgrRules.ResolveStyle(null, null, ["italic"])!.FontStyle);
        Assert.Equal("underline", AnsiSgrRules.ResolveStyle(null, null, ["underline"])!.TextDecoration);
        Assert.Equal("line-through", AnsiSgrRules.ResolveStyle(null, null, ["strikethrough"])!.TextDecoration);
        Assert.Equal("hidden", AnsiSgrRules.ResolveStyle(null, null, ["hidden"])!.Visibility);
        Assert.Null(AnsiSgrRules.ResolveStyle(null, null, ["blink"]));

        Assert.Equal("line-through", AnsiSgrRules.ResolveStyle(null, null, ["underline", "strikethrough"])!.TextDecoration);
        Assert.Equal("underline", AnsiSgrRules.ResolveStyle(null, null, ["strikethrough", "underline"])!.TextDecoration);

        var combined = AnsiSgrRules.ResolveStyle("187,0,0", null, ["bold", "italic"])!;
        Assert.Equal("var(--dsw-alias-state-error-primary)", combined.Color);
        Assert.Equal(700, combined.FontWeight);
        Assert.Equal("italic", combined.FontStyle);
    }

    [Fact]
    public void T847StateFoldingClosesAttributesAndEmitsOneCanonicalSequence()
    {
        Assert.True(AnsiSgrRules.SameSgr(
            AnsiSgrRules.FoldSgr(SgrState.None, "1;31"),
            AnsiSgrRules.FoldSgr(SgrState.None, "31;1")));
        Assert.Equal(string.Empty, AnsiSgrRules.OpenSgr(SgrState.None));

        var boldRed = AnsiSgrRules.FoldSgr(SgrState.None, "1;31");
        Assert.Equal("\u001b[1;31m", AnsiSgrRules.OpenSgr(boldRed));
        Assert.True(AnsiSgrRules.SameSgr(AnsiSgrRules.FoldSgr(boldRed, "22;39"), SgrState.None));
        Assert.True(AnsiSgrRules.SameSgr(AnsiSgrRules.FoldSgr(SgrState.None, "0"), SgrState.None));

        var extended = AnsiSgrRules.FoldSgr(SgrState.None, "38;5;208;48;2;1;2;3");
        Assert.Equal("38;5;208", extended.Fg);
        Assert.Equal("48;2;1;2;3", extended.Bg);
        Assert.Equal("\u001b[38;5;208;48;2;1;2;3m", AnsiSgrRules.OpenSgr(extended));

        Assert.False(AnsiSgrRules.SameSgr(
            new SgrState(string.Empty, string.Empty, ["1"]),
            new SgrState(string.Empty, string.Empty, ["1", "3"])));
    }
}
