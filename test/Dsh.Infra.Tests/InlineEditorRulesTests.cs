namespace Dsh.Infra.Tests;

public class InlineEditorRulesTests
{
    [Fact]
    public void T929EscapeCancelsBeforeCompositionAndShiftGuards()
    {
        Assert.Equal(
            InlineEditorAction.Cancel,
            InlineEditorRules.DecideKey("Escape", shift: true, isComposing: true, keyCode: 229));
        Assert.Equal(
            InlineEditorAction.Cancel,
            InlineEditorRules.DecideKey("Escape", shift: false, isComposing: false, keyCode: 0));
    }

    [Fact]
    public void T930PlainEnterSavesAndEveryOtherKeyIsIgnored()
    {
        Assert.Equal(InlineEditorAction.Save, InlineEditorRules.DecideKey("Enter"));
        Assert.Equal(InlineEditorAction.None, InlineEditorRules.DecideKey("Enter", shift: true));
        Assert.Equal(InlineEditorAction.None, InlineEditorRules.DecideKey("a"));
        Assert.Equal(InlineEditorAction.None, InlineEditorRules.DecideKey("enter"));
    }

    [Fact]
    public void T931EitherCompositionSignalBlocksEnterIndependently()
    {
        Assert.Equal(
            InlineEditorAction.None,
            InlineEditorRules.DecideKey("Enter", isComposing: true));
        Assert.Equal(
            InlineEditorAction.None,
            InlineEditorRules.DecideKey("Enter", keyCode: 229));
        Assert.Equal(
            InlineEditorAction.None,
            InlineEditorRules.DecideKey("Enter", isComposing: true, keyCode: 229));
        Assert.Equal(
            InlineEditorAction.Save,
            InlineEditorRules.DecideKey("Enter", keyCode: 13));
    }

    [Fact]
    public void T932FitHeightAddsBackTheBorderBoxDifference()
    {
        Assert.Equal(21d, InlineEditorRules.FitHeight(20d, 27d, 26d));
        Assert.Equal(61d, InlineEditorRules.FitHeight(60d, 27d, 26d));
        Assert.Equal(20d, InlineEditorRules.FitHeight(20d, 24d, 24d));
    }

    [Fact]
    public void T933FitHeightTextUsesPixelSuffix()
    {
        Assert.Equal("21px", InlineEditorRules.FitHeightText(20d, 27d, 26d));
        Assert.Equal("20.5px", InlineEditorRules.FitHeightText(20.5d, 24d, 24d));
    }
}
