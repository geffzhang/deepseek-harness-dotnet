namespace Dsh.Acp;

/// <summary>
/// <c>session/cancel</c> 的完成门（上游 <c>AcpSession.onAgentStatus</c>）。
/// </summary>
/// <remarks>
/// 取消不是“发完 cancel 就算完”：只有消息已经入队、准入已被 abort，
/// 且代理真的回到 idle（或者这次取消本来就是从 idle 发起的）才结算取消。
/// 否则维护任务之后的 running 会被误读成“取消后又有工作”，或者反过来永远等不到 idle。
/// </remarks>
public static class AcpCancelCompletionGate
{
    /// <summary>
    /// 这次状态变化是不是该把 <c>cancellationDone</c> 结算掉。
    /// </summary>
    public static bool ShouldComplete(
        bool hasInflight,
        bool messageQueued,
        bool admissionAborted,
        bool statusIdle,
        bool cancelStartedIdle) =>
        hasInflight
        && messageQueued
        && admissionAborted
        && (statusIdle || cancelStartedIdle);
}
