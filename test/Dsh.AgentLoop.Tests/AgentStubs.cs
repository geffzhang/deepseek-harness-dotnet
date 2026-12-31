namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Session;

/// <summary>判据用的代理替身：只要真的被用到的那几个成员，其余一律喊出来。</summary>
/// <remarks>
/// <para>
/// <b>没有实现的成员不返回空实现，而是抛。</b> 上游那份 spec 用 <c>as Agent</c>
/// 把整个对象投过去（缺的字段运行时是 <c>undefined</c>）；C# 必须逐个实现，
/// 于是"这一支用不到"只能靠<b>读到就炸</b>来表达。返回一个空的 inbox 会安静得多，
/// 但那样一条"没有待处理输入"的断言会在一个从未被写过的 inbox 上通过。
/// </para>
/// <para>
/// <b>取消被记下来，因为它是唯一需要观察的行为。</b> 归档准入那一片要判
/// "谁被取消、带什么原因、带不带 <c>keepInbox</c>"，把记录做在这里比每个用例各抄一遍强。
/// </para>
/// </remarks>
internal sealed class TestAgent : IAgent
{
    private readonly List<(AgentCancelCause Cause, CancelOptions? Options)> _cancels = [];
    private readonly bool _throwsOnCancel;

    /// <summary>造一个空闲的代理替身。</summary>
    /// <param name="rawId">代理 id 的原始字符串。</param>
    /// <param name="ctx">代理级上下文；省略时新建一个。</param>
    /// <param name="sessionId">会话 id 的原始字符串；省略时与 <paramref name="rawId"/> 同值。</param>
    /// <param name="session">显式给的会话；省略时按 id 新建（归档准入判据用它铺带血缘的头）。</param>
    /// <param name="throwsOnCancel">为真时 <see cref="Cancel"/> 抛出（判"一个孩子拒绝取消"）。</param>
    /// <remarks>
    /// <b>两个 id 之所以能分开给，是因为注册表有一条判据专门判它们不一致。</b>
    /// 只给一个参数的话，那条"身份对不上就拒收"的用例只能自己再写一个替身——
    /// 而那份替身会把这个替身里"id 与 session 同源"这个唯一重要的关系漏掉。
    /// </remarks>
    public TestAgent(string rawId, Context? ctx = null, string? sessionId = null, Session? session = null,
        bool throwsOnCancel = false)
    {
        Id = new SessionId(rawId);
        Session = session ?? Session.Create(new SessionId(sessionId ?? rawId));
        Ctx = ctx ?? new Context();
        _throwsOnCancel = throwsOnCancel;
    }

    /// <inheritdoc />
    public SessionId Id { get; }

    /// <inheritdoc />
    public AgentOptions Options { get; init; } = new();

    /// <inheritdoc />
    public Session Session { get; }

    /// <inheritdoc />
    public IInbox Inbox =>
        throw new NotSupportedException("this agent double holds no pending input");

    /// <inheritdoc />
    public AgentStatus Status { get; private set; } = AgentStatus.Idle;

    /// <inheritdoc />
    public Context Ctx { get; }

    /// <summary>每一次取消的调用记录，按调用顺序。</summary>
    public IReadOnlyList<(AgentCancelCause Cause, CancelOptions? Options)> Cancels => _cancels;

    /// <summary>把状态翻到另一个值（上游替身的 <c>setStatus</c>）。</summary>
    /// <param name="status">新状态。</param>
    /// <remarks>只改状态、不发 <c>agent/status</c>：真正发那条通知的是驱动器，不是状态本身。</remarks>
    public void SetStatus(AgentStatus status) => Status = status;

    /// <inheritdoc />
    public void Cancel(AgentCancelCause cause, CancelOptions? options = null)
    {
        if (_throwsOnCancel)
        {
            throw new InvalidOperationException("child refuses cancel");
        }

        _cancels.Add((cause, options));
    }

    /// <inheritdoc />
    public Task WhenIdleAsync() => Task.CompletedTask;

    /// <inheritdoc />
    public Task<T> RunMaintenanceAsync<T>(Func<CancellationToken, Task<T>> task)
    {
        ArgumentNullException.ThrowIfNull(task);
        return task(CancellationToken.None);
    }

    /// <inheritdoc />
    public void Send(UserMessage message, InboxTarget target, bool wakeup)
    {
    }

    /// <inheritdoc />
    public void Followup(UserMessage message)
    {
    }

    /// <inheritdoc />
    public void Steer(UserMessage message)
    {
    }

    /// <inheritdoc />
    public void Inject(UserMessage message)
    {
    }
}

/// <summary>只收警告的日志去处，替代上游的 <c>ctx.logger.warn = vi.fn()</c>。</summary>
internal sealed class WarningSink : ILogSink
{
    /// <summary>收到的警告文案，按到达顺序。</summary>
    public List<string> Messages { get; } = [];

    public TaskCompletionSource WarningReceived { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <inheritdoc />
    public void Write(LogEntry entry)
    {
        if (entry.Level == LogLevel.Warning)
        {
            Messages.Add(entry.Message);
            WarningReceived.TrySetResult();
        }
    }
}
