namespace Dsh.Acp.Tests;

using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Session;

/// <summary>
/// §1101 判据夹具：close 编排只需要 id、会话引用与 <see cref="WhenIdleAsync"/> 的最小代理替身；
/// 其余成员读到即抛，避免" fixture 静默返回空值让断言假通过"。
/// </summary>
internal sealed class MinimalAgent(SessionId id, Action? whenIdle = null) : IAgent
{
    /// <summary>本代理的身份。</summary>
    public SessionId Id { get; } = id;

    /// <summary>未用到的循环选项。</summary>
    public AgentOptions Options { get; } = new();

    /// <summary>本代理的会话引用。</summary>
    public Session Session { get; } = Session.Create(id);

    /// <summary>不在本夹具职责内。</summary>
    public IInbox Inbox => throw new NotSupportedException("fixture agent holds no inbox");

    /// <summary>本代理恒空闲。</summary>
    public AgentStatus Status => AgentStatus.Idle;

    /// <summary>本代理的宿主上下文。</summary>
    public Context Ctx { get; } = new();

    /// <summary>不在本夹具职责内。</summary>
    public void Cancel(AgentCancelCause cause, CancelOptions? options = null) =>
        throw new NotSupportedException("fixture agent never cancels");

    /// <summary>记录一次活动排空阶段的 <c>whenIdle()</c> 并立即完成。</summary>
    public Task WhenIdleAsync()
    {
        whenIdle?.Invoke();
        return Task.CompletedTask;
    }

    /// <summary>不在本夹具职责内。</summary>
    public Task<T> RunMaintenanceAsync<T>(Func<CancellationToken, Task<T>> task) =>
        throw new NotSupportedException("fixture agent runs no maintenance");

    /// <summary>不在本夹具职责内。</summary>
    public void Send(UserMessage message, InboxTarget target, bool wakeup) =>
        throw new NotSupportedException("fixture agent sends no message");

    /// <summary>不在本夹具职责内。</summary>
    public void Followup(UserMessage message) =>
        throw new NotSupportedException("fixture agent schedules no followup");

    /// <summary>不在本夹具职责内。</summary>
    public void Steer(UserMessage message) =>
        throw new NotSupportedException("fixture agent steers no turn");

    /// <summary>不在本夹具职责内。</summary>
    public void Inject(UserMessage message) =>
        throw new NotSupportedException("fixture agent injects no context");
}

/// <summary>
/// §1101 判据夹具：由判据在调用点决定返回哪个 <see cref="AgentHandle"/> 的代理工厂
/// （用于造出句柄释放失败等真实工厂难以制造的阶段失败）。
/// </summary>
internal sealed class InlineAgentFactory(Func<CreateAgentOptions, AgentHandle> create) : AgentFactory
{
    /// <summary>按调用点给出的工厂方法创建代理句柄。</summary>
    public Task<AgentHandle> CreateAgentAsync(Context ownerCtx, CreateAgentOptions options) =>
        Task.FromResult(create(options));

    /// <summary>本夹具不覆盖恢复路径。</summary>
    public Task<AgentHandle> ResumeAsync(Context ownerCtx, ResumeAgentOptions options) =>
        Task.FromException<AgentHandle>(new NotSupportedException("fixture factory never resumes"));
}
