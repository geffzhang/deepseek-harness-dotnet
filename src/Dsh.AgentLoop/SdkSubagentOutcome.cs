namespace Dsh.AgentLoop;

using System.Text.Json.Nodes;
using Dsh.Sdk.Client;
using Dsh.Sdk.Protocol;
using Dsh.Session;

/// <summary>SDK 子代理失败归属的阶段（上游 <c>subagent-dsh-sdk/src/run.ts</c> 的 <c>SdkFailureStage</c>）。</summary>
public enum SdkFailureStage
{
    Initialize,
    SessionRun,
    Shutdown,
}

/// <summary>SDK 子代理失败的可公开类别（上游 <c>SdkFailureCategory</c>）。</summary>
/// <remarks>
/// <b>这些类别是唯一允许出口的事实。</b> 原始异常消息、stderr 尾部、子进程路径与凭据
/// 一律不进模型可见诊断；只有 provider / stage / category 三项是固定安全文案。
/// </remarks>
public enum SdkFailureCategory
{
    Configuration,
    Protocol,
    Transport,
    ChildError,
    ChildDisposed,
    ChildUnknown,
    MissingTerminal,
    Unknown,
}

/// <summary>
/// 外部 SDK 子代理的失败与安全诊断（上游 <c>subagent-dsh-sdk/src/run.ts</c> 的
/// <c>failureDiagnostic</c> / <c>SdkRunFailure</c> / <c>sdkConfigurationFailure</c> / <c>sdkFailure</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>消息按事实合成，绝不读异常消息。</b> 上游原话："Fixed safe failure text derived only
/// from provider-owned structured facts"——<c>Subagent failure (provider: DSH SDK; stage: …; category: …)</c>。
/// 原始 <see cref="Exception"/> 只挂在 <see cref="Exception.InnerException"/> 的 cause 链上给宿主看，
/// 不参与消息拼接，因此 stderr 或路径里的敏感串不会泄漏到父会话。
/// </para>
/// <para>
/// <b>分类只看类型，不看文案。</b> 传输关闭、协议违规（含 JSON-RPC 响应错误）与未知异常分别落
/// <see cref="SdkFailureCategory.Transport"/>、<see cref="SdkFailureCategory.Protocol"/> 与
/// <see cref="SdkFailureCategory.Unknown"/>，与上游 <c>instanceof</c> 链逐格等价。
/// </para>
/// </remarks>
public sealed class SdkSubagentFailure : Exception
{
    internal SdkSubagentFailure(SdkFailureStage stage, SdkFailureCategory category, Exception cause)
        : base("subagent-dsh-sdk: " + FailureDiagnostic(stage, category), cause)
    {
        Stage = stage;
        Category = category;
    }

    public SdkFailureStage Stage { get; }

    public SdkFailureCategory Category { get; }

    /// <summary>只由 provider / stage / category 三项合成的模型可见诊断。</summary>
    public static string FailureDiagnostic(SdkFailureStage stage, SdkFailureCategory category) =>
        $"Subagent failure (provider: DSH SDK; stage: {Wire(stage)}; category: {Wire(category)})";

    /// <summary>启动前工作区/配置失败：固定 <c>initialize/configuration</c>。</summary>
    public static SdkSubagentFailure ConfigurationFailure(Exception cause)
    {
        ArgumentNullException.ThrowIfNull(cause);
        return new(SdkFailureStage.Initialize, SdkFailureCategory.Configuration, cause);
    }

    /// <summary>按异常类型分类一次 SDK 拒绝，不读消息与 stderr。</summary>
    public static SdkSubagentFailure Classify(Exception error, SdkFailureStage stage)
    {
        ArgumentNullException.ThrowIfNull(error);
        var category = error switch
        {
            SdkTransportClosedException => SdkFailureCategory.Transport,
            SdkProtocolException or JsonRpcResponseError => SdkFailureCategory.Protocol,
            _ => SdkFailureCategory.Unknown,
        };
        return new(stage, category, error);
    }

    private static string Wire(SdkFailureStage stage) => stage switch
    {
        SdkFailureStage.Initialize => "initialize",
        SdkFailureStage.SessionRun => "session-run",
        SdkFailureStage.Shutdown => "shutdown",
        _ => "unknown",
    };

    private static string Wire(SdkFailureCategory category) => category switch
    {
        SdkFailureCategory.Configuration => "configuration",
        SdkFailureCategory.Protocol => "protocol",
        SdkFailureCategory.Transport => "transport",
        SdkFailureCategory.ChildError => "child-error",
        SdkFailureCategory.ChildDisposed => "child-disposed",
        SdkFailureCategory.ChildUnknown => "child-unknown",
        SdkFailureCategory.MissingTerminal => "missing-terminal",
        _ => "unknown",
    };
}

/// <summary>
/// 多条安全事实的聚合失败（上游 <c>AggregateError</c>）。
/// </summary>
/// <remarks>
/// <b>⚠️ 为什么必须 override <see cref="Exception.Message"/>：</b>
/// .NET 的 <see cref="AggregateException.Message"/> 即使构造时传了消息，也会把每条内层异常的
/// <c>Message</c> 追加到后面（"... (inner1) (inner2)"），从而把回滚 stderr 里的路径与凭据
/// 泄漏出去。这里保留 <see cref="AggregateException"/> 身份与 <c>InnerExceptions</c>，
/// 但把 <see cref="Message"/> 钉死在各条安全事实的 <c>"; "</c> 拼接上。
/// </remarks>
public sealed class SdkSubagentAggregateFailure : AggregateException
{
    private readonly string _safeMessage;

    internal SdkSubagentAggregateFailure(IReadOnlyList<SdkSubagentFailure> failures)
        : base(string.Join("; ", failures.Select(failure => failure.Message)), failures)
    {
        _safeMessage = string.Join("; ", failures.Select(failure => failure.Message));
    }

    public override string Message => _safeMessage;
}

/// <summary>一次 SDK 子代理回合终局映射出的停止原因与可选安全诊断。</summary>
public sealed record SdkChildOutcome(SubagentStopReason StopReason, string? Diagnostic);

/// <summary>
/// 把一次 SDK 子代理的最终耐久回合原因映射成共享停止原因与安全诊断
/// （上游 <c>subagent-dsh-sdk/src/run.ts</c> 的 <c>sdkChildOutcome</c>）。
/// </summary>
/// <remarks>
/// <b>形状差：本仓 <see cref="TurnEndReason"/> 是封闭联合。</b> 上游的
/// <c>default</c> 分支靠运行时塞一个未知 <c>kind</c> 触发；本仓用本地额外的
/// <see cref="ForkedTurnEnd"/> 落同一个 <see cref="SdkFailureCategory.ChildUnknown"/>
/// 安全回退，从而把那条分支变成可判的。
/// </remarks>
public static class SdkSubagentOutcome
{
    /// <summary>映射最终回合原因；<see langword="null"/> 表示子代理没有跑出任何回合。</summary>
    public static SdkChildOutcome ChildOutcome(TurnEndReason? reason) => reason switch
    {
        CompletedTurnEnd => new(SubagentStopReason.Completed, null),
        MaxTokensTurnEnd => new(SubagentStopReason.MaxTokens, null),
        AbortedTurnEnd { Reason: DisposedAgentCancel } => new(
            SubagentStopReason.Aborted,
            SdkSubagentFailure.FailureDiagnostic(
                SdkFailureStage.SessionRun, SdkFailureCategory.ChildDisposed)),
        AbortedTurnEnd => new(SubagentStopReason.Aborted, null),
        BlockedTurnEnd => new(SubagentStopReason.Refusal, null),
        ErrorTurnEnd => new(
            SubagentStopReason.Error,
            SdkSubagentFailure.FailureDiagnostic(
                SdkFailureStage.SessionRun, SdkFailureCategory.ChildError)),
        InterruptedTurnEnd => new(SubagentStopReason.Error, null),
        null => new(
            SubagentStopReason.Error,
            SdkSubagentFailure.FailureDiagnostic(
                SdkFailureStage.SessionRun, SdkFailureCategory.MissingTerminal)),
        _ => new(
            SubagentStopReason.Error,
            SdkSubagentFailure.FailureDiagnostic(
                SdkFailureStage.SessionRun, SdkFailureCategory.ChildUnknown)),
    };

    /// <summary>
    /// 从 <c>turn/end</c> 通知里的 wire reason 信封映射停止原因与安全诊断
    /// （上游 <c>sdkChildOutcome(event.data.reason)</c> 接收的正是 wire 对象）。
    /// </summary>
    /// <remarks>
    /// <b>为什么与强类型重载并列。</b> 子进程经 stdio 送来的事件是原始 JSON；上游把它直接
    /// 交给 <c>sdkChildOutcome</c>。本仓两端共用同一张安全事实表，避免 wire 路径另造一套
    /// 诊断文案而与 <see cref="ChildOutcome(TurnEndReason?)"/> 分岔。
    /// </remarks>
    public static SdkChildOutcome WireChildOutcome(JsonObject? reason)
    {
        if (reason is null)
        {
            return ChildOutcome((TurnEndReason?)null);
        }

        var kind = reason["kind"] is JsonValue value && value.TryGetValue<string>(out var text)
            ? text
            : "unknown";
        return kind switch
        {
            "completed" => new(SubagentStopReason.Completed, null),
            "max-tokens" => new(SubagentStopReason.MaxTokens, null),
            "aborted" => reason["reason"] is JsonObject cause
                && cause["kind"] is JsonValue causeValue
                && causeValue.TryGetValue<string>(out var causeKind)
                && causeKind == "disposed"
                    ? new(
                        SubagentStopReason.Aborted,
                        SdkSubagentFailure.FailureDiagnostic(
                            SdkFailureStage.SessionRun, SdkFailureCategory.ChildDisposed))
                    : new(SubagentStopReason.Aborted, null),
            "blocked" => new(SubagentStopReason.Refusal, null),
            "error" => new(
                SubagentStopReason.Error,
                SdkSubagentFailure.FailureDiagnostic(
                    SdkFailureStage.SessionRun, SdkFailureCategory.ChildError)),
            "interrupted" => new(SubagentStopReason.Error, null),
            _ => new(
                SubagentStopReason.Error,
                SdkSubagentFailure.FailureDiagnostic(
                    SdkFailureStage.SessionRun, SdkFailureCategory.ChildUnknown)),
        };
    }

    /// <summary>把一次 SDK 启动回滚聚合折叠成固定安全事实（上游 <c>sdkStartupFailure</c>）。</summary>
    /// <param name="error">启动期原始异常；带两条以上内层异常时视为「initialize 失败 + 回滚失败」。</param>
    /// <param name="onError">宿主诊断槽；原始异常只经此出口，槽自身抛错被吞掉。</param>
    /// <remarks>
    /// <b>⚠️ 不能直接构造 <see cref="AggregateException"/>。</b> 它的 <c>Message</c>
    /// 会把每条内层异常的 <c>Message</c> 追加到后面，回滚 stderr 里的路径与凭据因此泄漏；
    /// <see cref="SdkSubagentAggregateFailure"/> 保留聚合身份但把消息钉死在安全事实上，
    /// 与上游 <c>new AggregateError([initializeFailure, cleanupFailure], ...)</c> 逐字一致。
    /// </remarks>
    public static Exception StartupFailure(Exception error, Action<Exception>? onError = null)
    {
        ArgumentNullException.ThrowIfNull(error);

        if (error is not AggregateException aggregate || aggregate.InnerExceptions.Count < 2)
        {
            Report(onError, error);
            return SdkSubagentFailure.Classify(error, SdkFailureStage.Initialize);
        }

        var initializeError = aggregate.InnerExceptions[0];
        var cleanupError = aggregate.InnerExceptions[1];
        Report(onError, initializeError);
        Report(onError, cleanupError);
        var initializeFailure = SdkSubagentFailure.Classify(initializeError, SdkFailureStage.Initialize);
        var cleanupFailure = new SdkSubagentFailure(
            SdkFailureStage.Shutdown, SdkFailureCategory.Unknown, cleanupError);
        return SafeAggregate([initializeFailure, cleanupFailure]);
    }

    /// <summary>
    /// 取消启动后的回滚失败：只保留一条 <c>shutdown/unknown</c> 安全事实
    /// （上游 <c>startSdkRun</c> 取消臂的 <c>AggregateError([cleanupFailure])</c>）。
    /// </summary>
    public static Exception CancelledStartupRollbackFailure(
        Exception cleanupError, Action<Exception>? onError = null)
    {
        ArgumentNullException.ThrowIfNull(cleanupError);
        Report(onError, cleanupError);
        return SafeAggregate([
            new SdkSubagentFailure(SdkFailureStage.Shutdown, SdkFailureCategory.Unknown, cleanupError),
        ]);
    }

    private static SdkSubagentAggregateFailure SafeAggregate(IReadOnlyList<SdkSubagentFailure> failures) =>
        new(failures);

    private static void Report(Action<Exception>? sink, Exception error)
    {
        try
        {
            sink?.Invoke(error);
        }
        catch
        {
            // 宿主诊断日志不能替代子代理失败（同上游 reportFailure）。
        }
    }
}
