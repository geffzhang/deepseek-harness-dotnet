namespace Dsh.Acp;

using Dsh.Session;

/// <summary>
/// 一次 in-flight prompt 的回合归属门（上游 <c>AcpSession.onSessionEvent</c> /
/// <c>onInboxClaimed</c> 的 turn 关联那一半）。
/// </summary>
/// <remarks>
/// <b>迟到的 <c>turn/end</c> 不能结算下一条 prompt。</b> 上游只有在
/// <c>inflight.turn === event.data.turn</c> 时才写 <c>endReason</c>；
/// 重入 send 造成的 retry turn 会先通过 <c>turn/start</c> 换掉活跃回合并清掉旧
/// <c>endReason</c>（<c>turns.spec.ts:553</c> / <c>:573</c>）。这里只管归属与清空，
/// 不管通知、输出队列或 agent 错误。
/// </remarks>
public sealed class AcpTurnCorrelation
{
    /// <summary>当前被这条 prompt 认领的回合；<see langword="null"/> 表示还没认领。</summary>
    public int? Turn { get; private set; }

    /// <summary>当前回合的终局；换回合时必须清掉。</summary>
    public TurnEndReason? EndReason { get; private set; }

    /// <summary>入队消息被认领时绑定它的回合。</summary>
    public void OnInboxClaimed(int turn)
    {
        Turn = turn;
        EndReason = null;
    }

    /// <summary>
    /// 观察 <c>turn/start</c>：只在已有活跃回合时把它换成 retry turn，并清掉旧终局。
    /// </summary>
    /// <returns>这条 start 是否被当前 prompt 认领。</returns>
    public bool OnTurnStart(int eventTurn)
    {
        if (Turn is null)
        {
            return false;
        }

        Turn = eventTurn;
        EndReason = null;
        return true;
    }

    /// <summary>
    /// 观察 <c>turn/end</c>：只有回合号相同才算这条 prompt 的终局。
    /// </summary>
    /// <returns>这条 end 是否被接受。</returns>
    public bool OnTurnEnd(int eventTurn, TurnEndReason reason)
    {
        if (Turn != eventTurn)
        {
            return false;
        }

        EndReason = reason;
        return true;
    }
}
