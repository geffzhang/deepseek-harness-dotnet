namespace Dsh.Session.CheckpointPolicy.Tests;

using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Session;
using Dsh.Session.Persistence;
using Dsh.SystemPrompt;

/// <summary>
/// 只提供 <c>sessionPersistence</c> 这个**服务存在性**的假后端（上游 <c>TestPersistence</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它一次都不会被调用，这正是它存在的理由。</b> 上游的注释写得很清楚：策略只需要"服务在场"
/// （否则 fiber 不会激活），真正的检查点走的是 <c>ctx.sessions.flush</c>，而那是
/// <see cref="SessionStore"/> 分发的 <c>session/flush</c> 事件——判据自己挂一个监听器就能观测。
/// 于是五个原语里除了 <see cref="FlushAsync"/> 之外全部**拒绝**：要让"策略绕过会话存储、
/// 直接调后端"这条路一旦发生就红，而不是静默地成功。
/// </para>
/// <para>
/// <b><see cref="FlushAsync"/> 也解析成功，但那不是"用到了它"。</b> 上游同一份替身把它写成
/// <c>resolve()</c>，理由是"没有句柄被打开过，所以后端没有任何东西可 flush"。本仓照抄：
/// 写成拒绝的话，一旦有人往 <see cref="SessionStore"/> 里装一个"每次检查点都顺手调后端"的实现，
/// 判据会以一条**看起来像夹具坏了**的异常失败。
/// </para>
/// </remarks>
internal sealed class TestPersistence(Context ctx) : SessionPersistence(ctx)
{
    /// <summary>上游 <c>create()</c>：本夹具从不创建存储会话。</summary>
    public override Task<ISessionHandle> CreateAsync(
        SessionHeader header,
        SessionLogOffset? inheritedEventCount = null,
        CancellationToken cancellationToken = default) =>
        Task.FromException<ISessionHandle>(new NotSupportedException("the checkpoint policy never opens a store handle"));

    /// <summary>上游 <c>open()</c>：同上。</summary>
    public override Task<ISessionHandle> OpenAsync(
        SessionId id,
        SessionAccess access,
        CancellationToken cancellationToken = default) =>
        Task.FromException<ISessionHandle>(new NotSupportedException("the checkpoint policy never opens a store handle"));

    /// <summary>上游 <c>flush()</c>：解析成功（本夹具没有持有任何写句柄）。</summary>
    public override Task FlushAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    /// <summary>上游 <c>stat()</c>：一律"看不见"。</summary>
    public override Task<SessionPersistenceSnapshot?> StatAsync(
        SessionId id,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<SessionPersistenceSnapshot?>(null);

    /// <summary>上游 <c>list()</c>：空表。</summary>
    public override Task<IReadOnlyList<SessionPersistenceSnapshot>> ListAsync(
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<SessionPersistenceSnapshot>>([]);
}

/// <summary>
/// 把"适配器被调用了"记进同一个顺序表的假适配器（上游 <c>RecordingAdapter</c>）。
/// </summary>
/// <remarks>
/// <b>它记的是"构造下游流时被叫到"这件事，不是"产出了一个 chunk"。</b> 上游那条判据的关键
/// 断言是"检查点没完成时 <c>order</c> 里没有 <c>adapter</c>"——也就是适配器**一次都没被请求**。
/// 把这个 push 写在 <c>yield</c> 之后会让它在消费者拉第一个 chunk 时才发生，而那已经晚了：
/// 判据要的是"请求发出去了没有"。
/// </remarks>
internal sealed class RecordingAdapter(List<string> order) : LlmAdapter
{
    /// <inheritdoc />
    public override async IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options)
    {
        order.Add("adapter");
        await Task.CompletedTask.ConfigureAwait(false);
        yield return new FinishChunk(StopFinish.Instance);
    }
}

/// <summary>
/// "一个能给出会话的主体"——上游那些判据里 <c>{ session } as Agent</c> 的等价物。
/// </summary>
/// <remarks>
/// <b>它只需要满足 <see cref="IPromptSubject"/>。</b> 这个插件从 <c>exec.agent</c> 上唯一读的东西
/// 就是会话；收窄到最小契约之后，夹具不必实现半个代理（<see cref="TestAgent"/> 那份重量
/// 只有 <c>agent/pre-step</c> 那条判据需要，因为它的载荷类型要求一个真 <see cref="IAgent"/>）。
/// </remarks>
internal sealed class SessionOwner(Session session) : IPromptSubject
{
    /// <inheritdoc />
    public Session Session { get; } = session;
}

/// <summary>判据用的代理替身：只要 <see cref="Session"/> 是真的，其余一律抛。</summary>
/// <remarks>
/// <b>没实现的成员一律抛，不返回空实现。</b> 与 <c>AgentStubs</c> / <c>Approval.Harness</c>
/// 同一条理由：被安静实现的成员会让"这个插件其实读了 <see cref="Status"/> 之类的字段"
/// 这种事永远不会红。
/// </remarks>
internal sealed class TestAgent(Session session) : IAgent
{
    /// <inheritdoc />
    public SessionId Id => Session.Id;

    /// <inheritdoc />
    public AgentOptions Options => throw new NotSupportedException("the checkpoint policy never reads agent options");

    /// <inheritdoc />
    public Session Session { get; } = session;

    /// <inheritdoc />
    public IInbox Inbox => throw new NotSupportedException("the checkpoint policy never reads the inbox");

    /// <inheritdoc />
    public AgentStatus Status => throw new NotSupportedException("the checkpoint policy never reads agent status");

    /// <inheritdoc />
    public Context Ctx { get; } = new();

    /// <inheritdoc />
    public void Cancel(AgentCancelCause cause, CancelOptions? options = null) =>
        throw new NotSupportedException("the checkpoint policy never cancels an agent");

    /// <inheritdoc />
    public Task WhenIdleAsync() => throw new NotSupportedException("the checkpoint policy never waits for idle");

    /// <inheritdoc />
    public Task<T> RunMaintenanceAsync<T>(Func<CancellationToken, Task<T>> task) =>
        throw new NotSupportedException("the checkpoint policy never runs maintenance");

    /// <inheritdoc />
    public void Send(UserMessage message, InboxTarget target, bool wakeup) =>
        throw new NotSupportedException("the checkpoint policy never sends input");

    /// <inheritdoc />
    public void Followup(UserMessage message) =>
        throw new NotSupportedException("the checkpoint policy never queues input");

    /// <inheritdoc />
    public void Steer(UserMessage message) =>
        throw new NotSupportedException("the checkpoint policy never steers an agent");

    /// <inheritdoc />
    public void Inject(UserMessage message) =>
        throw new NotSupportedException("the checkpoint policy never injects input");
}
