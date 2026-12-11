namespace Dsh.Infra.Tests;

public class MenuGroupRulesTests
{
    [Fact]
    public void T1052SectionRoleAndDataAttributesAreFixed()
    {
        Assert.Equal("group", MenuGroupRules.SectionRole);
        Assert.Equal("data-menu-group", MenuGroupRules.DataGroup);
        Assert.Equal("data-menu-group-start", MenuGroupRules.DataStart);
        Assert.Equal("data-menu-group-heading", MenuGroupRules.DataHeading);
    }

    [Fact]
    public void T1053SentinelIsAriaHiddenAndIdIsInstanceOwned()
    {
        Assert.True(MenuGroupRules.SentinelAriaHidden);
        Assert.True(MenuGroupRules.InstanceOwnedId);

        var view = MenuGroupRules.Project("Group", "heading-1");
        Assert.True(view.SentinelAriaHidden);
        Assert.True(view.InstanceOwnedId);
    }

    [Fact]
    public void T1054AriaLabelledByPointsToTheSameHeadingId()
    {
        Assert.Equal("heading-7", MenuGroupRules.AriaLabelledBy("heading-7"));

        var view = MenuGroupRules.Project("Group", "heading-7");
        Assert.Equal("heading-7", view.AriaLabelledBy);
    }

    [Fact]
    public void T1055HeadingLabelPassesThrough()
    {
        Assert.Equal("Preferences", MenuGroupRules.HeadingText("Preferences"));
        Assert.Equal("偏好设置", MenuGroupRules.HeadingText("偏好设置"));
        Assert.Equal("Preferences", MenuGroupRules.Project("Preferences", "id").HeadingText);
    }

    [Fact]
    public void T1056ChildrenPresenceUsesNullCheck()
    {
        Assert.False(MenuGroupRules.HasChildren(null));
        Assert.True(MenuGroupRules.HasChildren("row"));
        Assert.True(MenuGroupRules.HasChildren(string.Empty));
        Assert.False(MenuGroupRules.Project("Group", "id").HasChildren);
        Assert.True(MenuGroupRules.Project("Group", "id", string.Empty).HasChildren);
    }

    [Fact]
    public void T1057ProjectionCarriesAllStructuralFields()
    {
        var view = MenuGroupRules.Project("Group", "heading-9", "rows");

        Assert.Equal("group", view.SectionRole);
        Assert.Equal("heading-9", view.AriaLabelledBy);
        Assert.Equal("data-menu-group", view.DataGroup);
        Assert.Equal("data-menu-group-start", view.DataStart);
        Assert.Equal("data-menu-group-heading", view.DataHeading);
        Assert.Equal("Group", view.HeadingText);
        Assert.True(view.HasChildren);
    }

    [Fact]
    public void T1058DifferentHeadingIdsStayDistinct()
    {
        var first = MenuGroupRules.Project("A", "id-a");
        var second = MenuGroupRules.Project("B", "id-b");

        Assert.NotEqual(first.AriaLabelledBy, second.AriaLabelledBy);
    }
}
