namespace Dsh.Infra.Tests;

public class PillRulesTests
{
    [Fact]
    public void T1030DefaultPillIsInactiveStaticSpan()
    {
        var view = PillRules.Project();

        Assert.Equal(PillKind.Static, view.Kind);
        Assert.Equal("span", view.ElementType);
        Assert.Null(view.ButtonType);
        Assert.False(view.ActiveClass);
        Assert.False(view.InteractiveClass);
    }

    [Fact]
    public void T1031OnClickSelectsButtonBranch()
    {
        Assert.Equal(PillKind.Static, PillRules.Kind(null));
        Assert.Equal(PillKind.Button, PillRules.Kind(() => { }));

        Assert.Equal("span", PillRules.ElementType(false));
        Assert.Equal("button", PillRules.ElementType(true));
        Assert.Null(PillRules.ButtonType(false));
        Assert.Equal("button", PillRules.ButtonType(true));

        var button = PillRules.Project(onClick: () => { });
        Assert.Equal(PillKind.Button, button.Kind);
        Assert.Equal("button", button.ElementType);
        Assert.Equal("button", button.ButtonType);
    }

    [Fact]
    public void T1032ActiveClassIsIndependentOfInteractivity()
    {
        Assert.True(PillRules.ActiveClass(true));
        Assert.False(PillRules.ActiveClass(false));

        Assert.True(PillRules.Project(active: true).ActiveClass);
        Assert.True(PillRules.Project(active: true, onClick: () => { }).ActiveClass);
        Assert.False(PillRules.Project(active: false, onClick: () => { }).ActiveClass);
    }

    [Fact]
    public void T1033InteractiveClassOnlyBelongsToButtonBranch()
    {
        Assert.True(PillRules.InteractiveClass(true));
        Assert.False(PillRules.InteractiveClass(false));
        Assert.False(PillRules.Project().InteractiveClass);
        Assert.True(PillRules.Project(onClick: () => { }).InteractiveClass);
    }

    [Fact]
    public void T1034CustomClassIgnoresNullAndEmptyButKeepsWhitespace()
    {
        Assert.False(PillRules.UseCustomClass(null));
        Assert.False(PillRules.UseCustomClass(string.Empty));
        Assert.True(PillRules.UseCustomClass("extra"));
        Assert.True(PillRules.UseCustomClass(" "));
        Assert.False(PillRules.Project().CustomClass);
        Assert.True(PillRules.Project(className: " ").CustomClass);
    }

    [Fact]
    public void T1035ChildrenPresenceUsesNullCheck()
    {
        Assert.False(PillRules.HasChildren(null));
        Assert.True(PillRules.HasChildren("Label"));
        Assert.True(PillRules.HasChildren(string.Empty));
        Assert.False(PillRules.Project().HasChildren);
        Assert.True(PillRules.Project(children: string.Empty).HasChildren);
    }

    [Fact]
    public void T1036ProjectionCarriesAllInteractiveFlagsTogether()
    {
        var view = PillRules.Project(
            active: true,
            className: "layout",
            children: "Filter",
            onClick: () => { });

        Assert.Equal(PillKind.Button, view.Kind);
        Assert.Equal("button", view.ElementType);
        Assert.Equal("button", view.ButtonType);
        Assert.True(view.ActiveClass);
        Assert.True(view.InteractiveClass);
        Assert.True(view.CustomClass);
        Assert.True(view.HasChildren);
    }
}
