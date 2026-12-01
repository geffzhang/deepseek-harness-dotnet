namespace Dsh.Acp;

/// <summary>
/// 一次 in-flight prompt 的 agent 错误归因（上游 <c>onAgentError</c> / <c>onSessionEvent</c>）。
/// </summary>
/// <remarks>
/// 只有**已经入队**的 prompt 才把这个错误算到自己头上；准入期的 agent 失败属于别的工作，
/// 不能串台。上游随后说得更细：已提交的 <c>turn/end</c> 会覆盖这个即时失败，
/// 但回合 start/end append 失败没有终局记录，错误必须继续可见。
/// </remarks>
public sealed class AcpAgentErrorState
{
    /// <summary>当前归属给 prompt 的错误链文本；<see langword="null"/> 表示没有。</summary>
    public string? Error { get; private set; }

    /// <summary>
    /// 观察一次 agent 错误。
    /// </summary>
    /// <returns>这条错误是否被当前 prompt 认领。</returns>
    public bool ObserveAgentError(bool hasInflight, bool messageQueued, string errorChain)
    {
        if (!hasInflight || !messageQueued)
        {
            return false;
        }

        Error = errorChain;
        return true;
    }

    /// <summary>
    /// 观察一个已提交的 <c>turn/end</c>：只有同回合才清掉即时错误。
    /// </summary>
    /// <returns>这条 end 是否属于当前回合。</returns>
    public bool ObserveTurnEnd(int eventTurn, int activeTurn)
    {
        if (eventTurn != activeTurn)
        {
            return false;
        }

        Error = null;
        return true;
    }
}
