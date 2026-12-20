namespace Dsh.Acp;

using System.Collections.Concurrent;

/// <summary>
/// 取消完成归属表（上游 <c>inflight.cancellationDone</c> 的宿主面）。
/// </summary>
/// <remarks>
/// <para>
/// <c>session/cancel</c> 不是“取消令牌一发就算完”：上游 <c>settleAfterQuiescence</c> 在
/// <see langword="isCancelled"/> 后还要 <c>await cancellationDone</c>，等代理真的回到 idle，
/// 才 resolve <c>stopReason: cancelled</c>。本表把这个等待点从纯规则门
/// <see cref="AcpCancelCompletionGate"/> 接成生产路径里的真信号：事件源是桥订阅的
/// <c>agent/status</c>，门是引用相等所有权门 ＋ <see cref="AcpCancelCompletionGate.ShouldComplete"/>，
/// 后果是取消的 prompt 响应被扣住直到 idle（或 idle-start 立即完成）。
/// </para>
/// <para>
/// 每条 prompt 一行；<see cref="End"/> 立即摘表，迟到的 status 不会落到下一条 prompt。
/// 跨线程（status 事件分发与 JSON-RPC 请求）在同一把会话内锁上完成。
/// </para>
/// </remarks>
public sealed class AcpCancelCompletionRegistry
{
    /// <summary>兜底超时：代理不回 idle 时不能把取消的 prompt 永久挂住。</summary>
    public static readonly TimeSpan CompletionTimeout = TimeSpan.FromSeconds(5);

    // 上游 cancellationDone.promise 在没有取消时永久挂起；没 entry 的会话必须保持这个形状，
    // 不能返回 Task.CompletedTask（会让 WhenAny 当场赢、把 quiescence 循环提前拆掉）。
    private static readonly Task NeverCompletes =
        new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously).Task;

    private sealed class Entry
    {
        public readonly object Gate = new();
        public readonly TaskCompletionSource Done =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool MessageQueued;
        public bool AdmissionAborted;
        public bool CancelStartedIdle;
        public bool Completed;
    }

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    /// <summary>开始跟踪一条 prompt 的取消完成；同会话上一条状态被替换。</summary>
    public void Begin(string sessionId)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        _entries[sessionId] = new Entry();
    }

    /// <summary>消息已过准入并排进执行器。</summary>
    public void MarkQueued(string sessionId)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        if (_entries.TryGetValue(sessionId, out var entry))
        {
            lock (entry.Gate)
            {
                entry.MessageQueued = true;
            }
        }
    }

    /// <summary>
    /// 一次 <c>session/cancel</c> 落到这条 prompt：<paramref name="agentWasIdle"/> 是取消瞬间
    /// 代理是否已经 idle（上游 <c>cancelStartedIdle</c>）。
    /// </summary>
    /// <returns>本次取消是否让完成信号立刻成立。</returns>
    public bool Cancel(string sessionId, bool agentWasIdle)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        if (!_entries.TryGetValue(sessionId, out var entry))
        {
            return false;
        }

        lock (entry.Gate)
        {
            entry.AdmissionAborted = true;
            entry.CancelStartedIdle = agentWasIdle;

            // 上游两种情况立即完成：消息尚未入队（没有真工作要收），
            // 以及从 idle 发起的取消（agent.whenIdle() 当场 resolve）。
            if (!entry.MessageQueued || agentWasIdle)
            {
                return CompleteLocked(entry);
            }

            return entry.Completed;
        }
    }

    /// <summary>
    /// 观察一次代理状态迁移；只有经所有权门确认的代理才能推动这条 prompt 的完成。
    /// </summary>
    /// <returns>这次状态是否结算了完成信号。</returns>
    public bool ObserveAgentStatus(string sessionId, bool statusIdle)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        if (!_entries.TryGetValue(sessionId, out var entry))
        {
            return false;
        }

        lock (entry.Gate)
        {
            if (entry.Completed
                || !AcpCancelCompletionGate.ShouldComplete(
                    hasInflight: true,
                    entry.MessageQueued,
                    entry.AdmissionAborted,
                    statusIdle,
                    entry.CancelStartedIdle))
            {
                return false;
            }

            return CompleteLocked(entry);
        }
    }

    /// <summary>
    /// 取消结算前等待完成信号；没有在途取消记录时立即返回。
    /// </summary>
    /// <remarks>
    /// 不能用触发这次取消的令牌当等待令牌——它已经 cancelled，交给
    /// <c>Task.WaitAsync(timeout, token)</c> 会当场抛 <see cref="OperationCanceledException"/>，
    /// 把"等 idle"整段跳过。上游 <c>await cancellationDone</c> 同样不挂任何取消令牌；
    /// 这里只用超时兜底防代理永远不回 idle 时挂死。
    /// </remarks>
    public async Task WaitAsync(string sessionId)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        if (!_entries.TryGetValue(sessionId, out var entry))
        {
            return;
        }

        Task done;
        lock (entry.Gate)
        {
            if (entry.Completed) return;
            done = entry.Done.Task;
        }

        try
        {
            await done.WaitAsync(CompletionTimeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // 代理没有回 idle：不能让取消的 prompt 永久挂住。
        }
    }

    /// <summary>
    /// §1101：当前在途消息是否已经过准入并入队（上游 <c>inflight.messageQueued</c>）。
    /// close 据此决定是否还要 <c>agent.cancel({ kind: 'user' })</c>。
    /// </summary>
    public bool IsMessageQueued(string sessionId)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        if (!_entries.TryGetValue(sessionId, out var entry))
        {
            return false;
        }

        lock (entry.Gate) return entry.MessageQueued;
    }

    /// <summary>
    /// 上游 <c>isCancelled()</c>：准入令牌是否已经 abort（取消已发出，但代理未必已回 idle）。
    /// 与 <see cref="IsCompleted"/> 分开——取消发出不等于 cancellationDone 完成。
    /// </summary>
    public bool IsAborted(string sessionId)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        if (!_entries.TryGetValue(sessionId, out var entry)) return false;
        lock (entry.Gate) return entry.AdmissionAborted;
    }

    /// <summary>
    /// 上游 <c>cancellationDone.promise</c>：完成信号本身，供 quiescence 循环 WhenAny 竞速。
    /// 没有在途取消时永久挂起，与上游 promise 的形状一致；带超时的等待用 <see cref="WaitAsync"/>。
    /// </summary>
    public Task CancellationTask(string sessionId)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        return _entries.TryGetValue(sessionId, out var entry) ? entry.Done.Task : NeverCompletes;
    }

    /// <summary>无条件结束跟踪（结算/失败路径都走这里）。</summary>
    public void End(string sessionId)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        _entries.TryRemove(sessionId, out _);
    }

    /// <summary>这条 prompt 的完成信号是否已经成立（判据可观察）。</summary>
    public bool IsCompleted(string sessionId)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        if (!_entries.TryGetValue(sessionId, out var entry)) return false;
        lock (entry.Gate) return entry.Completed;
    }

    private static bool CompleteLocked(Entry entry)
    {
        if (entry.Completed) return false;
        entry.Completed = true;
        entry.Done.TrySetResult();
        return true;
    }
}
