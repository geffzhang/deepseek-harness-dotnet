namespace Dsh.Infra.Tests;

public class FoldToggleRulesTests
{
    [Fact]
    public void T966ButtonTypeIsAlwaysButton()
    {
        Assert.Equal("button", FoldToggleRules.ButtonType);
    }

    [Fact]
    public void T967AriaExpandedUsesDomBooleanStrings()
    {
        Assert.Equal("true", FoldToggleRules.AriaExpanded(true));
        Assert.Equal("false", FoldToggleRules.AriaExpanded(false));
    }

    [Fact]
    public void T968AriaLabelBranchesWithoutCallingExpansionFactoryWhenExpanded()
    {
        Assert.Equal(
            "collapse-aria",
            FoldToggleRules.AriaLabel(true, 7, "collapse-aria", _ => "wrong-aria"));

        Assert.Equal(
            "expand-aria:7",
            FoldToggleRules.AriaLabel(
                false,
                7,
                "wrong-collapse-aria",
                hidden => $"expand-aria:{hidden}"));
    }

    [Fact]
    public void T969VisibleTextBranchesWithoutCallingExpansionFactoryWhenExpanded()
    {
        Assert.Equal(
            "collapse",
            FoldToggleRules.Text(true, 7, "collapse", _ => "wrong-text"));

        Assert.Equal(
            "expand:7",
            FoldToggleRules.Text(false, 7, "wrong-collapse-text", hidden => $"expand:{hidden}"));
    }

    [Fact]
    public void T970AriaAndTextKeepSeparateCopySourcesInTheSameBranch()
    {
        var aria = FoldToggleRules.AriaLabel(false, 3, "aria-collapse", hidden => $"aria-expand({hidden})");
        var text = FoldToggleRules.Text(false, 3, "text-collapse", hidden => $"text-expand({hidden})");

        Assert.Equal("aria-expand(3)", aria);
        Assert.Equal("text-expand(3)", text);

        Assert.Equal(
            "aria-collapse",
            FoldToggleRules.AriaLabel(true, 3, "aria-collapse", hidden => $"aria-expand({hidden})"));
        Assert.Equal(
            "text-collapse",
            FoldToggleRules.Text(true, 3, "text-collapse", hidden => $"text-expand({hidden})"));
    }
}
