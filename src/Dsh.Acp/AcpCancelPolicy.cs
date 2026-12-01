namespace Dsh.Acp;

/// <summary>
/// 一次 <c>session/cancel</c> 该做什么（上游 <c>AcpSession.cancel</c> /
/// <c>cancelPrompt</c> 的纯决策部分）。
/// </summary>
/// <param name="CancelAgent">要不要给代理发 <c>{ kind: 'user' }</c> 取消。</param>
/// <param name="CancelStartedIdle">这次首次取消是不是在代理已 idle 时发生的。</param>
/// <param name="WaitForIdle">首次取消已入队 prompt 后，要不要等 <c>whenIdle</c> 结算。</param>
/// <param name="SettleImmediately">未入队时要不要立刻结算取消（不碰代理）。</param>
public sealed record AcpCancelDecision(
    bool CancelAgent,
    bool CancelStartedIdle,
    bool WaitForIdle,
    bool SettleImmediately);

/// <summary>
/// 取消路径的分派规则：有 prompt 就只取消那个 prompt 的准入；没有 prompt 才取消代理的自主工作。
/// </summary>
/// <remarks>
/// <para>
/// 上游 <c>session.ts:337-341</c> 先调 <c>cancelPrompt</c>，再在“没有 inflight”时补一次
/// <c>agent.cancel</c>。所以：<b>准入中的 prompt 被取消，不能顺手取消与该 prompt 无关的
/// agent 工作</b>（<c>turns.spec.ts:386</c>）；而 autonomous work 没有 inflight 时，
/// <c>session/cancel</c> 必须能把它停掉（<c>turns.spec.ts:525</c>）。
/// </para>
/// <para>
/// prompt 已经入队才需要 agent.cancel；第一次取消才记录“从 idle 开始”并挂 whenIdle，
/// 重复取消不能换掉后来者的结算路径。未入队时取消在准入侧结算，立即返回。
/// </para>
/// </remarks>
public static class AcpCancelPolicy
{
    /// <summary>算一次取消的动作集合。</summary>
    public static AcpCancelDecision Decide(
        bool hasInflight,
        bool messageQueued,
        bool admissionAborted,
        bool agentIdle)
    {
        if (!hasInflight)
        {
            return new AcpCancelDecision(
                CancelAgent: true, CancelStartedIdle: false, WaitForIdle: false, SettleImmediately: false);
        }

        var firstCancellation = !admissionAborted;
        var cancelStartedIdle = firstCancellation && agentIdle;
        return messageQueued
            ? new AcpCancelDecision(
                CancelAgent: true, CancelStartedIdle: cancelStartedIdle, WaitForIdle: firstCancellation, SettleImmediately: false)
            : new AcpCancelDecision(
                CancelAgent: false, CancelStartedIdle: cancelStartedIdle, WaitForIdle: false, SettleImmediately: true);
    }
}
