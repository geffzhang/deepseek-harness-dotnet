namespace Dsh.Infra.Tests;

public class HoverCardPlacementRulesTests
{
    private static HoverCardAnchorRect Anchor => new(40d, 72d, 100d, 128d, 32d);

    private static HoverCardAnchorRect WideBounds => new(100d, 700d, 0d, 0d, 600d);

    [Fact]
    public void T1173LayoutPriorityIsPreviewThenInlineThenCompact()
    {
        Assert.Equal(HoverCardLayout.Compact, HoverCardPlacementRules.Layout(HoverCardVariant.Compact, false));
        Assert.Equal(HoverCardLayout.Inline, HoverCardPlacementRules.Layout(HoverCardVariant.Compact, true));
        Assert.Equal(HoverCardLayout.Preview, HoverCardPlacementRules.Layout(HoverCardVariant.Preview, false));
        Assert.Equal(HoverCardLayout.Preview, HoverCardPlacementRules.Layout(HoverCardVariant.Preview, true));
    }

    [Fact]
    public void T1174CompactStartsAtAnchorRightWithoutWidthOrCap()
    {
        var placement = HoverCardPlacementRules.PlaceCompact(Anchor, 0d, 600d);

        Assert.Equal(80d, placement.Left);
        Assert.Equal(100d, placement.Top);
        Assert.Null(placement.Width);
        Assert.Null(placement.MaxHeight);
    }

    [Fact]
    public void T1175CompactInitialPlacementClampsBottomWithGivenHeight()
    {
        var placement = HoverCardPlacementRules.PlaceCompact(Anchor, 40d, 130d);

        Assert.Equal(80d, placement.Left);
        Assert.Equal(82d, placement.Top);
    }

    [Fact]
    public void T1176CompactCorrectionOnlyMovesAnOverflowingTop()
    {
        var mounted = HoverCardPlacementRules.CorrectCompact(
            HoverCardPlacementRules.PlaceCompact(Anchor, 0d, 130d),
            40d,
            130d);
        Assert.Equal(80d, mounted.Left);
        Assert.Equal(82d, mounted.Top);

        var before = HoverCardPlacementRules.PlaceCompact(Anchor, 0d, 600d);
        var fits = HoverCardPlacementRules.CorrectCompact(before, 40d, 600d);
        Assert.Equal(before, fits);
        Assert.Equal(100d, fits.Top);
    }

    [Fact]
    public void T1177PreviewWidthUsesBoundsInsetAndViewportCap()
    {
        var inset = HoverCardPlacementRules.PlacePreview(Anchor, WideBounds, 0d, 800d, 600d);
        Assert.Equal(552d, inset.Width);
        Assert.Equal(124d, inset.Left);

        var capped = HoverCardPlacementRules.PlacePreview(
            Anchor, new HoverCardAnchorRect(0d, 0d, 0d, 0d, 1000d), 0d, 500d, 600d);
        Assert.Equal(484d, capped.Width);
        Assert.Equal(8d, capped.Left);

        var negative = HoverCardPlacementRules.PlacePreview(
            new HoverCardAnchorRect(-100d, 0d, 0d, 0d, 1000d), null, 0d, 500d, 600d);
        Assert.Equal(8d, negative.Left);
    }

    [Fact]
    public void T1178PreviewWidthNeverGoesNegative()
    {
        var placement = HoverCardPlacementRules.PlacePreview(
            Anchor, new HoverCardAnchorRect(0d, 0d, 0d, 0d, 40d), 0d, 800d, 600d);

        Assert.Equal(0d, placement.Width);
        Assert.Equal(24d, placement.Left);
    }

    [Fact]
    public void T1179PreviewNearTopStaysBelowWithFourTwentyCap()
    {
        var placement = HoverCardPlacementRules.PlacePreview(Anchor, WideBounds, 0d, 800d, 600d);

        Assert.Equal(136d, placement.Top);
        Assert.Equal(420d, placement.MaxHeight);
    }

    [Fact]
    public void T1180PreviewChoosesTopWhenAboveBeatsTheSmallerSpace()
    {
        var low = new HoverCardAnchorRect(40d, 72d, 500d, 528d, 32d);
        var cappedBelow = HoverCardPlacementRules.PlacePreview(low, WideBounds, 40d, 800d, 600d);
        Assert.Equal(452d, cappedBelow.Top);
        Assert.Equal(420d, cappedBelow.MaxHeight);

        var middle = new HoverCardAnchorRect(40d, 72d, 300d, 328d, 32d);
        var cappedAbove = HoverCardPlacementRules.PlacePreview(middle, WideBounds, 40d, 800d, 600d);
        Assert.Equal(252d, cappedAbove.Top);
        Assert.Equal(284d, cappedAbove.MaxHeight);

        var tied = new HoverCardAnchorRect(40d, 72d, 286d, 314d, 32d);
        var equalSpace = HoverCardPlacementRules.PlacePreview(tied, WideBounds, 40d, 800d, 600d);
        Assert.Equal(238d, equalSpace.Top);
        Assert.Equal(270d, equalSpace.MaxHeight);
    }

    [Fact]
    public void T1181PreviewTopMarginComesFromClearanceAndFullscreen()
    {
        var nearTop = new HoverCardAnchorRect(40d, 72d, 0d, 10d, 32d);

        var clearance = HoverCardPlacementRules.PlacePreview(
            nearTop, WideBounds, 0d, 800d, 600d, "10px");
        Assert.Equal(30d, clearance.Top);

        var fullscreen = HoverCardPlacementRules.PlacePreview(
            nearTop, WideBounds, 0d, 800d, 600d, "10px", true);
        Assert.Equal(20d, fullscreen.Top);
    }

    [Fact]
    public void T1182InlineWidthCapsAtThreeHundredAndClampsToViewport()
    {
        var normal = HoverCardPlacementRules.PlaceInline(Anchor, 40d, 0d, 800d, 600d);
        Assert.Equal(300d, normal.Width);
        Assert.Equal(40d, normal.Left);
        Assert.Equal(136d, normal.Top);
        Assert.Equal(456d, normal.MaxHeight);

        var narrow = HoverCardPlacementRules.PlaceInline(Anchor, 40d, 0d, 16d, 600d);
        Assert.Equal(0d, narrow.Width);
        Assert.Equal(8d, narrow.Left);

        var negative = HoverCardPlacementRules.PlaceInline(
            new HoverCardAnchorRect(-100d, -68d, 100d, 128d, 32d), 40d, 0d, 800d, 600d);
        Assert.Equal(8d, negative.Left);
    }

    [Fact]
    public void T1183InlineTopNeedsHeightAndSpaceBothGreaterThanBelow()
    {
        var low = new HoverCardAnchorRect(40d, 72d, 500d, 528d, 32d);

        var above = HoverCardPlacementRules.PlaceInline(low, 100d, 0d, 800d, 600d);
        Assert.Equal(392d, above.Top);
        Assert.Equal(484d, above.MaxHeight);

        var shortCard = HoverCardPlacementRules.PlaceInline(low, 40d, 0d, 800d, 600d);
        Assert.Equal(536d, shortCard.Top);
        Assert.Equal(56d, shortCard.MaxHeight);

        var tallButNoSpace = HoverCardPlacementRules.PlaceInline(Anchor, 600d, 0d, 800d, 600d);
        Assert.Equal(136d, tallButNoSpace.Top);
        Assert.Equal(456d, tallButNoSpace.MaxHeight);
    }

    [Fact]
    public void T1184InlineUsesScrollHeightAndMinHeightForTop()
    {
        var low = new HoverCardAnchorRect(40d, 72d, 500d, 528d, 32d);

        var tallCard = HoverCardPlacementRules.PlaceInline(low, 600d, 0d, 800d, 600d);
        Assert.Equal(8d, tallCard.Top);
        Assert.Equal(484d, tallCard.MaxHeight);

        var tallScroll = HoverCardPlacementRules.PlaceInline(low, 10d, 600d, 800d, 600d);
        Assert.Equal(8d, tallScroll.Top);
    }

    [Fact]
    public void T1185DispatcherRoutesLayoutsWithPreviewWinningOverInline()
    {
        var preview = HoverCardPlacementRules.Place(
            HoverCardPlacementRules.Layout(HoverCardVariant.Preview, true),
            Anchor, WideBounds, 0d, 0d, 800d, 600d);
        Assert.Equal(124d, preview.Left);
        Assert.Equal(552d, preview.Width);

        var inline = HoverCardPlacementRules.Place(
            HoverCardPlacementRules.Layout(HoverCardVariant.Compact, true),
            Anchor, null, 40d, 0d, 800d, 600d);
        Assert.Equal(136d, inline.Top);
        Assert.Equal(300d, inline.Width);

        var compact = HoverCardPlacementRules.Place(
            HoverCardPlacementRules.Layout(HoverCardVariant.Compact, false),
            Anchor, null, 0d, 0d, 800d, 600d);
        Assert.Equal(80d, compact.Left);
        Assert.Null(compact.Width);
    }
}
