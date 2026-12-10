namespace Dsh.Infra.Tests;

public class CheckboxRulesTests
{
    [Fact]
    public void T1023WrapperAndInputTypesAreFixed()
    {
        Assert.Equal("label", CheckboxRules.WrapperElement);
        Assert.Equal("checkbox", CheckboxRules.InputType);
    }

    [Fact]
    public void T1024CheckedAndRequestedCheckedPassThrough()
    {
        Assert.True(CheckboxRules.Checked(true));
        Assert.False(CheckboxRules.Checked(false));
        Assert.True(CheckboxRules.RequestedChecked(true));
        Assert.False(CheckboxRules.RequestedChecked(false));
    }

    [Fact]
    public void T1025DisabledDefaultsToFalse()
    {
        Assert.False(CheckboxRules.Disabled());
        Assert.False(CheckboxRules.Disabled(disabled: false));
        Assert.True(CheckboxRules.Disabled(disabled: true));
    }

    [Fact]
    public void T1026TitlePresenceUsesNullCheckNotEmptyCheck()
    {
        Assert.False(CheckboxRules.TitlePresent(null));
        Assert.True(CheckboxRules.TitlePresent(string.Empty));
        Assert.True(CheckboxRules.TitlePresent("locked while saving"));
    }

    [Fact]
    public void T1027CustomClassIgnoresNullAndEmptyButKeepsWhitespace()
    {
        Assert.False(CheckboxRules.UseCustomClass(null));
        Assert.False(CheckboxRules.UseCustomClass(string.Empty));
        Assert.True(CheckboxRules.UseCustomClass("extra"));
        Assert.True(CheckboxRules.UseCustomClass(" "));
    }

    [Fact]
    public void T1028LabelTextPassesThrough()
    {
        Assert.Equal("Accept risk", CheckboxRules.Label("Accept risk"));
        Assert.Equal("确认风险", CheckboxRules.Label("确认风险"));
    }

    [Fact]
    public void T1029ProjectionCarriesAllFlagsTogether()
    {
        var view = CheckboxRules.Project(
            isChecked: true,
            label: "Accept",
            disabled: true,
            title: string.Empty,
            className: "layout");

        Assert.Equal("label", view.WrapperElement);
        Assert.Equal("checkbox", view.InputType);
        Assert.True(view.Checked);
        Assert.True(view.Disabled);
        Assert.True(view.TitlePresent);
        Assert.True(view.CustomClass);
        Assert.Equal("Accept", view.Label);

        var plain = CheckboxRules.Project(isChecked: false, label: "Plain");
        Assert.False(plain.Disabled);
        Assert.False(plain.TitlePresent);
        Assert.False(plain.CustomClass);
    }
}
