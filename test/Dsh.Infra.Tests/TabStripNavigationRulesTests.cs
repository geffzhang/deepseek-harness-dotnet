namespace Dsh.Infra.Tests;

public class TabStripNavigationRulesTests
{
    [Fact]
    public void T890LeftAndRightWrapAroundTheStrip()
    {
        Assert.Equal(2, TabStripNavigationRules.NextIndex(3, 0, "ArrowLeft"));
        Assert.Equal(0, TabStripNavigationRules.NextIndex(3, 2, "ArrowRight"));
        Assert.Equal(1, TabStripNavigationRules.NextIndex(3, 0, "ArrowRight"));
    }

    [Fact]
    public void T891HomeAndEndJumpToTheFixedEnds()
    {
        Assert.Equal(0, TabStripNavigationRules.NextIndex(3, 2, "Home"));
        Assert.Equal(2, TabStripNavigationRules.NextIndex(3, 0, "End"));
        Assert.Equal(0, TabStripNavigationRules.NextIndex(1, 0, "Home"));
        Assert.Equal(0, TabStripNavigationRules.NextIndex(1, 0, "End"));
    }

    [Fact]
    public void T892OnlyFourKeysAreConsumed()
    {
        Assert.True(TabStripNavigationRules.Consumes("ArrowLeft"));
        Assert.True(TabStripNavigationRules.Consumes("ArrowRight"));
        Assert.True(TabStripNavigationRules.Consumes("Home"));
        Assert.True(TabStripNavigationRules.Consumes("End"));
        Assert.False(TabStripNavigationRules.Consumes("Tab"));
        Assert.False(TabStripNavigationRules.Consumes("ArrowUp"));
        Assert.False(TabStripNavigationRules.Consumes("ArrowDown"));
        Assert.False(TabStripNavigationRules.Consumes(null));
        Assert.Null(TabStripNavigationRules.NextIndex(3, 1, "Tab"));
    }

    [Fact]
    public void T893EmptyStripHasNoLandingEvenForHome()
    {
        Assert.Null(TabStripNavigationRules.NextIndex(0, 0, "Home"));
        Assert.Null(TabStripNavigationRules.NextIndex(0, 0, "ArrowRight"));
    }
}
