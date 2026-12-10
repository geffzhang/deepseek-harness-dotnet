namespace Dsh.Infra.Tests;

public class ConfigFieldRulesTests
{
    [Fact]
    public void T950ChoicesWinOverSecretAndSecretWinsOverTextarea()
    {
        Assert.Equal(
            ConfigControlKind.Select,
            ConfigFieldRules.ControlKind(["a"], secret: true));
        Assert.Equal(
            ConfigControlKind.Password,
            ConfigFieldRules.ControlKind([], secret: true));
        Assert.Equal(
            ConfigControlKind.Text,
            ConfigFieldRules.ControlKind([], secret: false));
    }

    [Fact]
    public void T951EmptySelectValueResetsInsteadOfSettingInheritedText()
    {
        Assert.Equal(ConfigFieldChange.Reset, ConfigFieldRules.SelectChange(string.Empty));
        Assert.Equal(ConfigFieldChange.Set, ConfigFieldRules.SelectChange("inherited"));
        Assert.Equal(ConfigFieldChange.Set, ConfigFieldRules.SelectChange(" "));
    }

    [Fact]
    public void T952TextareaRowsCountSplitSegmentsAndClampToEight()
    {
        Assert.Equal(1, ConfigFieldRules.TextRows(string.Empty));
        Assert.Equal(1, ConfigFieldRules.TextRows("one"));
        Assert.Equal(2, ConfigFieldRules.TextRows("one\n"));
        Assert.Equal(2, ConfigFieldRules.TextRows("one\r\ntwo"));
        Assert.Equal(3, ConfigFieldRules.TextRows("one\ntwo\nthree"));

        var eight = string.Join('\n', Enumerable.Range(1, 8).Select(index => index.ToString()));
        var nine = string.Join('\n', Enumerable.Range(1, 9).Select(index => index.ToString()));
        Assert.Equal(8, ConfigFieldRules.TextRows(eight));
        Assert.Equal(8, ConfigFieldRules.TextRows(nine));
    }

    [Fact]
    public void T953ResetButtonFollowsUserOverride()
    {
        Assert.False(ConfigFieldRules.ResetVisible(overridden: false));
        Assert.True(ConfigFieldRules.ResetVisible(overridden: true));
    }
}
