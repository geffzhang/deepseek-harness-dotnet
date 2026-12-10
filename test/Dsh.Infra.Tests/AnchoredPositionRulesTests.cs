namespace Dsh.Infra.Tests;

public class AnchoredPositionRulesTests
{
    private static readonly AnchorRect Rect = new(100d, 300d, 10d, 30d);

    [Fact]
    public void T856TopClampUsesFrameClearanceUnlessFullscreen()
    {
        var rect = new AnchorRect(100d, 300d, 0d, 10d);
        var normal = AnchoredPositionRules.Place(
            rect, panelWidth: 0d, panelHeight: 400d, gap: 4d, margin: 12d,
            clearanceCss: "40px", fullscreen: false, viewportWidth: 1000d, viewportHeight: 600d);
        Assert.Equal(60d, normal.Top);

        var fullscreen = AnchoredPositionRules.Place(
            rect, panelWidth: 0d, panelHeight: 400d, gap: 4d, margin: 12d,
            clearanceCss: "40px", fullscreen: true, viewportWidth: 1000d, viewportHeight: 600d);
        Assert.Equal(20d, fullscreen.Top);
    }

    [Fact]
    public void T857EndAlignmentUsesAnchorRightEdgeAndStartGoesBackToLeft()
    {
        var end = AnchoredPositionRules.Place(
            Rect, panelWidth: 120d, panelHeight: 0d, gap: 4d, margin: 12d,
            clearanceCss: null, fullscreen: false, viewportWidth: 1000d, viewportHeight: 800d,
            align: AnchorAlign.End);
        Assert.Equal(180d, end.Left);
        Assert.Equal(34d, end.Top);

        var start = AnchoredPositionRules.Place(
            Rect, panelWidth: 120d, panelHeight: 0d, gap: 4d, margin: 12d,
            clearanceCss: null, fullscreen: false, viewportWidth: 1000d, viewportHeight: 800d);
        Assert.Equal(100d, start.Left);
    }

    [Fact]
    public void T858ZeroSizedPanelSkipsViewportClamps()
    {
        var rect = new AnchorRect(-50d, 60d, 10d, 30d);
        var position = AnchoredPositionRules.Place(
            rect, panelWidth: 0d, panelHeight: 0d, gap: 4d, margin: 12d,
            clearanceCss: "40px", fullscreen: false, viewportWidth: 1000d, viewportHeight: 800d);
        Assert.Equal(-50d, position.Left);
        Assert.Equal(34d, position.Top);

        var narrowWidth = AnchoredPositionRules.Place(
            Rect, panelWidth: 0d, panelHeight: 400d, gap: 4d, margin: 60d,
            clearanceCss: null, fullscreen: false, viewportWidth: 100d, viewportHeight: 800d);
        Assert.Equal(100d, narrowWidth.Left);
    }

    [Fact]
    public void T859TopSideSubtractsGapAndHeightThenClampsToTopMargin()
    {
        var position = AnchoredPositionRules.Place(
            Rect, panelWidth: 0d, panelHeight: 20d, gap: 4d, margin: 12d,
            clearanceCss: null, fullscreen: false, viewportWidth: 1000d, viewportHeight: 800d,
            side: AnchorSide.Top);
        Assert.Equal(12d, position.Top);

        var roomy = AnchoredPositionRules.Place(
            new AnchorRect(100d, 300d, 300d, 320d), panelWidth: 0d, panelHeight: 20d,
            gap: 4d, margin: 12d, clearanceCss: null, fullscreen: false,
            viewportWidth: 1000d, viewportHeight: 800d, side: AnchorSide.Top);
        Assert.Equal(276d, roomy.Top);
    }

    [Fact]
    public void T860WidthAndHeightClampAtFarEdges()
    {
        var rect = new AnchorRect(900d, 1100d, 700d, 750d);
        var position = AnchoredPositionRules.Place(
            rect, panelWidth: 120d, panelHeight: 100d, gap: 4d, margin: 12d,
            clearanceCss: null, fullscreen: false, viewportWidth: 1000d, viewportHeight: 800d);
        Assert.Equal(868d, position.Left);
        Assert.Equal(688d, position.Top);

        var aboveMargin = AnchoredPositionRules.Place(
            new AnchorRect(0d, 200d, 0d, -100d), panelWidth: 120d, panelHeight: 100d,
            gap: 4d, margin: 12d, clearanceCss: null, fullscreen: false,
            viewportWidth: 1000d, viewportHeight: 800d);
        Assert.Equal(12d, aboveMargin.Left);
        Assert.Equal(12d, aboveMargin.Top);
    }
}
