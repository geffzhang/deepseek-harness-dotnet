namespace Dsh.Tools.Tests;

using Dsh.Session;

public sealed class ToolBashRenderRulesTests
{
    private static BashRenderResult Result(
        string stdout = "",
        string stderr = "",
        int? exitCode = 0,
        string? signal = null,
        bool timedOut = false,
        bool stdoutTruncated = false,
        string? spillPath = null) =>
        new(
            exitCode,
            signal,
            timedOut,
            1000,
            new BashRenderOutput(stdout, stdoutTruncated, spillPath),
            new BashRenderOutput(stderr, false));

    [Fact]
    public void T701RendersStdoutStderrAndStatusMarkers()
    {
        Assert.Equal("[stderr]\nerr\n", ToolBashRenderRules.RenderResult(Result(stderr: "err\n")));
        Assert.Equal("out\n[stderr]\nerr", ToolBashRenderRules.RenderResult(Result("out", "err")));
        Assert.Equal("x\n[exit code: 7]", ToolBashRenderRules.RenderResult(Result("x", exitCode: 7)));
        Assert.Equal("(no output)\n[killed by signal: SIGKILL]",
            ToolBashRenderRules.RenderResult(Result(exitCode: null, signal: "SIGKILL")));
        Assert.Equal("(no output)\n[timed out after 1000ms]",
            ToolBashRenderRules.RenderResult(Result(timedOut: true)));
        Assert.Equal("(no output)\n[timed out after 1000ms]\n[killed by signal: SIGTERM]",
            ToolBashRenderRules.RenderResult(Result(exitCode: null, signal: "SIGTERM", timedOut: true)));
        Assert.Equal("(no output)\n[stopped: cancelled by the user]\n[killed by signal: SIGTERM]",
            ToolBashRenderRules.RenderResult(
                Result(exitCode: null, signal: "SIGTERM"),
                stopped: "cancelled by the user"));
        Assert.Equal("tail\n[output truncated; full output: (unavailable)]",
            ToolBashRenderRules.RenderResult(Result("tail", stdoutTruncated: true)));
        Assert.Equal("tail\n[output truncated; full output: /spill/out.log]",
            ToolBashRenderRules.RenderResult(Result("tail", stdoutTruncated: true, spillPath: "/spill/out.log")));
    }

    [Fact]
    public void T702DenialPrecedesExitAndHintOnlyWithAdvertisedEscalation()
    {
        var result = Result(stderr: "denied", exitCode: 1);
        var facts = new BashSandboxFacts(SandboxMode.ReadOnly, Denied: true, RunnerFailed: false);

        var plain = ToolBashRenderRules.RenderResult(result, sandbox: facts);
        Assert.EndsWith("[sandbox: file access denied under read-only mode]\n[exit code: 1]", plain, StringComparison.Ordinal);

        var escalated = ToolBashRenderRules.RenderResult(result, [SandboxMode.WorkspaceWrite], sandbox: facts);
        Assert.Contains("[sandbox: escalation available", escalated, StringComparison.Ordinal);

        var notDenied = ToolBashRenderRules.RenderResult(
            result,
            [SandboxMode.WorkspaceWrite],
            sandbox: facts with { Denied = false });
        Assert.DoesNotContain("[sandbox:", notDenied, StringComparison.Ordinal);
    }

    [Fact]
    public void T703PromotedCallKeepsConsumedOutputAndHandoffGuidance()
    {
        var withOutput = ToolBashRenderRules.RenderPromoted(new PromotedBashCall("job-1", 5000, "tail"));
        Assert.StartsWith("tail\n[still running after 5000ms; moved to background job job-1]\n", withOutput, StringComparison.Ordinal);
        Assert.EndsWith("read newer output with job_output, stop it with job_kill.", withOutput, StringComparison.Ordinal);

        var alreadyNewline = ToolBashRenderRules.RenderPromoted(new PromotedBashCall("job-2", 1, "line\n"));
        Assert.StartsWith("line\n[still running after 1ms; moved to background job job-2]", alreadyNewline, StringComparison.Ordinal);

        var empty = ToolBashRenderRules.RenderPromoted(new PromotedBashCall("job-3", 2, ""));
        Assert.StartsWith("[still running after 2ms; moved to background job job-3]", empty, StringComparison.Ordinal);
    }

    [Fact]
    public void T704JobReadNoticesLossDenialAndRunnerFailure()
    {
        Assert.Equal("out\n", ToolBashRenderRules.RenderJobRead("out\n", false, []));
        Assert.Equal("out\n[some output was dropped from memory; full output: /spill/out.log, /spill/err.log]",
            ToolBashRenderRules.RenderJobRead("out\n", true, ["/spill/out.log", "/spill/err.log"]));
        Assert.Equal("[some output was dropped from memory; full output: (unavailable)]",
            ToolBashRenderRules.RenderJobRead("", true, []));
        Assert.Equal("tail\n[some output was dropped from memory; full output: (unavailable)]",
            ToolBashRenderRules.RenderJobRead("tail", true, []));

        var denied = new BashSandboxFacts(SandboxMode.ReadOnly, Denied: true, RunnerFailed: false);
        Assert.Equal("tail\n[sandbox: file access denied under read-only mode]",
            ToolBashRenderRules.RenderJobRead("tail", false, [], denied));
        Assert.Contains("[sandbox: escalation available",
            ToolBashRenderRules.RenderJobRead("out\n", false, [], denied, [SandboxMode.WorkspaceWrite]), StringComparison.Ordinal);

        var runnerFailed = new BashSandboxFacts(SandboxMode.WorkspaceWrite, Denied: true, RunnerFailed: true);
        var text = ToolBashRenderRules.RenderJobRead("", false, [], runnerFailed, [SandboxMode.DangerFullAccess]);
        Assert.Contains("sandbox runner itself failed under workspace-write mode", text, StringComparison.Ordinal);
        Assert.DoesNotContain("file access denied", text, StringComparison.Ordinal);
    }
}
