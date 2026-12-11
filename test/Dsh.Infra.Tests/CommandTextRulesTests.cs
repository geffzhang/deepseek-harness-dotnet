namespace Dsh.Infra.Tests;

public class CommandTextRulesTests
{
    [Fact]
    public void T1081OverflowUsesStrictGreaterThan()
    {
        Assert.True(CommandTextRules.Overflow(101, 100));
        Assert.False(CommandTextRules.Overflow(100, 100));
        Assert.False(CommandTextRules.Overflow(99, 100));
    }

    [Fact]
    public void T1082FittingTextHasNoTabStopOrAria()
    {
        var view = CommandTextRules.Project("short", "Command", 80, 100);

        Assert.False(view.Overflow);
        Assert.Null(view.TabIndex);
        Assert.Null(view.Role);
        Assert.Null(view.AriaLabel);
    }

    [Fact]
    public void T1083OverflowAddsFocusAndName()
    {
        var view = CommandTextRules.Project("very long command", "Command args", 200, 100);

        Assert.True(view.Overflow);
        Assert.Equal((int?)CommandTextRules.OverflowTabIndex, view.TabIndex);
        Assert.Equal(CommandTextRules.OverflowRole, view.Role);
        Assert.Equal("Command args", view.AriaLabel);
    }

    [Fact]
    public void T1084DataMarkerIsAlwaysPresent()
    {
        Assert.Equal("data-command-text", CommandTextRules.DataCommandText);
        Assert.Equal(CommandTextRules.DataCommandText, CommandTextRules.Project("short", "label").DataCommandText);
    }

    [Fact]
    public void T1085TextPassesThroughWithoutTruncation()
    {
        Assert.Equal("args", CommandTextRules.Text("args"));
        Assert.Equal(" ", CommandTextRules.Text(" "));
        Assert.Equal("很长", CommandTextRules.Project("很长", "label", 1, 0).Text);
    }

    [Fact]
    public void T1086CustomClassIgnoresNullAndEmptyButKeepsWhitespace()
    {
        Assert.False(CommandTextRules.UseCustomClass(null));
        Assert.False(CommandTextRules.UseCustomClass(string.Empty));
        Assert.True(CommandTextRules.UseCustomClass("extra"));
        Assert.True(CommandTextRules.UseCustomClass(" "));
        Assert.False(CommandTextRules.Project("x", "label").CustomClass);
        Assert.True(CommandTextRules.Project("x", "label", 0, 0, " ").CustomClass);
    }

    [Fact]
    public void T1087AllOverflowFlagsMoveTogether()
    {
        var view = CommandTextRules.Project("cmd", "Command", 101, 100, "layout");

        Assert.True(view.Overflow);
        Assert.Equal((int?)0, view.TabIndex);
        Assert.Equal("group", view.Role);
        Assert.Equal("Command", view.AriaLabel);
        Assert.True(view.CustomClass);
    }
}
