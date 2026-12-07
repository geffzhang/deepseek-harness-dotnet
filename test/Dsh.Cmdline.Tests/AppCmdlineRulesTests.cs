namespace Dsh.Cmdline.Tests;

public sealed class AppCmdlineRulesTests
{
    private sealed record CommanderLike(string Code, int ExitCode) : ICommanderErrorLike;

    private sealed record OtherError(string Code, int ExitCode);

    [Fact]
    public void T513ArgumentSnapshotIsACopyAndNotWritable()
    {
        var args = new List<string> { "--resume", "abc" };
        var snapshot = AppCmdlineRules.SnapshotArgs(args);

        args.Add("late");
        args[0] = "--changed";

        Assert.Equal(["--resume", "abc"], snapshot);
        Assert.IsAssignableFrom<IReadOnlyList<string>>(snapshot);
        Assert.False(snapshot is IList<string> list && !list.IsReadOnly);
    }

    [Fact]
    public void T514CommanderErrorsAreDetectedStructurally()
    {
        Assert.True(AppCmdlineRules.IsCommanderError(new CommanderLike("commander.help", 0)));
        Assert.True(AppCmdlineRules.IsCommanderError(new CommanderLike("commander.parse", 1)));
        Assert.False(AppCmdlineRules.IsCommanderError(new CommanderLike("other.help", 0)));
        Assert.False(AppCmdlineRules.IsCommanderError(new OtherError("commander.help", 0)));
        Assert.False(AppCmdlineRules.IsCommanderError("commander.help"));
        Assert.False(AppCmdlineRules.IsCommanderError(null));
    }

    [Fact]
    public void T515ActionDetectionWalksTheWholeTree()
    {
        var root = new CommandNode();
        var child = new CommandNode();
        var grandchild = new CommandNode { HasActionHandler = true };
        child.Commands.Add(grandchild);
        root.Commands.Add(child);

        Assert.True(AppCmdlineRules.HasAction(root));
        Assert.False(AppCmdlineRules.HasAction(new CommandNode()));
    }

    [Fact]
    public void T516ExitAndOutputConfigurationReachesRegisteredSubcommands()
    {
        var root = new CommandNode();
        var child = new CommandNode();
        var grandchild = new CommandNode();
        child.Commands.Add(grandchild);
        root.Commands.Add(child);

        AppCmdlineRules.ConfigureExitAndOutput(root);

        Assert.True(root.ExitOverridden && root.OutputRouted);
        Assert.True(child.ExitOverridden && child.OutputRouted);
        Assert.True(grandchild.ExitOverridden && grandchild.OutputRouted);
    }
}
