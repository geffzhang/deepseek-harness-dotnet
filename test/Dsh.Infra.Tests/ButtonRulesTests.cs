namespace Dsh.Infra.Tests;

public class ButtonRulesTests
{
    [Fact]
    public void T1016DefaultVariantAndSizeAreGhostAndMd()
    {
        Assert.Equal(ButtonVariant.Ghost, ButtonRules.DefaultVariant);
        Assert.Equal(ButtonSize.Md, ButtonRules.DefaultSize);
        Assert.Equal(ButtonVariant.Ghost, ButtonRules.Variant(null));
        Assert.Equal(ButtonSize.Md, ButtonRules.Size(null));

        var view = ButtonRules.Project();
        Assert.Equal(ButtonVariant.Ghost, view.Variant);
        Assert.Equal(ButtonSize.Md, view.Size);
    }

    [Fact]
    public void T1017ExplicitVariantAndSizeSurviveProjection()
    {
        foreach (var variant in Enum.GetValues<ButtonVariant>())
        {
            Assert.Equal(variant, ButtonRules.Variant(variant));
            Assert.Equal(variant, ButtonRules.Project(variant).Variant);
        }

        Assert.Equal(ButtonSize.Sm, ButtonRules.Project(size: ButtonSize.Sm).Size);
        Assert.Equal(ButtonSize.Md, ButtonRules.Project(size: ButtonSize.Md).Size);
    }

    [Fact]
    public void T1018IconIsVisibleForAnyNonNullNode()
    {
        Assert.False(ButtonRules.IconVisible(null));
        Assert.True(ButtonRules.IconVisible("icon"));
        Assert.True(ButtonRules.IconVisible(string.Empty));
        Assert.True(ButtonRules.Project(icon: string.Empty).IconVisible);
    }

    [Fact]
    public void T1019CustomClassIgnoresNullAndEmptyButKeepsWhitespace()
    {
        Assert.False(ButtonRules.UseCustomClass(null));
        Assert.False(ButtonRules.UseCustomClass(string.Empty));
        Assert.True(ButtonRules.UseCustomClass("extra"));
        Assert.True(ButtonRules.UseCustomClass(" "));
        Assert.False(ButtonRules.Project().CustomClass);
        Assert.False(ButtonRules.Project(className: string.Empty).CustomClass);
        Assert.True(ButtonRules.Project(className: " ").CustomClass);
    }

    [Fact]
    public void T1020ChildrenPresenceUsesNullCheck()
    {
        Assert.False(ButtonRules.HasChildren(null));
        Assert.True(ButtonRules.HasChildren("label"));
        Assert.True(ButtonRules.HasChildren(string.Empty));
        Assert.False(ButtonRules.Project().HasChildren);
        Assert.True(ButtonRules.Project(children: string.Empty).HasChildren);
    }

    [Fact]
    public void T1021ElementTypeIsAlwaysButton()
    {
        Assert.Equal("button", ButtonRules.ElementType);
        Assert.Equal("button", ButtonRules.Project(ButtonVariant.Toolbar, ButtonSize.Sm).ElementType);
    }

    [Fact]
    public void T1022ProjectionCarriesAllExplicitFlagsTogether()
    {
        var view = ButtonRules.Project(
            variant: ButtonVariant.Outline,
            size: ButtonSize.Sm,
            icon: "leading",
            className: "layout",
            children: "Save");

        Assert.Equal(ButtonVariant.Outline, view.Variant);
        Assert.Equal(ButtonSize.Sm, view.Size);
        Assert.True(view.IconVisible);
        Assert.True(view.CustomClass);
        Assert.True(view.HasChildren);
    }
}
