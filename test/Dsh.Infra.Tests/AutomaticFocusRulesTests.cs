namespace Dsh.Infra.Tests;

public class AutomaticFocusRulesTests
{
    [Fact]
    public void T826OnlyUnmodifiedNavigationKeysReleaseTheMark()
    {
        var rules = new AutomaticFocusRules();
        Assert.Equal(
            new HashSet<string>(StringComparer.Ordinal)
            {
                "Tab", "ArrowUp", "ArrowDown", "ArrowLeft", "ArrowRight", "Home", "End",
            },
            rules.Navigation);

        foreach (var key in rules.Navigation)
        {
            rules.Focus("field");
            rules.KeyDown("field", key);
            Assert.False(rules.IsMarked("field"));
        }

        rules.Focus("field");
        rules.KeyDown("field", "Enter");
        Assert.True(rules.IsMarked("field"));
        rules.KeyDown("field", "Tab", isComposing: true);
        rules.KeyDown("field", "Tab", ctrl: true);
        rules.KeyDown("field", "Tab", alt: true);
        rules.KeyDown("field", "Tab", meta: true);
        Assert.True(rules.IsMarked("field"));
    }

    [Fact]
    public void T827BlurReleasesOnlyItsOwnElement()
    {
        var rules = new AutomaticFocusRules();
        rules.Focus("first");
        rules.Focus("second");
        Assert.True(rules.IsMarked("first"));
        Assert.True(rules.IsMarked("second"));
        rules.Blur("second");
        Assert.True(rules.IsMarked("first"));
        Assert.False(rules.IsMarked("second"));
    }

    [Fact]
    public void T828RefocusReplacesThePreviousReleaseAndFailureReclaims()
    {
        var rules = new AutomaticFocusRules();
        rules.Focus("field");
        rules.Focus("field");
        Assert.True(rules.IsMarked("field"));
        rules.KeyDown("field", "Tab");
        Assert.False(rules.IsMarked("field"));

        rules.Focus("field", focusSucceeds: false);
        Assert.False(rules.IsMarked("field"));
        rules.KeyDown("field", "Tab");
        Assert.False(rules.IsMarked("field"));
    }

    [Fact]
    public void T829ReleasedMarkStaysReleasedAcrossLaterEvents()
    {
        var rules = new AutomaticFocusRules();
        rules.Focus("field");
        rules.Blur("field");
        rules.Blur("field");
        rules.KeyDown("field", "Tab");
        Assert.False(rules.IsMarked("field"));
    }
}
