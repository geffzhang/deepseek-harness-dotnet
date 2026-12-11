namespace Dsh.Infra.Tests;

public class MenuPortalRulesTests
{
    private static MenuAnchorRect Rect => new(40d, 72d, 100d, 128d);

    [Fact]
    public void T1148MenuPortalUsesFourPixelGapAndTwelvePixelMargin()
    {
        Assert.Equal(MenuPortalRules.Gap, 4d);
        Assert.Equal(MenuPortalRules.Margin, 12d);
        Assert.Equal(MenuPortalRules.MeasureVisibility, "hidden");
        Assert.Equal(MenuPortalRules.MeasureOrigin, 0d);
    }

    [Fact]
    public void T1149SuppliedAnchorRectWinsOverMeasuredWrapper()
    {
        var supplied = new MenuAnchorRect(1d, 2d, 3d, 4d);
        var measured = new MenuAnchorRect(10d, 20d, 30d, 40d);

        Assert.Equal(supplied, MenuPortalRules.ResolveAnchor(supplied, measured));
        Assert.Equal(measured, MenuPortalRules.ResolveAnchor(null, measured));
        Assert.Null(MenuPortalRules.ResolveAnchor(null, null));
    }

    [Fact]
    public void T1150PortalVisibilityAndStyleUseHasPlacementGate()
    {
        Assert.True(MenuPortalRules.Accessible(true, false, false));
        Assert.False(MenuPortalRules.Accessible(true, true, false));
        Assert.True(MenuPortalRules.Accessible(true, true, true));

        Assert.False(MenuPortalRules.FixedStyleNeeded(false, true));
        Assert.True(MenuPortalRules.FixedStyleNeeded(true, true));
        Assert.False(MenuPortalRules.FixedStyleNeeded(true, false));
        Assert.True(MenuPortalRules.MeasureStyleNeeded(true, false));
        Assert.False(MenuPortalRules.MeasureStyleNeeded(true, true));
        Assert.False(MenuPortalRules.MeasureStyleNeeded(false, false));
    }

    [Fact]
    public void T1151TopAndBottomPlacementReuseTheAnchoredRules()
    {
        var bottom = MenuPortalRules.Place(Rect, 100d, 40d, 800d, 600d);
        Assert.Equal(40d, bottom.Left);
        Assert.Equal(132d, bottom.Top);

        var top = MenuPortalRules.Place(
            Rect, 100d, 40d, 800d, 600d,
            side: MenuPortalSide.Top,
            align: MenuPortalAlign.End);
        Assert.Equal(12d, top.Left);
        Assert.Equal(56d, top.Top);
    }

    [Fact]
    public void T1152RightPlacementHugsRightEdgeAndTop()
    {
        Assert.Equal((76d, 100d), MenuPortalRules.RightPlacement(Rect));

        var raw = MenuPortalRules.Place(
            Rect, 0d, 0d, 800d, 600d, side: MenuPortalSide.Right);
        Assert.Equal(76d, raw.Left);
        Assert.Equal(100d, raw.Top);
    }

    [Fact]
    public void T1153RightPlacementStillClampsWhenPanelHasSize()
    {
        var placed = MenuPortalRules.Place(
            Rect, 150d, 40d, 200d, 150d, side: MenuPortalSide.Right);

        Assert.Equal(38d, placed.Left);
        Assert.Equal(98d, placed.Top);
    }

    [Fact]
    public void T1158RightClampAppliesLowerMarginNearViewportOrigin()
    {
        var origin = new MenuAnchorRect(0d, 0d, 0d, 0d);

        var placed = MenuPortalRules.Place(
            origin, 150d, 40d, 200d, 150d, side: MenuPortalSide.Right);

        Assert.Equal(12d, placed.Left);
        Assert.Equal(12d, placed.Top);
    }

    [Fact]
    public void T1154ZeroSizedPanelSkipsBothClamps()
    {
        var far = new MenuAnchorRect(900d, 910d, 900d, 920d);

        var right = MenuPortalRules.Place(far, 0d, 0d, 800d, 600d, side: MenuPortalSide.Right);
        Assert.Equal(914d, right.Left);
        Assert.Equal(900d, right.Top);

        var bottom = MenuPortalRules.Place(far, 0d, 0d, 800d, 600d);
        Assert.Equal(900d, bottom.Left);
        Assert.Equal(924d, bottom.Top);
    }

    [Fact]
    public void T1155SamePlacementNeedsAnExistingPosition()
    {
        var current = new MenuPlacement(40d, 132d);
        Assert.False(MenuPortalRules.SamePlacement(null, current));
        Assert.True(MenuPortalRules.SamePlacement(current, new MenuPlacement(40d, 132d)));
        Assert.False(MenuPortalRules.SamePlacement(current, new MenuPlacement(41d, 132d)));
        Assert.False(MenuPortalRules.SamePlacement(current, new MenuPlacement(40d, 133d)));
    }

    [Fact]
    public void T1156UnplacedPortalKeepsHiddenMeasureStyle()
    {
        var view = MenuPortalRules.Project(
            open: true,
            portal: true,
            supplied: null,
            measured: null,
            listWidth: 0d,
            listHeight: 0d,
            viewportWidth: 800d,
            viewportHeight: 600d);

        Assert.False(view.Accessible);
        Assert.False(view.FixedStyle);
        Assert.Null(view.Placement);
        Assert.True(view.MeasureStyle);
        Assert.Equal("hidden", view.MeasureVisibility);
        Assert.Equal(0d, view.MeasureLeft);
        Assert.Equal(0d, view.MeasureTop);
        Assert.False(view.KeepPreviousPlacement);
    }

    [Fact]
    public void T1157ProjectCarriesSuppliedRectAndPositionIdentity()
    {
        var supplied = Rect;
        var measured = new MenuAnchorRect(1d, 2d, 3d, 4d);
        var expected = new MenuPlacement(76d, 100d);

        var view = MenuPortalRules.Project(
            open: true,
            portal: true,
            supplied: supplied,
            measured: measured,
            listWidth: 100d,
            listHeight: 40d,
            viewportWidth: 800d,
            viewportHeight: 600d,
            side: MenuPortalSide.Right);

        Assert.True(view.Accessible);
        Assert.True(view.FixedStyle);
        Assert.Equal(expected, view.Placement);
        Assert.False(view.MeasureStyle);
        Assert.False(view.KeepPreviousPlacement);

        var stable = MenuPortalRules.Project(
            open: true,
            portal: true,
            supplied: supplied,
            measured: measured,
            listWidth: 100d,
            listHeight: 40d,
            viewportWidth: 800d,
            viewportHeight: 600d,
            side: MenuPortalSide.Right,
            previous: expected);
        Assert.True(stable.KeepPreviousPlacement);
    }
}
