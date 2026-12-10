namespace Dsh.Infra.Tests;

public class ShortcutKeysRulesTests
{
    [Fact]
    public void T988DefaultPresentationIsPlainAndKeepsKeyOrder()
    {
        var presentation = ShortcutKeysRules.Present(["Ctrl", "+", "Shift", "K"]);

        Assert.False(presentation.TooltipClass);
        Assert.False(presentation.JoinedClass);
        Assert.Collection(
            presentation.Kinds,
            kind => Assert.Equal(ShortcutKeyKind.Key, kind),
            kind => Assert.Equal(ShortcutKeyKind.Separator, kind),
            kind => Assert.Equal(ShortcutKeyKind.Key, kind),
            kind => Assert.Equal(ShortcutKeyKind.Key, kind));
    }

    [Fact]
    public void T989TooltipClassOnlyComesFromExplicitTooltipVariant()
    {
        var tooltip = ShortcutKeysRules.Present(["Ctrl", "K"], ShortcutKeysVariant.Tooltip);
        var plain = ShortcutKeysRules.Present(["Ctrl", "K"], ShortcutKeysVariant.Plain);

        Assert.True(tooltip.TooltipClass);
        Assert.False(plain.TooltipClass);
    }

    [Fact]
    public void T990JoinedClassNeedsTooltipVariantAndPlusKey()
    {
        Assert.True(ShortcutKeysRules.Present(["Ctrl", "+", "K"], ShortcutKeysVariant.Tooltip).JoinedClass);
        Assert.False(ShortcutKeysRules.Present(["Ctrl", "+", "K"], ShortcutKeysVariant.Plain).JoinedClass);
        Assert.False(ShortcutKeysRules.Present(["Ctrl", "K"], ShortcutKeysVariant.Tooltip).JoinedClass);
        Assert.False(ShortcutKeysRules.Present([], ShortcutKeysVariant.Tooltip).JoinedClass);
    }

    [Fact]
    public void T991SeparatorKindMatchesOnlyExactPlus()
    {
        Assert.Equal(ShortcutKeyKind.Separator, ShortcutKeysRules.KeyKind("+"));
        Assert.Equal(ShortcutKeyKind.Key, ShortcutKeysRules.KeyKind("++"));
        Assert.Equal(ShortcutKeyKind.Key, ShortcutKeysRules.KeyKind(string.Empty));
        Assert.Equal(ShortcutKeyKind.Key, ShortcutKeysRules.KeyKind(" +"));

        Assert.True(ShortcutKeysRules.HasPlus(["Alt", "+"]));
        Assert.True(ShortcutKeysRules.HasPlus(["+", "Alt"]));
        Assert.False(ShortcutKeysRules.HasPlus(["++"]));
    }

    [Fact]
    public void T992CustomClassIgnoresNullAndEmptyButKeepsWhitespace()
    {
        Assert.False(ShortcutKeysRules.UseCustomClass(null));
        Assert.False(ShortcutKeysRules.UseCustomClass(string.Empty));
        Assert.True(ShortcutKeysRules.UseCustomClass("extra"));
        Assert.True(ShortcutKeysRules.UseCustomClass(" "));

        Assert.False(ShortcutKeysRules.Present(["A"], className: null).CustomClass);
        Assert.False(ShortcutKeysRules.Present(["A"], className: string.Empty).CustomClass);
        Assert.True(ShortcutKeysRules.Present(["A"], className: " ").CustomClass);
    }

    [Fact]
    public void T993EmptyKeysStillProducesEmptyOrderedProjection()
    {
        var presentation = ShortcutKeysRules.Present([], ShortcutKeysVariant.Tooltip, "extra");

        Assert.Empty(presentation.Kinds);
        Assert.True(presentation.TooltipClass);
        Assert.False(presentation.JoinedClass);
        Assert.True(presentation.CustomClass);
    }

    [Fact]
    public void T994KindCountTracksInputCountWithoutClamping()
    {
        Assert.Equal(
            4,
            ShortcutKeysRules.Present(["Ctrl", "+", "Shift", "K"]).Kinds.Count);
        Assert.Single(ShortcutKeysRules.Present(["A"]).Kinds);
    }
}
