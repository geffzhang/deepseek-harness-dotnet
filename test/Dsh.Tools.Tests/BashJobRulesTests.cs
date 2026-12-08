namespace Dsh.Tools.Tests;

using Dsh.Session;

public sealed class BashJobRulesTests
{
    [Fact]
    public void T705KilledProcessKeepsKilledStatusAndSignalDetail()
    {
        var withSignal = BashJobRules.ProcessOutcome(
            new BashProcessFacts(ShellProcessStatus.Killed, "SIGTERM", null));
        Assert.Equal("killed", withSignal.Status);
        Assert.Equal("signal: SIGTERM", withSignal.Detail);

        var beforeExit = BashJobRules.ProcessOutcome(
            new BashProcessFacts(ShellProcessStatus.Killed, null, null));
        Assert.Equal("killed", beforeExit.Status);
        Assert.Equal("killed before exit", beforeExit.Detail);
    }

    [Fact]
    public void T706CompletedProcessReportsExitCodeAsDetail()
    {
        Assert.Equal(new BashJobOutcome("completed", "exit code: 0"),
            BashJobRules.ProcessOutcome(new BashProcessFacts(ShellProcessStatus.Completed, null, 0)));
        Assert.Equal(new BashJobOutcome("completed", "exit code: 7"),
            BashJobRules.ProcessOutcome(new BashProcessFacts(ShellProcessStatus.Completed, null, 7)));
        Assert.Equal(new BashJobOutcome("completed", "exit code: 0"),
            BashJobRules.ProcessOutcome(new BashProcessFacts(ShellProcessStatus.Running, null, null)));
    }

    [Fact]
    public void T707SandboxNotesJoinTerminalDetailInFixedOrder()
    {
        var denied = new BashSandboxFacts(SandboxMode.ReadOnly, Denied: true, RunnerFailed: false);
        var plain = BashJobRules.ProcessOutcome(
            new BashProcessFacts(ShellProcessStatus.Completed, null, 1, denied));
        Assert.Equal("completed", plain.Status);
        Assert.EndsWith("exit code: 1; [sandbox: file access denied under read-only mode]", plain.Detail, StringComparison.Ordinal);

        var escalated = BashJobRules.ProcessOutcome(
            new BashProcessFacts(ShellProcessStatus.Completed, null, 1, denied),
            [SandboxMode.WorkspaceWrite]);
        Assert.Contains("[sandbox: escalation available", escalated.Detail, StringComparison.Ordinal);

        var runnerFailed = new BashSandboxFacts(SandboxMode.WorkspaceWrite, Denied: true, RunnerFailed: true);
        var failed = BashJobRules.ProcessOutcome(
            new BashProcessFacts(ShellProcessStatus.Killed, "SIGKILL", null, runnerFailed),
            [SandboxMode.DangerFullAccess]);
        Assert.Equal("killed", failed.Status);
        Assert.StartsWith("signal: SIGKILL;", failed.Detail, StringComparison.Ordinal);
        Assert.Contains("sandbox runner itself failed under workspace-write mode", failed.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("file access denied", failed.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void T708SourcesAreLazyAndStdoutComesFirst()
    {
        ObservedBashStreams? live = null;
        var sources = BashJobRules.ProcessSources(() => live);

        Assert.Equal(["stdout", "stderr"], sources.Select(source => source.Channel));
        Assert.Equal(new BashStreamRead(string.Empty, 17, false), sources[0].Read(17));
        Assert.Equal(new BashStreamRead(string.Empty, 99, false), sources[1].Read(99));

        live = new ObservedBashStreams(
            fromByte => new BashStreamRead("out:" + fromByte, fromByte + 4, false),
            fromByte => new BashStreamRead("err:" + fromByte, fromByte + 8, true));
        Assert.Equal(new BashStreamRead("out:3", 7, false), sources[0].Read(3));
        Assert.Equal(new BashStreamRead("err:5", 13, true), sources[1].Read(5));
    }
}
