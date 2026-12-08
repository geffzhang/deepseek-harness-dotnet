namespace Dsh.Tools;

using Dsh.Sandbox;
using Dsh.Session;

/// <summary>后台 bash 进程的结算与惰性输出源纯规则。</summary>
public static class BashJobRules
{
    /// <summary>被杀仍是 killed；其它状态都是 completed，非零退出是结果不是失败。</summary>
    public static BashJobOutcome ProcessOutcome(
        BashProcessFacts process,
        IReadOnlyList<SandboxMode>? escalationModes = null)
    {
        ArgumentNullException.ThrowIfNull(process);
        var outcome = process.Status == ShellProcessStatus.Killed
            ? new BashJobOutcome("killed",
                process.Signal is not null ? $"signal: {process.Signal}" : "killed before exit")
            : new BashJobOutcome("completed", $"exit code: {process.ExitCode ?? 0}");

        var notes = SandboxNotes(process.Sandbox, escalationModes);
        return notes.Count == 0
            ? outcome
            : outcome with { Detail = outcome.Detail + "; " + string.Join(' ', notes) };
    }

    /// <summary>stdout 在先、stderr 在后；spawn 之前读取不推进模型游标。</summary>
    public static IReadOnlyList<BashOutputSource> ProcessSources(Func<ObservedBashStreams?> observe)
    {
        ArgumentNullException.ThrowIfNull(observe);
        return
        [
            new BashOutputSource("stdout", fromByte => Read(observe(), "stdout", fromByte)),
            new BashOutputSource("stderr", fromByte => Read(observe(), "stderr", fromByte)),
        ];
    }

    private static BashStreamRead Read(ObservedBashStreams? live, string channel, long fromByte) =>
        live is null
            ? new BashStreamRead(string.Empty, fromByte, false)
            : channel == "stdout" ? live.Stdout(fromByte) : live.Stderr(fromByte);

    private static IReadOnlyList<string> SandboxNotes(
        BashSandboxFacts? sandbox,
        IReadOnlyList<SandboxMode>? escalationModes)
    {
        if (sandbox is { RunnerFailed: true })
        {
            return
            [
                $"[sandbox: the sandbox runner itself failed under {SandboxModes.ToWire(sandbox.Mode)} mode"
                + " — the command did not run; this is a sandbox problem, not a command failure]",
            ];
        }
        if (sandbox is { Denied: true })
        {
            var notes = new List<string> { EscalationRules.DenialMarker(sandbox.Mode) };
            if (escalationModes is { Count: > 0 })
                notes.Add(EscalationRules.HintMarker("command"));
            return notes;
        }
        return [];
    }
}

/// <summary>已结算后台进程的最小形状。</summary>
public sealed record BashProcessFacts(
    ShellProcessStatus Status,
    string? Signal,
    int? ExitCode,
    BashSandboxFacts? Sandbox = null);

/// <summary>generic-job 的终态。</summary>
public sealed record BashJobOutcome(string Status, string Detail);

/// <summary>观测到的两条非消费流。</summary>
public sealed record ObservedBashStreams(
    Func<long, BashStreamRead> Stdout,
    Func<long, BashStreamRead> Stderr);

/// <summary>一次拉流读取。</summary>
public sealed record BashStreamRead(string Text, long NextOffset, bool Lossy);

/// <summary>注册到 jobs 的一条输出源。</summary>
public sealed record BashOutputSource(string Channel, Func<long, BashStreamRead> Read);
