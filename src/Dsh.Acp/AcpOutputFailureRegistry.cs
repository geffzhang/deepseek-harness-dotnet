namespace Dsh.Acp;

using System.Collections.Concurrent;

/// <summary>
/// 在途 ACP prompt 的 assistant 输出投递失败归属表（上游 <c>AcpSession.inflight.outputError</c>）。
/// </summary>
/// <remarks>
/// <para>
/// 上游 <c>onSessionEvent</c> 用 <c>this.inflight?.turn === event.data.turn</c> 判断一条
/// <c>assistant/message</c> 的投影失败是否归当前 prompt：<c>inflight.outputError ??= failure</c>
/// 只留首错，结算时 <c>assistant output delivery failed: …</c> 拒绝；prompt 外或别回合的失败
/// 只记日志、不带进结算（<c>edges.spec.ts:119</c>）。
/// </para>
/// <para>
/// 每会话一行、同锁、<see cref="Take"/> 即摘表，于是结算后迟到的失败落不到下一条 prompt。
/// 回合号门在 <see cref="Observe"/> 侧做：事件到达时拿到的 <paramref name="activeTurn"/> 与
/// 失败事件的回合不等（或没有在途回合）就不认领，正是上游"当时 inflight.turn"的语义。
/// </para>
/// </remarks>
public sealed class AcpOutputFailureRegistry
{
    private sealed class Entry
    {
        public readonly object Gate = new();
        public string? Error;
    }

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    /// <summary>开始跟踪一条 prompt 的输出失败；同会话上一条状态被替换。</summary>
    public void Begin(string sessionId)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        _entries[sessionId] = new Entry();
    }

    /// <summary>
    /// 观察一次 assistant 输出投递失败。
    /// </summary>
    /// <param name="sessionId">失败事件所属会话。</param>
    /// <param name="eventTurn">失败事件自己的回合号。</param>
    /// <param name="activeTurn">失败事件到达时这条 prompt 认领的回合；没有在途回合时为 <see langword="null"/>。</param>
    /// <param name="failure">摊平后的失败文本。</param>
    /// <returns>这条失败是否被当前 prompt 认领。</returns>
    public bool Observe(string sessionId, long eventTurn, long? activeTurn, string failure)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        ArgumentNullException.ThrowIfNull(failure);
        if (activeTurn is null || activeTurn != eventTurn)
        {
            return false;
        }

        if (!_entries.TryGetValue(sessionId, out var entry))
        {
            return false;
        }

        lock (entry.Gate)
        {
            // 上游 ??=：同一个 prompt 的第一次失败留下，后续不改写。
            if (entry.Error is not null)
            {
                return true;
            }

            entry.Error = failure;
            return true;
        }
    }

    /// <summary>取出并摘掉当前 prompt 的首个输出失败；没有返回 <see langword="null"/>。</summary>
    public string? Take(string sessionId)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        if (!_entries.TryRemove(sessionId, out var entry))
        {
            return null;
        }

        lock (entry.Gate) return entry.Error;
    }

    /// <summary>无条件结束跟踪（失败路径也走这里）。</summary>
    public void End(string sessionId)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        _entries.TryRemove(sessionId, out _);
    }

    /// <summary>当前已认领的首错（判据可观察）。</summary>
    public string? Error(string sessionId)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        if (!_entries.TryGetValue(sessionId, out var entry)) return null;
        lock (entry.Gate) return entry.Error;
    }

    /// <summary>这条会话是否还有在跟踪的 prompt（判据可观察）。</summary>
    public bool IsTracking(string sessionId)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        return _entries.ContainsKey(sessionId);
    }
}
