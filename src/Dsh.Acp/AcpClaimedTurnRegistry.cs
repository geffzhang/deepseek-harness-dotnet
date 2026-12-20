namespace Dsh.Acp;

using System.Collections.Concurrent;
using Dsh.Session;

/// <summary>
/// 在途 prompt 的 claim→turn 归属表（上游 <c>AcpSession.onInboxClaimed</c> 的 turn 关联一半）。
/// </summary>
/// <remarks>
/// <para>
/// 真 <c>agent/inbox/claimed</c> 到达时，把代理分配的回合绑到这条在途 prompt；之后
/// <c>session/event</c> 的 <c>turn/end</c> 只有回合号相同才记下终局，结算时经
/// <see cref="AcpSettlementPolicy.Decide"/> 决定 stopReason（上游 <c>inflight.turn</c> /
/// <c>endReason</c>）。回合不同的迟到 end 不能结算下一条 prompt。
/// </para>
/// <para>
/// 每会话一行、同锁、<see cref="Take"/> 即摘表。上游用 <c>message.id</c> 匹配 claimed 与 inflight；
/// 本仓每会话至多一条在途 prompt（single flight），故以 sessionId 归属即可等价——
/// 同会话不可能有第二条 prompt 来抢这次 claim。
/// </para>
/// </remarks>
public sealed class AcpClaimedTurnRegistry
{
    private sealed class Entry
    {
        public readonly object Gate = new();
        public bool Claimed;
        public long Turn;
        public TurnEndReason? EndReason;
    }

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    /// <summary>开始跟踪一条 prompt 的回合归属。</summary>
    public void Begin(string sessionId)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        _entries[sessionId] = new Entry();
    }

    /// <summary>一条被认领的消息带着代理真回合到达。</summary>
    /// <returns>这条 claim 是否落到在途 prompt 上。</returns>
    public bool Claim(string sessionId, long turn)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        if (!_entries.TryGetValue(sessionId, out var entry))
        {
            return false;
        }

        lock (entry.Gate)
        {
            // 上游每次 claim 都重写 inflight.turn；换回合时旧终局不再属于这条 prompt。
            entry.Claimed = true;
            entry.Turn = turn;
            entry.EndReason = null;
            return true;
        }
    }

    /// <summary>
    /// §1102：上游 <c>onSessionEvent</c> 的 <c>turn/start</c> 分支——已有 claim 时把回合号换成
    /// 重试 turn 并清掉旧终局（上游 <c>inflight.turn = event.data.turn; inflight.endReason = undefined</c>）；
    /// claim 之前或结算摘表之后没有可换的回合，按上游 <c>this.inflight?.turn !== undefined</c> 门 no-op。
    /// </summary>
    /// <returns>这个 start 是否换掉了这条 prompt 的回合。</returns>
    public bool ObserveTurnStart(string sessionId, long turn)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        if (!_entries.TryGetValue(sessionId, out var entry))
        {
            return false;
        }

        lock (entry.Gate)
        {
            if (!entry.Claimed)
            {
                return false;
            }

            entry.Turn = turn;
            entry.EndReason = null;
            return true;
        }
    }

    /// <summary>观察一次回合终点；只有回合号与 claim 相同才记下终局。</summary>
    /// <returns>这个 end 是否被这条 prompt 认领。</returns>
    public bool ObserveTurnEnd(string sessionId, long turn, TurnEndReason reason)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        ArgumentNullException.ThrowIfNull(reason);
        if (!_entries.TryGetValue(sessionId, out var entry))
        {
            return false;
        }

        lock (entry.Gate)
        {
            if (!entry.Claimed || entry.Turn != turn)
            {
                return false;
            }

            entry.EndReason = reason;
            return true;
        }
    }

    /// <summary>结算时取出终局并摘表；迟到的 end 落不到下一条 prompt。</summary>
    public TurnEndReason? Take(string sessionId)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        if (!_entries.TryRemove(sessionId, out var entry))
        {
            return null;
        }

        lock (entry.Gate) return entry.EndReason;
    }

    /// <summary>无条件结束跟踪。</summary>
    public void End(string sessionId)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        _entries.TryRemove(sessionId, out _);
    }

    /// <summary>当前终局（判据可观察）。</summary>
    public TurnEndReason? EndReason(string sessionId)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        if (!_entries.TryGetValue(sessionId, out var entry)) return null;
        lock (entry.Gate) return entry.EndReason;
    }

    /// <summary>这条 prompt 是否已经拿到代理的回合号（判据可观察）。</summary>
    public bool IsClaimed(string sessionId)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        if (!_entries.TryGetValue(sessionId, out var entry)) return false;
        lock (entry.Gate) return entry.Claimed;
    }

    /// <summary>
    /// 这条 prompt 当前认领的回合号；未认领或已结算返回 <see langword="null"/>。
    /// 供输出失败归属在事件到达时做"当时 inflight.turn"的回合号门。
    /// </summary>
    public long? Turn(string sessionId)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        if (!_entries.TryGetValue(sessionId, out var entry)) return null;
        lock (entry.Gate) return entry.Claimed ? entry.Turn : null;
    }
}
