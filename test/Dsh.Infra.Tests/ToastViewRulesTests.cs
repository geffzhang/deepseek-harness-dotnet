namespace Dsh.Infra.Tests;

public class ToastViewRulesTests
{
    [Fact]
    public void T1196ToastStructureConstantsUseUpstreamLiterals()
    {
        Assert.Equal("alert", ToastViewRules.AlertRole);
        Assert.Equal("--dsh-toast-hold", ToastViewRules.HoldStyleName);
        Assert.Equal("success", ToastViewRules.SuccessTone);
        Assert.True(ToastViewRules.SurfaceClickThrough);
        Assert.Equal(3000L, ToastLifetime.DefaultHoldMs);
        Assert.Equal(1000L, ToastLifetime.FadeMs);
    }

    [Fact]
    public void T1197HoldResolutionAndStyleUseTheSameValue()
    {
        Assert.Equal(3000L, ToastViewRules.ResolveHold(null));
        Assert.Equal(6000L, ToastViewRules.ResolveHold(6000L));
        Assert.Equal(0L, ToastViewRules.ResolveHold(0L));
        Assert.Equal("3000ms", ToastViewRules.HoldStyleValue(ToastViewRules.ResolveHold(null)));
        Assert.Equal("6000ms", ToastViewRules.HoldStyleValue(6000L));
        Assert.Equal("0ms", ToastViewRules.HoldStyleValue(0L));
    }

    [Fact]
    public void T1198GlyphPrefersSuccessThenCustomThenNone()
    {
        Assert.Equal(ToastGlyph.Success, ToastViewRules.GlyphKind("success", false));
        Assert.Equal(ToastGlyph.Success, ToastViewRules.GlyphKind("success", true));
        Assert.Equal(ToastGlyph.Custom, ToastViewRules.GlyphKind(null, true));
        Assert.Equal(ToastGlyph.None, ToastViewRules.GlyphKind(null, false));
        Assert.Equal(ToastGlyph.Custom, ToastViewRules.GlyphKind("SUCCESS", true));
    }

    [Fact]
    public void T1199AnchorCenterIsLeftPlusHalfWidth()
    {
        Assert.Equal(300d, ToastViewRules.AnchorCenter(100d, 400d));
        Assert.Equal(400d, ToastViewRules.AnchorCenter(200d, 400d));
        Assert.Equal(100d, ToastViewRules.AnchorCenter(100d, 0d));
        Assert.Null(ToastViewRules.AnchorCenter(null, 400d));
        Assert.Null(ToastViewRules.AnchorCenter(100d, null));
    }

    [Fact]
    public void T1200ActionsKeepOrderAndNormalizeAbsentPrefix()
    {
        var actions = ToastViewRules.Actions(
        [
            new ToastActionSpec(null, "撤销"),
            new ToastActionSpec("或", "筛选已归档会话"),
            new ToastActionSpec(string.Empty, "关闭"),
        ]);

        Assert.Equal(3, actions.Count);
        Assert.Equal(string.Empty, actions[0].Prefix);
        Assert.Equal("撤销", actions[0].Label);
        Assert.Equal("或", actions[1].Prefix);
        Assert.Equal("筛选已归档会话", actions[1].Label);
        Assert.Equal(string.Empty, actions[2].Prefix);
        Assert.Equal("关闭", actions[2].Label);
    }

    [Fact]
    public void T1201PlainToastHasNoGlyphNoAnchorAndNoActions()
    {
        var view = ToastViewRules.Project("plain", null, false, null, null, null);

        Assert.Equal("alert", view.Role);
        Assert.Equal("plain", view.Text);
        Assert.Equal(3000L, view.HoldMs);
        Assert.Equal("--dsh-toast-hold", view.HoldStyleName);
        Assert.Equal("3000ms", view.HoldStyleValue);
        Assert.Null(view.Left);
        Assert.Equal(ToastGlyph.None, view.Glyph);
        Assert.False(view.GlyphAriaHidden);
        Assert.False(view.SuccessStyle);
        Assert.Empty(view.Actions);
        Assert.True(view.SurfaceClickThrough);
    }

    [Fact]
    public void T1202SuccessToneIgnoresSuppliedIconAndFlowsActionsInline()
    {
        var view = ToastViewRules.Project(
            "会话已归档，可",
            "success",
            true,
            6000L,
            100d,
            400d,
            [
                new ToastActionSpec(null, "撤销"),
                new ToastActionSpec("或", "筛选已归档会话"),
            ]);

        Assert.Equal(ToastGlyph.Success, view.Glyph);
        Assert.True(view.GlyphAriaHidden);
        Assert.True(view.SuccessStyle);
        Assert.Equal("6000ms", view.HoldStyleValue);
        Assert.Equal(300d, view.Left);
        Assert.Equal(2, view.Actions.Count);
        Assert.Equal("会话已归档，可撤销或筛选已归档会话", view.Text + string.Concat(view.Actions.Select(a => a.Prefix + a.Label)));
    }

    [Fact]
    public void T1203CustomIconKeepsWarningSeatWithoutSuccessStyle()
    {
        var view = ToastViewRules.Project("切换失败", null, true, null, null, null);

        Assert.Equal(ToastGlyph.Custom, view.Glyph);
        Assert.True(view.GlyphAriaHidden);
        Assert.False(view.SuccessStyle);
    }

    [Fact]
    public void T1204CaseMismatchedToneDoesNotBringSuccessGlyph()
    {
        var view = ToastViewRules.Project("archived", "SUCCESS", true, null, null, null);

        Assert.Equal(ToastGlyph.Custom, view.Glyph);
        Assert.False(view.SuccessStyle);
    }

    [Fact]
    public void T1205ZeroHoldIsNotReplacedByDefault()
    {
        var view = ToastViewRules.Project("plain", null, false, 0L, null, null);

        Assert.Equal(0L, view.HoldMs);
        Assert.Equal("0ms", view.HoldStyleValue);
        Assert.Null(view.Left);
    }

    [Fact]
    public void T1206NullAndEmptyActionsBothProjectEmpty()
    {
        var none = ToastViewRules.Project("a", null, false, null, null, null);
        var empty = ToastViewRules.Project("a", null, false, null, null, null, []);

        Assert.Empty(none.Actions);
        Assert.Empty(empty.Actions);
        Assert.Equal(none, empty);
    }
}
