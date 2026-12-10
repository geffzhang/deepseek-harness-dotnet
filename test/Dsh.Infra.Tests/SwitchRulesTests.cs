namespace Dsh.Infra.Tests;

public class SwitchRulesTests
{
    [Fact]
    public void T995ElementTypeAndRoleAreFixed()
    {
        Assert.Equal("button", SwitchRules.ElementType);
        Assert.Equal("switch", SwitchRules.Role);
        Assert.True(SwitchRules.ThumbVisible);
    }

    [Fact]
    public void T996AriaCheckedUsesDomBooleanStrings()
    {
        Assert.Equal("true", SwitchRules.AriaChecked(true));
        Assert.Equal("false", SwitchRules.AriaChecked(false));
    }

    [Fact]
    public void T997NextCheckedAlwaysRequestsTheOpposite()
    {
        Assert.True(SwitchRules.NextChecked(false));
        Assert.False(SwitchRules.NextChecked(true));
    }

    [Fact]
    public void T998DisabledGateSuppressesToggleRequest()
    {
        var blocked = SwitchRules.RequestToggle(current: true, disabled: true);
        Assert.False(blocked.Changed);
        Assert.Null(blocked.NextChecked);

        var fromOff = SwitchRules.RequestToggle(current: false, disabled: false);
        Assert.True(fromOff.Changed);
        Assert.True(fromOff.NextChecked);

        var fromOn = SwitchRules.RequestToggle(current: true, disabled: false);
        Assert.True(fromOn.Changed);
        Assert.False(fromOn.NextChecked);
    }

    [Fact]
    public void T999AriaLabelPassesCallerTextThrough()
    {
        Assert.Equal("Power", SwitchRules.AriaLabel("Power"));
        Assert.Equal("唤醒服务", SwitchRules.AriaLabel("唤醒服务"));
    }

    [Fact]
    public void T1000TitleTruthinessKeepsWhitespace()
    {
        Assert.False(SwitchRules.HasTitle(null));
        Assert.False(SwitchRules.HasTitle(string.Empty));
        Assert.True(SwitchRules.HasTitle("locked while saving"));
        Assert.True(SwitchRules.HasTitle(" "));
    }

    [Fact]
    public void T1001CustomClassTruthinessKeepsWhitespace()
    {
        Assert.False(SwitchRules.UseCustomClass(null));
        Assert.False(SwitchRules.UseCustomClass(string.Empty));
        Assert.True(SwitchRules.UseCustomClass("layout"));
        Assert.True(SwitchRules.UseCustomClass(" "));
    }
}
