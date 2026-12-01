namespace Dsh.Acp;

using Dsh.Ai;
using Dsh.Session;

/// <summary>
/// 一条 prompt 在静止后怎么收口（上游 <c>settleAfterQuiescence</c> 的判定尾部）。
/// </summary>
/// <param name="StopReason">要 resolve 的 ACP 终止原因；拒绝时为空。</param>
/// <param name="RejectionMessage">要 reject 的 internal error 文案；成功时为空。</param>
public sealed record AcpSettlementOutcome(AcpStopReason? StopReason, string? RejectionMessage)
{
    /// <summary>这次结算是不是一次拒绝。</summary>
    public bool IsRejected => RejectionMessage is not null;

    private static AcpSettlementOutcome Resolve(AcpStopReason reason) => new(reason, null);

    private static AcpSettlementOutcome Reject(string message) => new(null, message);

    internal static AcpSettlementOutcome Resolved(AcpStopReason reason) => Resolve(reason);

    internal static AcpSettlementOutcome Rejected(string message) => Reject(message);
}

/// <summary>
/// 结算优先级：显式取消 &gt; 输出投递失败 &gt; 代理错误 &gt; 缺终局 &gt; 错误终局 &gt; 正常映射。
/// </summary>
/// <remarks>
/// 上游 <c>session.ts:537-551</c> 的顺序不能换：取消一旦发生，
/// 后面迟到的输出失败或 agent 错误都不能把 <c>stopReason: cancelled</c> 改写；
/// hook 取消的回合走 <c>AbortedTurnEnd</c>，映射成 <c>end_turn</c>，
/// 只有显式 <c>session/cancel</c> 才拿 <c>cancelled</c>。
/// </remarks>
public static class AcpSettlementPolicy
{
    /// <summary>算一次结算结果。</summary>
    public static AcpSettlementOutcome Decide(
        bool cancellationRequested,
        string? outputError,
        string? agentError,
        TurnEndReason? endReason)
    {
        if (cancellationRequested)
        {
            return AcpSettlementOutcome.Resolved(AcpStopReason.Cancelled);
        }

        if (outputError is not null)
        {
            return AcpSettlementOutcome.Rejected($"assistant output delivery failed: {outputError}");
        }

        if (agentError is not null)
        {
            return AcpSettlementOutcome.Rejected($"turn failed: {agentError}");
        }

        if (endReason is null)
        {
            return AcpSettlementOutcome.Resolved(AcpStopReason.Cancelled);
        }

        return endReason is ErrorTurnEnd(var failure)
            ? AcpSettlementOutcome.Rejected($"turn failed: {failure.Message}")
            : AcpSettlementOutcome.Resolved(AcpCodec.TurnEndToStopReason(endReason));
    }
}
