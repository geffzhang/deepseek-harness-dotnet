namespace Dsh.Infra.Tests;

public class SegmentedNavigationRulesTests
{
    private static readonly SegmentedOption[] Three =
    [
        new("catalog"), new("custom"), new("import"),
    ];

    [Fact]
    public void T885OnlySixWalkKeysAreRecognized()
    {
        Assert.True(SegmentedNavigationRules.IsWalkKey("ArrowLeft"));
        Assert.True(SegmentedNavigationRules.IsWalkKey("ArrowRight"));
        Assert.True(SegmentedNavigationRules.IsWalkKey("ArrowUp"));
        Assert.True(SegmentedNavigationRules.IsWalkKey("ArrowDown"));
        Assert.True(SegmentedNavigationRules.IsWalkKey("Home"));
        Assert.True(SegmentedNavigationRules.IsWalkKey("End"));
        Assert.False(SegmentedNavigationRules.IsWalkKey("Enter"));
        Assert.False(SegmentedNavigationRules.IsWalkKey("a"));
        Assert.False(SegmentedNavigationRules.IsWalkKey(null));
    }

    [Fact]
    public void T886ArrowsStepAndWrapAtEitherEnd()
    {
        Assert.Equal("custom", SegmentedNavigationRules.Walk(Three, 0, SegmentedWalkKey.ArrowRight));
        Assert.Equal("import", SegmentedNavigationRules.Walk(Three, 0, SegmentedWalkKey.ArrowLeft));
        Assert.Equal("catalog", SegmentedNavigationRules.Walk(Three, 2, SegmentedWalkKey.ArrowRight));
        Assert.Equal("import", SegmentedNavigationRules.Walk(Three, 0, SegmentedWalkKey.ArrowUp));
        Assert.Equal("catalog", SegmentedNavigationRules.Walk(Three, 2, SegmentedWalkKey.ArrowDown));
    }

    [Fact]
    public void T887HomeAndEndLandOnFirstAndLastEnabledOption()
    {
        var options = new[]
        {
            new SegmentedOption("catalog", Disabled: true),
            new SegmentedOption("custom"),
            new SegmentedOption("import"),
        };
        Assert.Equal("custom", SegmentedNavigationRules.Walk(options, 2, SegmentedWalkKey.Home));
        Assert.Equal("import", SegmentedNavigationRules.Walk(options, 0, SegmentedWalkKey.End));
    }

    [Fact]
    public void T888DisabledOptionsAreSkippedWhileWalking()
    {
        var options = new[]
        {
            new SegmentedOption("catalog"),
            new SegmentedOption("custom", Disabled: true),
            new SegmentedOption("import"),
        };
        Assert.Equal("import", SegmentedNavigationRules.Walk(options, 0, SegmentedWalkKey.ArrowRight));
        Assert.Equal("import", SegmentedNavigationRules.Walk(options, 0, SegmentedWalkKey.End));
        Assert.Equal("catalog", SegmentedNavigationRules.Walk(options, 2, SegmentedWalkKey.ArrowLeft));
    }

    [Fact]
    public void T889SingleEnabledOrEmptyListHasNoDifferentLanding()
    {
        var singleEnabled = new[]
        {
            new SegmentedOption("catalog", Disabled: true),
            new SegmentedOption("custom"),
            new SegmentedOption("import", Disabled: true),
        };
        // 方向键绕一圈也找不到「另一个」可用项，上游返回 undefined，不触发 onChange。
        Assert.Null(SegmentedNavigationRules.WalkIndex(singleEnabled, 1, SegmentedWalkKey.ArrowRight));
        Assert.Equal(1, SegmentedNavigationRules.WalkIndex(singleEnabled, 1, SegmentedWalkKey.Home));
        Assert.Equal(1, SegmentedNavigationRules.WalkIndex(singleEnabled, 1, SegmentedWalkKey.End));

        var allDisabled = new[]
        {
            new SegmentedOption("a", Disabled: true),
            new SegmentedOption("b", Disabled: true),
        };
        Assert.Null(SegmentedNavigationRules.Walk(allDisabled, 0, SegmentedWalkKey.Home));
        Assert.Null(SegmentedNavigationRules.Walk(allDisabled, 0, SegmentedWalkKey.ArrowRight));
        Assert.Null(SegmentedNavigationRules.Walk([], 0, SegmentedWalkKey.End));
    }
}
