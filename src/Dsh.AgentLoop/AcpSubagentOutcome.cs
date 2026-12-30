namespace Dsh.AgentLoop;

using Dsh.Sdk.Client;

/// <summary>ACP 子代理失败的阶段（上游 <c>subagent-acp/src/run.ts</c> 的 <c>AcpFailureStage</c>）。</summary>
public enum AcpFailureStage
{
    Initialize,
    NewSession,
    Prompt,
    Process,
    Teardown,
}

/// <summary>ACP 子代理失败的类别（上游 <c>AcpFailureCategory</c>）。</summary>
public enum AcpFailureCategory
{
    Protocol,
    Configuration,
    Transport,
    ProcessStart,
    ProcessExit,
    RemoteLimit,
    Unknown,
}

/// <summary>一次无人值守权限决策的**固定安全事实**（上游 <c>AcpPermissionDecision</c>）。</summary>
/// <remarks>工具标题与选项文案永不进入这里，只有白名单 <c>toolCall.kind</c> 与决策词。</remarks>
public sealed record AcpPermissionDecision(
    AcpSubagentPermissionPolicy Policy,
    string Request,
    string Decision);

/// <summary>ACP 子代理的启动/拆卸失败；消息只由结构化事实合成，原始原因留在 <see cref="Exception.InnerException"/>。</summary>
public sealed class AcpRunFailure(
    AcpFailureStage stage,
    AcpFailureCategory category,
    string? stopReason = null,
    int? exitCode = null,
    string? signal = null,
    Exception? cause = null)
    : Exception(AcpSubagentOutcome.FailureDiagnostic(stage, category, stopReason, exitCode, signal), cause)
{
    public AcpFailureStage Stage { get; } = stage;
    public AcpFailureCategory Category { get; } = category;
    public string? StopReason { get; } = stopReason;
    public int? ExitCode { get; } = exitCode;
    public string? Signal { get; } = signal;
}

/// <summary>
/// ACP 子代理的终局映射与固定安全诊断（上游 <c>subagent-acp/src/run.ts</c> 的
/// <c>acpStopReason</c>／<c>failureDiagnostic</c>／<c>permissionDiagnostic</c>／<c>terminalFailure</c>）。
/// </summary>
public static class AcpSubagentOutcome
{
    private static readonly HashSet<string> ToolKinds = new(StringComparer.Ordinal)
    {
        "read", "edit", "delete", "move", "search",
        "execute", "think", "fetch", "switch_mode", "other",
    };

    /// <summary>把 ACP 的 <c>StopReason</c> 映射到 harness 的停止原因；未知值一律是 <see cref="SubagentStopReason.Error"/>。</summary>
    public static SubagentStopReason StopReason(string? reason) => reason switch
    {
        "end_turn" => SubagentStopReason.Completed,
        "max_tokens" => SubagentStopReason.MaxTokens,
        "refusal" => SubagentStopReason.Refusal,
        "cancelled" => SubagentStopReason.Aborted,
        // max_turn_requests 表示孩子撞到回合预算、没有干净完成，绝不报成 completed。
        "max_turn_requests" => SubagentStopReason.Error,
        _ => SubagentStopReason.Error,
    };

    /// <summary>把未知工具类型收进封闭词表；未来值统一 <c>unknown</c>。</summary>
    public static string PermissionRequestKind(string? kind) =>
        kind is not null && ToolKinds.Contains(kind) ? kind : "unknown";

    /// <summary>由 provider 自有的结构化事实合成一行固定安全文案。</summary>
    public static string FailureDiagnostic(
        AcpFailureStage stage,
        AcpFailureCategory category,
        string? stopReason = null,
        int? exitCode = null,
        string? signal = null)
    {
        var fields = new List<string>
        {
            "provider: ACP",
            "stage: " + StageText(stage),
            "category: " + CategoryText(category),
        };
        if (stopReason is not null) fields.Add("stop reason: " + stopReason);
        if (exitCode is not null) fields.Add("exit code: " + exitCode.Value);
        if (signal is not null) fields.Add("signal: " + signal);
        return "Subagent failure (" + string.Join("; ", fields) + ")";
    }

    /// <summary>无人值守权限决策的固定事实行。</summary>
    public static string PermissionDiagnostic(AcpPermissionDecision permission) =>
        "ACP unattended decision (policy: " + PolicyText(permission.Policy)
        + "; request: " + permission.Request
        + "; decision: " + permission.Decision + ")";

    /// <summary>把失败行与最近一次权限决策拼成模型可见诊断（上游 <c>diagnosticText</c>）。</summary>
    public static string DiagnosticText(
        AcpFailureStage stage,
        AcpFailureCategory category,
        string? stopReason = null,
        int? exitCode = null,
        string? signal = null,
        AcpPermissionDecision? permission = null)
    {
        var failure = FailureDiagnostic(stage, category, stopReason, exitCode, signal);
        return permission is null ? failure : failure + "\n" + PermissionDiagnostic(permission);
    }

    /// <summary>映射一次远端终局原因所需的附加安全诊断（上游 <c>terminalFailure</c>）。</summary>
    public static string? TerminalFailure(string? reason, AcpPermissionDecision? permission) => reason switch
    {
        "end_turn" => null,
        "max_turn_requests" => DiagnosticText(
            AcpFailureStage.Prompt, AcpFailureCategory.RemoteLimit, "max_turn_requests", permission: permission),
        "max_tokens" or "refusal" or "cancelled" =>
            permission is null ? null : PermissionDiagnostic(permission),
        _ => DiagnosticText(
            AcpFailureStage.Prompt, AcpFailureCategory.Unknown, "unknown", permission: permission),
    };

    /// <summary>把启动前配置失败折叠成固定安全事实（上游 <c>acpConfigurationFailure</c>）。</summary>
    public static AcpRunFailure ConfigurationFailure(Exception cause) =>
        new(AcpFailureStage.Initialize, AcpFailureCategory.Configuration, cause: cause);

    /// <summary>把观察到进程退出事实的失败分类（上游 <c>startupFailure</c> 与 catch 分支共用）。</summary>
    public static AcpRunFailure ProcessFailure(
        AcpFailureStage stage,
        int? exitCode,
        string? signal,
        Exception? cause = null) =>
        exitCode is null && signal is null
            ? new(stage, AcpFailureCategory.Transport, cause: cause)
            : new(stage, AcpFailureCategory.ProcessExit, exitCode: exitCode, signal: signal, cause: cause);

    /// <summary>从短命子进程观察结果里抽出退出码与信号名（严格只读自身事实）。</summary>
    public static (int? ExitCode, string? Signal) FactsOf(ISdkRuntimeProcess process) =>
        (process.ExitCode, process.SignalCode);

    private static string StageText(AcpFailureStage stage) => stage switch
    {
        AcpFailureStage.Initialize => "initialize",
        AcpFailureStage.NewSession => "new-session",
        AcpFailureStage.Prompt => "prompt",
        AcpFailureStage.Process => "process",
        AcpFailureStage.Teardown => "teardown",
        _ => "unknown",
    };

    private static string CategoryText(AcpFailureCategory category) => category switch
    {
        AcpFailureCategory.Protocol => "protocol",
        AcpFailureCategory.Configuration => "configuration",
        AcpFailureCategory.Transport => "transport",
        AcpFailureCategory.ProcessStart => "process-start",
        AcpFailureCategory.ProcessExit => "process-exit",
        AcpFailureCategory.RemoteLimit => "remote-limit",
        _ => "unknown",
    };

    private static string PolicyText(AcpSubagentPermissionPolicy policy) =>
        policy == AcpSubagentPermissionPolicy.Allow ? "allow" : "reject";
}
