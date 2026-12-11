namespace Dsh.Infra.Tests;

public class TooltipPositionRulesTests
{
    private static TooltipAnchorRect Rect => new(40d, 72d, 100d, 128d, 32d);

    [Fact]
    public void T1219TooltipPositionConstantsUseUpstreamLiterals()
    {
        Assert.Equal(10d, TooltipPositionRules.RightGap);
        Assert.Equal(8d, TooltipPositionRules.DefaultGap);
        Assert.Equal(12d, TooltipPositionRules.EdgeMargin);
    }

    [Fact]
    public void T1220AnchorPointUsesRightGapOrCenterOrEnd()
    {
        var right = TooltipPositionRules.AnchorPoint(Rect, TooltipSide.Right, TooltipAlign.End);
        Assert.Equal(82d, right.X);
        Assert.Equal(100d, right.Top);
        Assert.Equal(128d, right.Bottom);

        var center = TooltipPositionRules.AnchorPoint(Rect, TooltipSide.Bottom, TooltipAlign.Center);
        Assert.Equal(56d, center.X);

        var end = TooltipPositionRules.AnchorPoint(Rect, TooltipSide.Top, TooltipAlign.End);
        Assert.Equal(72d, end.X);
    }

    [Fact]
    public void T1221WidthOffsetIsZeroForRightHalfForCenterWholeForEnd()
    {
        Assert.Equal(0d, TooltipPositionRules.Offset(TooltipSide.Right, TooltipAlign.Center, 100d));
        Assert.Equal(0d, TooltipPositionRules.Offset(TooltipSide.Right, TooltipAlign.End, 100d));
        Assert.Equal(50d, TooltipPositionRules.Offset(TooltipSide.Bottom, TooltipAlign.Center, 100d));
        Assert.Equal(100d, TooltipPositionRules.Offset(TooltipSide.Bottom, TooltipAlign.End, 100d));
        Assert.Equal(50d, TooltipPositionRules.Offset(TooltipSide.Top, TooltipAlign.Center, 100d));
        Assert.Equal(100d, TooltipPositionRules.Offset(TooltipSide.Top, TooltipAlign.End, 100d));
    }

    [Fact]
    public void T1222FitsBelowUsesInclusiveBottomBoundary()
    {
        Assert.True(TooltipPositionRules.FitsBelow(128d, 40d, 8d, 200d));
        Assert.True(TooltipPositionRules.FitsBelow(128d, 40d, 8d, 188d));
        Assert.False(TooltipPositionRules.FitsBelow(128d, 40d, 8d, 187d));
    }

    [Fact]
    public void T1223FitsAboveUsesInclusiveTopBoundary()
    {
        Assert.True(TooltipPositionRules.FitsAbove(100d, 40d, 8d));
        Assert.True(TooltipPositionRules.FitsAbove(60d, 40d, 8d));
        Assert.False(TooltipPositionRules.FitsAbove(59d, 40d, 8d));
    }

    [Fact]
    public void T1224FlipOnlyWhenOneSideFitsAndTheOtherDoesNot()
    {
        Assert.Equal(
            TooltipSide.Top,
            TooltipPositionRules.ResolveSide(TooltipSide.Bottom, false, true));
        Assert.Equal(
            TooltipSide.Bottom,
            TooltipPositionRules.ResolveSide(TooltipSide.Top, true, false));
        Assert.Equal(
            TooltipSide.Bottom,
            TooltipPositionRules.ResolveSide(TooltipSide.Bottom, false, false));
        Assert.Equal(
            TooltipSide.Top,
            TooltipPositionRules.ResolveSide(TooltipSide.Top, false, false));
        Assert.Equal(
            TooltipSide.Bottom,
            TooltipPositionRules.ResolveSide(TooltipSide.Bottom, true, true));
        Assert.Equal(
            TooltipSide.Right,
            TooltipPositionRules.ResolveSide(TooltipSide.Right, false, false));
    }

    [Fact]
    public void T1225LeftClampUsesTwelvePixelBoundsBeforeAddingOffset()
    {
        Assert.Equal(100d, TooltipPositionRules.ClampLeft(100d, 0d, 80d, 500d));
        Assert.Equal(12d, TooltipPositionRules.ClampLeft(5d, 0d, 80d, 500d));
        Assert.Equal(428d, TooltipPositionRules.ClampLeft(1000d, 20d, 80d, 500d));
    }

    [Fact]
    public void T1226TopIsMidpointForRightAndEdgePlusGapForVerticalSides()
    {
        var point = TooltipPositionRules.AnchorPoint(Rect, TooltipSide.Right, TooltipAlign.Center);
        Assert.Equal(114d, TooltipPositionRules.TopFor(TooltipSide.Right, point, 8d));
        Assert.Equal(136d, TooltipPositionRules.TopFor(TooltipSide.Bottom, point, 8d));
        Assert.Equal(92d, TooltipPositionRules.TopFor(TooltipSide.Top, point, 8d));
    }

    [Fact]
    public void T1227RightAndBottomPlacementUseTheirOwnAnchors()
    {
        var right = TooltipPositionRules.Place(Rect, 100d, 20d, 800d, 600d);
        Assert.Equal(82d, right.Left);
        Assert.Equal(114d, right.Top);
        Assert.Equal(TooltipSide.Right, right.Side);

        var bottom = TooltipPositionRules.Place(
            Rect, 100d, 20d, 800d, 600d, TooltipSide.Bottom, TooltipAlign.Center);
        Assert.Equal(62d, bottom.Left);
        Assert.Equal(136d, bottom.Top);
        Assert.Equal(TooltipSide.Bottom, bottom.Side);

        var wideGap = TooltipPositionRules.Place(
            Rect, 100d, 20d, 800d, 600d, TooltipSide.Bottom, TooltipAlign.Center, 20d);
        Assert.Equal(148d, wideGap.Top);
    }

    [Fact]
    public void T1228FlipsTopAndBottomKeepsRequestWhenNeitherFitsAndHonorsEndAlign()
    {
        var flipTop = TooltipPositionRules.Place(
            Rect, 100d, 80d, 800d, 200d, TooltipSide.Bottom, TooltipAlign.Center);
        Assert.Equal(TooltipSide.Top, flipTop.Side);
        Assert.Equal(92d, flipTop.Top);
        Assert.Equal(62d, flipTop.Left);

        var flipBottom = TooltipPositionRules.Place(
            new TooltipAnchorRect(40d, 72d, 20d, 48d, 32d),
            100d, 40d, 800d, 600d, TooltipSide.Top, TooltipAlign.Center);
        Assert.Equal(TooltipSide.Bottom, flipBottom.Side);
        Assert.Equal(56d, flipBottom.Top);
        Assert.Equal(62d, flipBottom.Left);

        var neither = TooltipPositionRules.Place(
            Rect, 100d, 1000d, 800d, 600d, TooltipSide.Bottom, TooltipAlign.Center);
        Assert.Equal(TooltipSide.Bottom, neither.Side);
        Assert.Equal(136d, neither.Top);

        var end = TooltipPositionRules.Place(
            Rect, 100d, 20d, 800d, 600d, TooltipSide.Bottom, TooltipAlign.End);
        Assert.Equal(112d, end.Left);
    }
}
