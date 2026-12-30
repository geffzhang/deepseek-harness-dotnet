namespace Dsh.AgentLoop;

using System.Text.Json.Nodes;
using Dsh.Sdk.Client;

/// <summary>Codex 子代理的非交互权限模式（上游 <c>subagent-codex/src/run.ts</c> 的 <c>CodexPermissionMode</c>）。</summary>
public enum CodexSubagentPermissionMode
{
    /// <summary>默认：拒绝一切审批（上游 <c>never</c>）。</summary>
    Never,

    /// <summary>自动审查并要求工作区写沙箱（上游 <c>approve-for-me</c>）。</summary>
    ApproveForMe,

    /// <summary>显式跳过审批与沙箱（上游 <c>dangerously-bypass-approvals-and-sandbox</c>）。</summary>
    DangerouslyBypassApprovalsAndSandbox,
}

/// <summary>Codex 子代理失败的阶段（上游 <c>CodexFailureStage</c>）。</summary>
public enum CodexFailureStage
{
    Initialize,
    ThreadStart,
    TurnStart,
    Turn,
    Process,
    Teardown,
}

/// <summary>Codex 子代理失败的类别（上游 <c>CodexFailureCategory</c>）。</summary>
public enum CodexFailureCategory
{
    Limit,
    AccessPolicy,
    Service,
    Transport,
    ProductError,
    InvalidResult,
    ProcessExit,
    Unknown,
}

/// <summary>Codex wire 观察到的结构化失败事实（上游 <c>CodexWireFailureFacts</c>）。</summary>
public sealed record CodexWireFailureFacts(
    CodexFailureStage Stage,
    CodexFailureCategory Category,
    int? HttpStatus = null,
    bool SandboxFailure = false,
    bool MaxTokens = false,
    int? ExitCode = null,
    string? Signal = null);

/// <summary>Codex 子代理的启动/拆卸失败；原始原因只留在 <see cref="Exception.InnerException"/>。</summary>
public sealed class CodexRunFailure(
    CodexFailureStage stage,
    CodexFailureCategory category,
    int? httpStatus = null,
    int? exitCode = null,
    string? signal = null,
    Exception? cause = null)
    : Exception(CodexSubagentOutcome.FailureDiagnostic(stage, category, httpStatus, exitCode, signal), cause)
{
    public CodexFailureStage Stage { get; } = stage;
    public CodexFailureCategory Category { get; } = category;
    public int? HttpStatus { get; } = httpStatus;
    public int? ExitCode { get; } = exitCode;
    public string? Signal { get; } = signal;
}

/// <summary>
/// Codex 子代理的协议事实解析、固定安全诊断与终局分类（上游
/// <c>subagent-codex/src/run.ts</c> 与 <c>wire.ts</c> 的纯逻辑部分）。
/// </summary>
public static class CodexSubagentOutcome
{
    /// <summary>把非交互权限模式映射成 <c>thread/start</c> 的原生字段（上游 <c>THREAD_PERMISSION_PARAMS</c>）。</summary>
    public static JsonObject ThreadPermissionParams(CodexSubagentPermissionMode mode) => mode switch
    {
        CodexSubagentPermissionMode.Never => new JsonObject { ["approvalPolicy"] = "never" },
        CodexSubagentPermissionMode.ApproveForMe => new JsonObject
        {
            ["approvalPolicy"] = "on-request",
            ["approvalsReviewer"] = "auto_review",
            ["sandbox"] = "workspace-write",
        },
        CodexSubagentPermissionMode.DangerouslyBypassApprovalsAndSandbox => new JsonObject
        {
            ["approvalPolicy"] = "never",
            ["sandbox"] = "danger-full-access",
        },
        _ => throw new ArgumentOutOfRangeException(nameof(mode)),
    };

    /// <summary>由 provider 自有的结构化事实合成一行固定安全文案（上游 <c>failureDiagnostic</c>）。</summary>
    public static string FailureDiagnostic(
        CodexFailureStage stage,
        CodexFailureCategory category,
        int? httpStatus = null,
        int? exitCode = null,
        string? signal = null)
    {
        var fields = new List<string>
        {
            "product: Codex",
            "stage: " + StageText(stage),
            "category: " + CategoryText(category),
        };
        if (httpStatus is not null) fields.Add("HTTP status: " + httpStatus.Value);
        if (exitCode is not null) fields.Add("exit code: " + exitCode.Value);
        if (signal is not null) fields.Add("signal: " + signal);
        return "Product subagent failure (" + string.Join("; ", fields) + ")";
    }

    /// <summary>无人值守权限决策的固定事实行（上游 <c>unattendedDiagnostic</c>）。</summary>
    public static string UnattendedDiagnostic(
        CodexSubagentPermissionMode mode,
        string request,
        string decision,
        string reason) =>
        "Codex unattended decision (mode: " + ModeText(mode)
        + "; request: " + request
        + "; decision: " + decision + "): " + reason;

    /// <summary>把失败行与最近一次无人值守决策拼成模型可见诊断（上游 <c>recordFailureDiagnostic</c>）。</summary>
    public static string DiagnosticText(
        CodexFailureStage stage,
        CodexFailureCategory category,
        int? httpStatus = null,
        int? exitCode = null,
        string? signal = null,
        string? permission = null)
    {
        var failure = FailureDiagnostic(stage, category, httpStatus, exitCode, signal);
        return permission is null ? failure : failure + "\n" + permission;
    }

    /// <summary>把启动失败折叠成固定安全事实（上游 <c>codexStartupFailure</c>）。</summary>
    public static CodexRunFailure StartupFailure(
        CodexFailureStage stage,
        int? exitCode = null,
        string? signal = null,
        Exception? cause = null) =>
        new(stage, CodexFailureCategory.Unknown, exitCode: exitCode, signal: signal, cause: cause);

    /// <summary>把启动前配置失败折叠成固定安全事实（上游 <c>codexStartupFailure</c> 的调用形态）。</summary>
    public static CodexRunFailure ConfigurationFailure(Exception cause) =>
        new(CodexFailureStage.Initialize, CodexFailureCategory.Unknown, cause: cause);

    /// <summary>无审批决策时的保底选择（上游 <c>unattendedDecision</c>）。</summary>
    public static string UnattendedDecision(JsonObject parameters)
    {
        if (parameters["availableDecisions"] is not JsonArray available) return "decline";
        var cancel = false;
        var decline = false;
        foreach (var entry in available)
        {
            if (entry is not JsonValue value || !value.TryGetValue<string>(out var text)) continue;
            if (text == "cancel") cancel = true;
            else if (text == "decline") decline = true;
        }
        if (cancel) return "cancel";
        if (decline) return "decline";
        throw new InvalidOperationException("subagent-codex: app-server offered no unattended approval decision");
    }

    /// <summary>从 <c>turn/completed</c> 里解析失败类别、HTTP 状态与两个专用行为标记（上游 <c>failureInfo</c>）。</summary>
    public static CodexWireFailureFacts FailureInfo(JsonObject turn)
    {
        if (Text(turn["status"]) != "failed" || turn["error"] is not JsonObject error)
        {
            return new CodexWireFailureFacts(CodexFailureStage.Turn, CodexFailureCategory.Unknown);
        }
        if (error["codexErrorInfo"] is JsonValue info && info.TryGetValue<string>(out var code))
        {
            return code switch
            {
                "contextWindowExceeded" =>
                    new CodexWireFailureFacts(CodexFailureStage.Turn, CodexFailureCategory.Limit, MaxTokens: true),
                "sessionBudgetExceeded" or "usageLimitExceeded" =>
                    new CodexWireFailureFacts(CodexFailureStage.Turn, CodexFailureCategory.Limit),
                "serverOverloaded" or "internalServerError" =>
                    new CodexWireFailureFacts(CodexFailureStage.Turn, CodexFailureCategory.Service),
                "cyberPolicy" or "misalignmentPolicyViolation" or "unauthorized" =>
                    new CodexWireFailureFacts(CodexFailureStage.Turn, CodexFailureCategory.AccessPolicy),
                "badRequest" or "threadRollbackFailed" or "other" =>
                    new CodexWireFailureFacts(CodexFailureStage.Turn, CodexFailureCategory.ProductError),
                "sandboxError" =>
                    new CodexWireFailureFacts(CodexFailureStage.Turn, CodexFailureCategory.AccessPolicy, SandboxFailure: true),
                _ => new CodexWireFailureFacts(CodexFailureStage.Turn, CodexFailureCategory.Unknown),
            };
        }
        if (error["codexErrorInfo"] is JsonObject objectInfo) return ObjectFailureInfo(objectInfo);
        return new CodexWireFailureFacts(CodexFailureStage.Turn, CodexFailureCategory.Unknown);
    }

    /// <summary>从短命子进程观察结果里抽出退出码与信号名（严格只读自身事实）。</summary>
    public static (int? ExitCode, string? Signal) FactsOf(ISdkRuntimeProcess process) =>
        (process.ExitCode, process.SignalCode);

    private static CodexWireFailureFacts ObjectFailureInfo(JsonObject value)
    {
        if (value.Count != 1) return new CodexWireFailureFacts(CodexFailureStage.Turn, CodexFailureCategory.Unknown);
        var (category, detail) = value.First();
        if (detail is not JsonObject fields)
        {
            return new CodexWireFailureFacts(CodexFailureStage.Turn, CodexFailureCategory.Unknown);
        }
        switch (category)
        {
            case "httpConnectionFailed":
            case "responseStreamConnectionFailed":
            case "responseStreamDisconnected":
            case "responseTooManyFailedAttempts":
            {
                var status = NumericHttpStatus(fields["httpStatusCode"]);
                return new CodexWireFailureFacts(CodexFailureStage.Turn, CodexFailureCategory.Transport, HttpStatus: status);
            }
            case "activeTurnNotSteerable":
                return new CodexWireFailureFacts(CodexFailureStage.Turn, CodexFailureCategory.ProductError);
            default:
                return new CodexWireFailureFacts(CodexFailureStage.Turn, CodexFailureCategory.Unknown);
        }
    }

    private static int? NumericHttpStatus(JsonNode? node) =>
        node is JsonValue value
        && value.TryGetValue<int>(out var status)
        && status >= 0 && status <= 65_535
            ? status
            : null;

    internal static string? Text(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0
            ? text
            : null;

    internal static string StageText(CodexFailureStage stage) => stage switch
    {
        CodexFailureStage.Initialize => "initialize",
        CodexFailureStage.ThreadStart => "thread-start",
        CodexFailureStage.TurnStart => "turn-start",
        CodexFailureStage.Turn => "turn",
        CodexFailureStage.Process => "process",
        CodexFailureStage.Teardown => "teardown",
        _ => "unknown",
    };

    internal static string CategoryText(CodexFailureCategory category) => category switch
    {
        CodexFailureCategory.Limit => "limit",
        CodexFailureCategory.AccessPolicy => "access-policy",
        CodexFailureCategory.Service => "service",
        CodexFailureCategory.Transport => "transport",
        CodexFailureCategory.ProductError => "product-error",
        CodexFailureCategory.InvalidResult => "invalid-result",
        CodexFailureCategory.ProcessExit => "process",
        _ => "unknown",
    };

    internal static string ModeText(CodexSubagentPermissionMode mode) => mode switch
    {
        CodexSubagentPermissionMode.Never => "never",
        CodexSubagentPermissionMode.ApproveForMe => "approve-for-me",
        CodexSubagentPermissionMode.DangerouslyBypassApprovalsAndSandbox => "dangerously-bypass-approvals-and-sandbox",
        _ => "unknown",
    };
}
