namespace Dsh.Tools;

using Dsh.Sandbox;
using Dsh.Session;

/// <summary>bash 工具给模型看的文本渲染纯规则。</summary>
public static class ToolBashRenderRules
{
    /// <summary>stdout、可选 stderr 段、最后退出状态；非零退出是结果不是错误。</summary>
    public static string RenderResult(
        BashRenderResult result,
        IReadOnlyList<SandboxMode>? escalationModes = null,
        string? stopped = null,
        BashSandboxFacts? sandbox = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        var body = StreamText(result.Stdout);
        var error = StreamText(result.Stderr);
        if (error.Length > 0)
        {
            if (body.Length > 0 && !body.EndsWith('\n')) body += "\n";
            body += "[stderr]\n" + error;
        }
        if (body.Length == 0) body = "(no output)";

        var markers = new List<string>();
        if (sandbox is { Denied: true })
        {
            markers.Add(EscalationRules.DenialMarker(sandbox.Mode));
            if (escalationModes is { Count: > 0 })
                markers.Add(EscalationRules.HintMarker("command"));
        }
        if (result.TimedOut) markers.Add($"[timed out after {result.TimeoutMs}ms]");
        if (stopped is not null) markers.Add($"[stopped: {stopped}]");
        if (result.Signal is not null) markers.Add($"[killed by signal: {result.Signal}]");
        else if (result.ExitCode != 0) markers.Add($"[exit code: {result.ExitCode}]");

        if (markers.Count == 0) return body;
        if (!body.EndsWith('\n')) body += "\n";
        return body + string.Join('\n', markers);
    }

    /// <summary>前台调用停止等待后，输出已消费部分与后台交接指引。</summary>
    public static string RenderPromoted(PromotedBashCall promoted)
    {
        ArgumentNullException.ThrowIfNull(promoted);
        var body = promoted.Output.Length > 0
            ? promoted.Output.EndsWith('\n') ? promoted.Output : promoted.Output + "\n"
            : string.Empty;
        return body
            + $"[still running after {promoted.TimeoutMs}ms; moved to background job {promoted.JobId}]\n"
            + "The command keeps running in the background. You will be notified when it finishes; "
            + "read newer output with job_output, stop it with job_kill.";
    }

    /// <summary>一次消费型 job_output 读取：丢数据通知与沙箱通知按固定顺序追加。</summary>
    public static string RenderJobRead(
        string delta,
        bool lossy,
        IReadOnlyList<string> spillPaths,
        BashSandboxFacts? sandbox = null,
        IReadOnlyList<SandboxMode>? escalationModes = null)
    {
        ArgumentNullException.ThrowIfNull(delta);
        ArgumentNullException.ThrowIfNull(spillPaths);
        var notices = new List<string>();
        if (lossy)
        {
            var full = spillPaths.Count > 0
                ? string.Join(", ", spillPaths)
                : "(unavailable)";
            notices.Add($"[some output was dropped from memory; full output: {full}]");
        }
        if (sandbox is { RunnerFailed: true })
        {
            notices.Add($"[sandbox: the sandbox runner itself failed under {SandboxModes.ToWire(sandbox.Mode)} mode"
                + " — the command did not run; this is a sandbox problem, not a command failure]");
        }
        else if (sandbox is { Denied: true })
        {
            notices.Add(EscalationRules.DenialMarker(sandbox.Mode));
            if (escalationModes is { Count: > 0 })
                notices.Add(EscalationRules.HintMarker("command"));
        }
        if (notices.Count == 0) return delta;
        return delta + (delta.Length > 0 && !delta.EndsWith('\n') ? "\n" : "")
            + string.Join('\n', notices);
    }

    private static string StreamText(BashRenderOutput output)
    {
        if (!output.Truncated) return output.Text;
        var spill = output.SpillPath ?? "(unavailable)";
        return output.Text + $"\n[output truncated; full output: {spill}]";
    }
}

/// <summary>渲染所需的一段输出；spillPath 是上游 CollectedOutput 的第四字段。</summary>
public sealed record BashRenderOutput(string Text, bool Truncated, string? SpillPath = null);

/// <summary>前台运行结果的最小渲染形状。</summary>
public sealed record BashRenderResult(
    int? ExitCode,
    string? Signal,
    bool TimedOut,
    long TimeoutMs,
    BashRenderOutput Stdout,
    BashRenderOutput Stderr);

/// <summary>执行侧报告的沙箱事实（不借宿主执行进程）。</summary>
public sealed record BashSandboxFacts(SandboxMode Mode, bool Denied, bool RunnerFailed);

/// <summary>已从前台晋升为后台作业的一次调用。</summary>
public sealed record PromotedBashCall(string JobId, long TimeoutMs, string Output);
