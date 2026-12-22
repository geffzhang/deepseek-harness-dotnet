namespace Dsh.AgentLoop;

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
    private SdkSubagentFailure(SdkFailureStage stage, SdkFailureCategory category, Exception cause)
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
}
