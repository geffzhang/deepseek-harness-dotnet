namespace Dsh.AgentLoop;

using System.Text.Json.Nodes;
using Dsh.Ai;
using Dsh.Sdk.Client;

/// <summary>Claude Code 的非交互权限模式（上游 <c>ClaudeCodePermissionMode</c>）。</summary>
public enum ClaudeCodeSubagentPermissionMode
{
    DontAsk,
    AcceptEdits,
    Auto,
    Plan,
    BypassPermissions,
}

/// <summary>Claude Code 子代理失败的阶段（上游 <c>ClaudeCodeFailureStage</c>）。</summary>
public enum ClaudeCodeFailureStage
{
    QueryStart,
    QueryRun,
    Process,
    Teardown,
}

/// <summary>Claude Code 子代理失败的类别（上游 <c>ClaudeCodeFailureCategory</c>）。</summary>
public enum ClaudeCodeFailureCategory
{
    Limit,
    ProductError,
    InvalidResult,
    Process,
    Unknown,
}

/// <summary>Claude Code 子代理的结构化失败事实（上游 <c>ClaudeCodeFailureFacts</c>）。</summary>
public sealed record ClaudeCodeFailureFacts(
    ClaudeCodeFailureStage Stage,
    ClaudeCodeFailureCategory Category,
    int? ExitCode = null,
    string? Signal = null);

/// <summary>Claude Code 子代理失败；原始原因只留在 <see cref="Exception.InnerException"/>。</summary>
public sealed class ClaudeCodeRunFailure(
    ClaudeCodeFailureFacts facts,
    Exception? cause = null)
    : Exception(ClaudeCodeSubagentOutcome.FailureDiagnostic(facts), cause)
{
    public ClaudeCodeFailureFacts Facts { get; } = facts;
}

/// <summary>
/// Claude Code 子代理的任务准入、严格成功结果与固定安全诊断（上游
/// <c>subagent-claude-code/src/run.ts</c> 的 <c>textTask</c>／<c>successfulResult</c>／
/// <c>failureDiagnostic</c>／<c>sdkFailureCategory</c>）。
/// </summary>
public static class ClaudeCodeSubagentOutcome
{
    /// <summary>全部合法的非交互权限模式（上游 <c>CLAUDE_CODE_PERMISSION_MODES</c>）。</summary>
    public static readonly IReadOnlyList<ClaudeCodeSubagentPermissionMode> PermissionModes =
    [
        ClaudeCodeSubagentPermissionMode.DontAsk,
        ClaudeCodeSubagentPermissionMode.AcceptEdits,
        ClaudeCodeSubagentPermissionMode.Auto,
        ClaudeCodeSubagentPermissionMode.Plan,
        ClaudeCodeSubagentPermissionMode.BypassPermissions,
    ];

    /// <summary>校验并拼接纯文本任务（上游 <c>textTask</c>）。</summary>
    public static string TextTask(IReadOnlyList<ContentBlock> prompt)
    {
        if (prompt.Count == 0)
        {
            throw new ArgumentException(
                "subagent-claude-code: the one-shot task must contain only text blocks", nameof(prompt));
        }
        var texts = new List<string>(prompt.Count);
        foreach (var block in prompt)
        {
            if (block is not TextBlock text)
            {
                throw new ArgumentException(
                    "subagent-claude-code: the one-shot task must contain only text blocks", nameof(prompt));
            }
            texts.Add(text.Text);
        }
        if (texts.All(text => text.Trim().Length == 0))
        {
            throw new ArgumentException(
                "subagent-claude-code: the one-shot task must not be empty", nameof(prompt));
        }
        return string.Concat(texts);
    }

    /// <summary>严格从 <c>result</c> 帧提取唯一可作为完成值的最终文本（上游 <c>successfulResult</c>）。</summary>
    public static string SuccessfulResult(JsonObject message)
    {
        var subtype = Text(message["subtype"]);
        if (subtype != "success")
        {
            var category = SdkFailureCategory(subtype);
            var detail = category == ClaudeCodeFailureCategory.Unknown
                ? null
                : JoinErrors(message["errors"]);
            throw new ClaudeCodeRunFailure(
                new ClaudeCodeFailureFacts(ClaudeCodeFailureStage.QueryRun, category),
                detail is null ? null : new InvalidOperationException(detail));
        }
        var isError = message["is_error"] is JsonValue flag && flag.TryGetValue<bool>(out var error) && error;
        var result = Text(message["result"]);
        if (isError || result is null || result.Trim().Length == 0)
        {
            throw new ClaudeCodeRunFailure(
                new ClaudeCodeFailureFacts(ClaudeCodeFailureStage.QueryRun, ClaudeCodeFailureCategory.InvalidResult));
        }
        return result;
    }

    /// <summary>把 SDK 错误 subtype 映射到固定类别（上游 <c>sdkFailureCategory</c>）。</summary>
    public static ClaudeCodeFailureCategory SdkFailureCategory(string? subtype) => subtype switch
    {
        "error_max_turns" or "error_max_budget_usd" or "error_max_structured_output_retries" =>
            ClaudeCodeFailureCategory.Limit,
        "error_during_execution" => ClaudeCodeFailureCategory.ProductError,
        _ => ClaudeCodeFailureCategory.Unknown,
    };

    /// <summary>由 provider 自有结构化事实合成固定安全文案（上游 <c>failureDiagnostic</c>）。</summary>
    public static string FailureDiagnostic(ClaudeCodeFailureFacts facts)
    {
        var fields = new List<string>
        {
            "product: Claude Code",
            "stage: " + StageText(facts.Stage),
            "category: " + CategoryText(facts.Category),
        };
        if (facts.ExitCode is not null) fields.Add("exit code: " + facts.ExitCode.Value);
        if (facts.Signal is not null) fields.Add("signal: " + facts.Signal);
        return "Product subagent failure (" + string.Join("; ", fields) + ")";
    }

    /// <summary>无人值守决策的固定事实行（上游 <c>unattendedDiagnostic</c>）。</summary>
    public static string UnattendedDiagnostic(
        ClaudeCodeSubagentPermissionMode mode,
        string request,
        string decision,
        string reason) =>
        "Claude Code unattended decision (mode: " + ModeText(mode)
        + "; request: " + request
        + "; decision: " + decision + "): " + reason;

    /// <summary>把失败行与最近一次无人值守决策拼成模型可见诊断。</summary>
    public static string DiagnosticText(ClaudeCodeFailureFacts facts, string? permission = null)
    {
        var failure = FailureDiagnostic(facts);
        return permission is null ? failure : failure + "\n" + permission;
    }

    /// <summary>把未发布的启动失败折叠成固定安全事实（上游 <c>claudeCodeStartupFailure</c>）。</summary>
    public static ClaudeCodeRunFailure StartupFailure(Exception cause) =>
        new(new ClaudeCodeFailureFacts(ClaudeCodeFailureStage.QueryStart, ClaudeCodeFailureCategory.Unknown), cause);

    /// <summary>把观察到进程退出事实的失败分类。</summary>
    public static ClaudeCodeFailureFacts ProcessFacts(int? exitCode, string? signal) =>
        exitCode is null && signal is null
            ? new ClaudeCodeFailureFacts(ClaudeCodeFailureStage.QueryRun, ClaudeCodeFailureCategory.Unknown)
            : new ClaudeCodeFailureFacts(ClaudeCodeFailureStage.Process, ClaudeCodeFailureCategory.Process, exitCode, signal);

    /// <summary>从短命子进程观察结果里抽出退出码与信号名。</summary>
    public static (int? ExitCode, string? Signal) FactsOf(ISdkRuntimeProcess process) =>
        (process.ExitCode, process.SignalCode);

    internal static string? Text(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0
            ? text
            : null;

    internal static string StageText(ClaudeCodeFailureStage stage) => stage switch
    {
        ClaudeCodeFailureStage.QueryStart => "query-start",
        ClaudeCodeFailureStage.QueryRun => "query-run",
        ClaudeCodeFailureStage.Process => "process",
        ClaudeCodeFailureStage.Teardown => "teardown",
        _ => "unknown",
    };

    internal static string CategoryText(ClaudeCodeFailureCategory category) => category switch
    {
        ClaudeCodeFailureCategory.Limit => "limit",
        ClaudeCodeFailureCategory.ProductError => "product-error",
        ClaudeCodeFailureCategory.InvalidResult => "invalid-result",
        ClaudeCodeFailureCategory.Process => "process",
        _ => "unknown",
    };

    internal static string ModeText(ClaudeCodeSubagentPermissionMode mode) => mode switch
    {
        ClaudeCodeSubagentPermissionMode.DontAsk => "dontAsk",
        ClaudeCodeSubagentPermissionMode.AcceptEdits => "acceptEdits",
        ClaudeCodeSubagentPermissionMode.Auto => "auto",
        ClaudeCodeSubagentPermissionMode.Plan => "plan",
        ClaudeCodeSubagentPermissionMode.BypassPermissions => "bypassPermissions",
        _ => "unknown",
    };

    private static string? JoinErrors(JsonNode? node)
    {
        if (node is not JsonArray array) return null;
        var parts = new List<string>();
        foreach (var item in array)
        {
            if (item is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0)
            {
                parts.Add(text);
            }
        }
        return parts.Count == 0 ? null : string.Join("; ", parts);
    }
}
