namespace Dsh.Infra.Tests;

public class AnchoredMaxHeightRulesTests
{
    [Fact]
    public void T809DefaultMarginLeavesTwelvePixelsAboveTheBottomEdge()
    {
        Assert.Equal(288d, AnchoredMaxHeightRules.Fit(300, 400, null));
        Assert.Equal(12d, AnchoredMaxHeightRules.DefaultMargin);
    }

    [Fact]
    public void T810FrameClearanceWidensTheMarginUnlessCallerRaisesIt()
    {
        Assert.Equal(232d, AnchoredMaxHeightRules.Fit(300, 400, "48px"));
        Assert.Equal(216d, AnchoredMaxHeightRules.Fit(300, 400, "48px", 84));
    }

    [Fact]
    public void T811CapIsNeverExceededAndAvailableHeightNeverGoesNegative()
    {
        Assert.Equal(100d, AnchoredMaxHeightRules.Fit(300, 100, null));
        Assert.Equal(0d, AnchoredMaxHeightRules.Fit(5, 400, null));
    }

    [Fact]
    public void T812FullscreenDropsTheFrameClearance()
    {
        Assert.Equal(280d, AnchoredMaxHeightRules.Fit(300, 400, "40px", null, true));
        Assert.Equal(20d, OverlayTopMarginRules.Resolve(12d, "40px", true));
    }
}
