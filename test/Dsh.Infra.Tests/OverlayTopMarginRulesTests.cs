namespace Dsh.Infra.Tests;

public class OverlayTopMarginRulesTests
{
    [Fact]
    public void T805MissingOrUnreadableClearanceUsesCallerMargin()
    {
        Assert.Equal(12d, OverlayTopMarginRules.Resolve(12d, null, false));
        Assert.Equal(12d, OverlayTopMarginRules.Resolve(12d, "", false));
        Assert.Equal(12d, OverlayTopMarginRules.Resolve(12d, "abc", false));
        // 无效值在 fullscreen 判断之前就早退，不给默认 20px。
        Assert.Equal(12d, OverlayTopMarginRules.Resolve(12d, null, true));
    }

    [Fact]
    public void T806PublishedClearanceWidensTheTopMargin()
    {
        Assert.Equal(120d, OverlayTopMarginRules.Resolve(12d, "100px", false));
        Assert.Equal(150d, OverlayTopMarginRules.Resolve(150d, "100px", false));
        Assert.Equal(60.5d, OverlayTopMarginRules.Resolve(12d, "40.5px", false));
    }

    [Fact]
    public void T807FullscreenKeepsOnlyTheTwentyPixelGap()
    {
        Assert.Equal(20d, OverlayTopMarginRules.Resolve(12d, "40px", true));
        Assert.Equal(30d, OverlayTopMarginRules.Resolve(30d, "40px", true));
    }

    [Fact]
    public void T808CallerRaisedMarginWinsAndParseIsPrefixBased()
    {
        Assert.Equal(84d, OverlayTopMarginRules.Resolve(84d, "48px", false));
        Assert.Equal(68d, OverlayTopMarginRules.Resolve(12d, " 48 px", false));
        Assert.Equal(32d, OverlayTopMarginRules.Resolve(12d, "12px extra", false));
    }
}
