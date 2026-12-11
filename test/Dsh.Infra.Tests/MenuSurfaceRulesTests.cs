namespace Dsh.Infra.Tests;

public class MenuSurfaceRulesTests
{
    [Fact]
    public void T1059CompactDefaultsToFalse()
    {
        Assert.False(MenuSurfaceRules.SurfaceCompactClass(false));
        Assert.False(MenuSurfaceRules.BackingCompactClass(false));
        Assert.False(MenuSurfaceRules.Project().SurfaceCompactClass);
        Assert.False(MenuSurfaceRules.Project().BackingCompactClass);
    }

    [Fact]
    public void T1060CompactIsSharedBySurfaceAndBacking()
    {
        Assert.True(MenuSurfaceRules.SurfaceCompactClass(true));
        Assert.True(MenuSurfaceRules.BackingCompactClass(true));

        var view = MenuSurfaceRules.Project(compact: true);
        Assert.True(view.SurfaceCompactClass);
        Assert.True(view.BackingCompactClass);
    }

    [Fact]
    public void T1061MaterialAndBackingDataAttributesAreFixed()
    {
        Assert.Equal("data-menu-material", MenuSurfaceRules.DataMaterial);
        Assert.Equal("translucent", MenuSurfaceRules.MaterialValue);
        Assert.Equal("data-menu-backing", MenuSurfaceRules.DataBacking);
        Assert.Equal(MenuSurfaceRules.BackingValue, string.Empty);

        var view = MenuSurfaceRules.Project();
        Assert.Equal("data-menu-material", view.SurfaceData);
        Assert.Equal("translucent", view.SurfaceValue);
        Assert.Equal("data-menu-backing", view.BackingData);
        Assert.Equal(string.Empty, view.BackingValue);
    }

    [Fact]
    public void T1062AnchorValueDropsUseIdColons()
    {
        Assert.Equal("--dsh-menu-anchor", MenuSurfaceRules.AnchorVarName);
        Assert.Equal("--dsh-menu-abc", MenuSurfaceRules.AnchorValue("abc"));
        Assert.Equal("--dsh-menu-abc123", MenuSurfaceRules.AnchorValue("a:b:c:123"));
        Assert.Equal("--dsh-menu-", MenuSurfaceRules.AnchorValue(":"));

        var view = MenuSurfaceRules.Project(id: "r:1");
        Assert.Equal("--dsh-menu-anchor", view.AnchorVarName);
        Assert.Equal("--dsh-menu-r1", view.AnchorValue);
    }

    [Fact]
    public void T1063CallerVisibilityPassesThroughToBacking()
    {
        Assert.Null(MenuSurfaceRules.Visibility(null));
        Assert.Equal("hidden", MenuSurfaceRules.Visibility("hidden"));
        Assert.Null(MenuSurfaceRules.Project().Visibility);
        Assert.Equal("visible", MenuSurfaceRules.Project(visibility: "visible").Visibility);
    }

    [Fact]
    public void T1064RefPointsToSurfaceAndOnlyHiddenLayersAreAriaHidden()
    {
        Assert.Equal("surface", MenuSurfaceRules.RefTarget);
        Assert.True(MenuSurfaceRules.MaterialAriaHidden);
        Assert.True(MenuSurfaceRules.BackingAriaHidden);

        var view = MenuSurfaceRules.Project();
        Assert.Equal("surface", view.RefTarget);
        Assert.True(view.MaterialAriaHidden);
        Assert.True(view.BackingAriaHidden);
    }

    [Fact]
    public void T1065CustomClassAndChildrenUseTheirOwnGates()
    {
        Assert.False(MenuSurfaceRules.UseCustomClass(null));
        Assert.False(MenuSurfaceRules.UseCustomClass(string.Empty));
        Assert.True(MenuSurfaceRules.UseCustomClass("extra"));
        Assert.True(MenuSurfaceRules.UseCustomClass(" "));
        Assert.False(MenuSurfaceRules.HasChildren(null));
        Assert.True(MenuSurfaceRules.HasChildren(string.Empty));

        var view = MenuSurfaceRules.Project(className: " ", children: string.Empty);
        Assert.True(view.CustomClass);
        Assert.True(view.HasChildren);
    }
}
