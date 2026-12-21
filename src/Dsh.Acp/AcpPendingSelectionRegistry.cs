namespace Dsh.Acp;

using System.Collections.Concurrent;
using Dsh.AgentLoop;

/// <summary>
/// 在途 prompt 的待钉住选择表（上游 <c>AcpSession.pendingSelections: Map&lt;message.id, ModelSelection&gt;</c>）。
/// </summary>
/// <remarks>
/// <para>
/// 上游 <c>prompt()</c> 在准入期 <c>modelControl.snapshot()</c> 得到本次路由，但**不立刻钉住**，
/// 而是把它按 <c>message.id</c> 存进 <c>pendingSelections</c>；代理认领那条消息时
/// （<c>onInboxClaimed(message, turn)</c>）才取出并删除，再把该快照钉到代理分配的回合上
/// （<c>modelControl.pinTurn(turn, selection)</c>）。这样回合号用代理的真回合，且中途的
/// <c>set_config</c> 不会改掉本回合已准入的路由。
/// </para>
/// <para>
/// <b>⚠️ 形状差（按 §198 改钉等价后果、不新增号）：</b> 上游用 <c>message.id</c> 关联
/// claimed 与 pending；本仓每会话至多一条在途 prompt（single flight），故以 sessionId
/// 归属即可等价——同会话不可能有第二条 prompt 来抢这次 claim。且 ACP 层执行器不回传
/// <c>message.id</c>（<see cref="AcpPromptResult"/> 无该字段），因此没有可比的 id。
/// </para>
/// <para>
/// 入口 <see cref="Set"/> 在准入期写入快照，出口 <see cref="Take"/> 在认领时取一即删
/// （重复 claim 不再钉第二份），<see cref="Clear"/> 在 close 时丢弃未认领的残留；
/// 跨线程访问（事件分发与 JSON-RPC 请求）在同一把会话内锁上完成。
/// </para>
/// </remarks>
public sealed class AcpPendingSelectionRegistry
{
    private sealed class Entry
    {
        public readonly object Gate = new();
        public ModelSelection? Selection;
    }

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    /// <summary>准入期存入一份选择快照；同会话的上一条未认领快照被替换。</summary>
    /// <param name="sessionId">会话身份。</param>
    /// <param name="selection">准入期脱钩的路由副本。</param>
    public void Set(string sessionId, ModelSelection selection)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        ArgumentNullException.ThrowIfNull(selection);
        if (!_entries.TryGetValue(sessionId, out var entry))
        {
            entry = _entries.GetOrAdd(sessionId, _ => new Entry());
        }

        lock (entry.Gate)
        {
            entry.Selection = selection with { };
        }
    }

    /// <summary>认领时取出并删除待钉住选择；没有或已取过返回 <see langword="null"/>。</summary>
    /// <param name="sessionId">会话身份。</param>
    /// <returns>准入期快照，取一次即删。</returns>
    public ModelSelection? Take(string sessionId)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        if (!_entries.TryRemove(sessionId, out var entry))
        {
            return null;
        }

        lock (entry.Gate)
        {
            return entry.Selection;
        }
    }

    /// <summary>close 时丢弃未认领的残留选择。</summary>
    /// <param name="sessionId">会话身份。</param>
    public void Clear(string sessionId)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        _entries.TryRemove(sessionId, out _);
    }

    /// <summary>当前是否仍有一份未认领的快照（判据可观察）。</summary>
    /// <param name="sessionId">会话身份。</param>
    public bool HasPending(string sessionId)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        if (!_entries.TryGetValue(sessionId, out var entry)) return false;
        lock (entry.Gate) return entry.Selection is not null;
    }
}
