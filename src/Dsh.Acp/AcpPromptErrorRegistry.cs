namespace Dsh.Acp;

using System.Collections.Concurrent;
using System.Linq;
using System.Threading.Tasks;

/// <summary>
/// 在途 ACP prompt 的 agent 错误归属表（上游 <c>AcpSession.inflight</c> 的错误半边）。
/// </summary>
/// <remarks>
/// <para>
/// 让 <c>agent/error</c> 的生产订阅与 <c>session/prompt</c> 的结算共用同一份状态：
/// 只有已经准入并排队的消息才把错误算到自己头上；准入期或别的会话的错误不串台。
/// </para>
/// <para>
/// 入口每次 <see cref="Begin"/> 都换一份新状态，出口 <see cref="End"/> 立即摘表，
/// 于是迟到的错误不会落到下一条 prompt 上。跨线程访问（事件分发与 JSON-RPC 请求）
/// 在同一把会话内锁上完成。
/// </para>
/// </remarks>
public sealed class AcpPromptErrorRegistry
{
    // 没有在途条目时给调用者一个永不完成的等待对象：错误没有被认领就不能唤醒结算。
    private static readonly Task NeverCompletes =
        new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously).Task;

    private sealed class Entry
    {
        public readonly object Gate = new();
        public AcpAgentErrorState Errors { get; } = new();
        public bool MessageQueued { get; set; }

        // §1108：上游 onAgentError 在记录 agentError 后立即 settleAfterQuiescence；
        // 本仓 executor 承担在途业务，这条信号让结算不必等一个挂住的 executor。
        public TaskCompletionSource ErrorSignal { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    /// <summary>开始跟踪一条 prompt；同会话的上一条状态被替换。</summary>
    public void Begin(string sessionId)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        _entries[sessionId] = new Entry();
    }

    /// <summary>消息已经过准入并排进 agent；此前到达的错误不归这条 prompt。</summary>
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

    /// <summary>观察一次错误；返回是否被当前 prompt 认领。</summary>
    public bool Observe(string sessionId, string errorChain)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        ArgumentNullException.ThrowIfNull(errorChain);
        if (!_entries.TryGetValue(sessionId, out var entry))
        {
            return false;
        }

        lock (entry.Gate)
        {
            var claimed = entry.Errors.ObserveAgentError(true, entry.MessageQueued, errorChain);
            if (claimed)
            {
                // 只唤醒真正认领这条错误的 prompt；准入期或别的会话的错误不驱动结算。
                entry.ErrorSignal.TrySetResult();
            }

            return claimed;
        }
    }

    /// <summary>
    /// §1108：取当前 prompt 的 agent 错误完成信号；没有在途条目时返回永不完成的任务。
    /// </summary>
    /// <param name="sessionId">会话身份。</param>
    /// <returns>错误被当前 prompt 认领时完成的任务。</returns>
    public Task ErrorSignal(string sessionId)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        return _entries.TryGetValue(sessionId, out var entry) ? entry.ErrorSignal.Task : NeverCompletes;
    }

    /// <summary>
    /// §1104：观察一个已提交的 <c>turn/end</c>——只有回合号与 claim 相同才清掉即时错误
    /// （上游 <c>onSessionEvent</c> 的 <c>inflight.agentError = undefined</c>）。
    /// </summary>
    /// <param name="sessionId">会话身份。</param>
    /// <param name="eventTurn">终局事件携带的回合号。</param>
    /// <param name="activeTurn">本条 prompt 当前认领的回合号；未认领时传 <see langword="null"/>。</param>
    /// <returns>这个 end 是否属于当前回合。</returns>
    public bool ObserveTurnEnd(string sessionId, long eventTurn, long? activeTurn)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        if (activeTurn is null)
        {
            return false;
        }

        if (!_entries.TryGetValue(sessionId, out var entry))
        {
            return false;
        }

        lock (entry.Gate)
        {
            return entry.Errors.ObserveTurnEnd(unchecked((int)eventTurn), unchecked((int)activeTurn.Value));
        }
    }

    /// <summary>取出并摘掉当前 prompt 的错误；没有错误返回 <see langword="null"/>。</summary>
    public string? Take(string sessionId)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        if (!_entries.TryRemove(sessionId, out var entry))
        {
            return null;
        }

        lock (entry.Gate)
        {
            return entry.Errors.Error;
        }
    }

    /// <summary>无条件结束跟踪（失败路径也走这里）。</summary>
    public void End(string sessionId)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        _entries.TryRemove(sessionId, out _);
    }

    /// <summary>把 .NET 异常写成上游 <c>errorChain</c> 的可比文本。</summary>
    public static string Describe(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return error switch
        {
            AggregateException aggregate when aggregate.InnerExceptions.Count > 0 =>
                string.Join("; ", aggregate.InnerExceptions.Select(Describe)),
            AggregateException aggregate => aggregate.Message,
            _ => string.IsNullOrEmpty(error.Message) ? error.GetType().Name : error.Message,
        };
    }
}
