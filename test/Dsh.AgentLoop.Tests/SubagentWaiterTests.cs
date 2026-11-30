namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Session;

/// <summary>
/// subagents 表的最小边界：空后代集、在世后代收敛，以及 parked inbox 不阻塞完成。
/// </summary>
public sealed class SubagentWaiterTests
{
    [Fact]
    public async Task T2550AnEmptyRegistryReportsNoJoinedChildren()
    {
        var ctx = new Context();
        _ = new AgentRegistry(ctx);
        var waiter = new SubagentWaiter(ctx);

        Assert.False(await waiter.WaitForChildrenAsync(new FakeAgent("p")));

        await ctx.Fiber.DisposeAsync();
    }

    [Fact]
    public async Task T2552ARegisteredChildIsJoinedEvenWithParkedInbox()
    {
        var (ctx, registry, factory) = CreateRegistry();
        var parent = await registry.CreateAsync(ctx, NewOptions("p"));
        await registry.CreateAsync(ctx, NewOptions("c", parent.Agent));
        factory.BySession["c"].Inbox = new ParkedInbox();
        var waiter = new SubagentWaiter(ctx);

        Assert.True(await waiter.WaitForChildrenAsync(parent.Agent));
        Assert.True(factory.BySession["c"].WhenIdleCalls > 0);

        await ctx.Fiber.DisposeAsync();
    }

    [Fact]
    public async Task T2553AChildThatNeverGoesIdleKeepsTheWaitOpen()
    {
        var (ctx, registry, factory) = CreateRegistry();
        var parent = await registry.CreateAsync(ctx, NewOptions("p"));
        await registry.CreateAsync(ctx, NewOptions("c", parent.Agent));
        factory.BySession["c"].IdleGate = new TaskCompletionSource().Task;
        var waiter = new SubagentWaiter(ctx);

        var waiting = waiter.WaitForChildrenAsync(parent.Agent);
        Assert.False(waiting.IsCompleted);

        await ctx.Fiber.DisposeAsync();
    }

    private static (Context Ctx, AgentRegistry Registry, FakeFactory Factory) CreateRegistry()
    {
        var ctx = new Context();
        var registry = new AgentRegistry(ctx);
        var factory = new FakeFactory(registry);
        _ = registry.SetFactory(factory);
        return (ctx, registry, factory);
    }

    private static CreateAgentOptions NewOptions(string id, IAgent? parent = null) =>
        new() { SessionId = new SessionId(id), ParentAgent = parent, AgentOptions = new AgentOptions() };

    private sealed class FakeFactory(AgentRegistry registry) : AgentFactory
    {
        public Dictionary<string, FakeAgent> BySession { get; } = new(StringComparer.Ordinal);

        public Task<AgentHandle> CreateAgentAsync(Context ownerCtx, CreateAgentOptions options)
        {
            var agent = new FakeAgent(options.SessionId.Value);
            var detach = registry.Enter(agent, options.ParentAgent);
            BySession[options.SessionId.Value] = agent;
            return Task.FromResult(new AgentHandle(agent, () =>
            {
                detach();
                return Task.CompletedTask;
            }));
        }

        public Task<AgentHandle> ResumeAsync(Context ownerCtx, ResumeAgentOptions options) =>
            throw new NotSupportedException("this fixture only creates agents");
    }

    private sealed class FakeInbox : IInbox
    {
        public IReadOnlyList<UserMessage> NextTurn { get; } = [];

        public IReadOnlyList<UserMessage> NextStep { get; } = [];

        public bool HasPending => false;

        public void Clear() => throw new NotSupportedException();

        public IReadOnlyList<UserMessage> Splice(
            InboxTarget target,
            int start,
            int deleteCount,
            IReadOnlyList<UserMessage> inserted) =>
            throw new NotSupportedException("wait never splices");

        public IReadOnlyList<UserMessage> Claim(InboxTarget target, long turn) =>
            throw new NotSupportedException("wait never claims");

        public void Append(InboxTarget target, UserMessage message) =>
            throw new NotSupportedException("wait never appends");

        public void Prepend(InboxTarget target, UserMessage message) =>
            throw new NotSupportedException("wait never prepends");

        public bool Replace(MessageId messageId, UserMessage newMessage) =>
            throw new NotSupportedException("wait never replaces");

        public bool Remove(MessageId messageId) => throw new NotSupportedException("wait never removes");
    }

    private sealed class ParkedInbox : IInbox
    {
        private static readonly UserMessage Parked = new(
            new MessageId("parked"), [], UserMessageSource.Instance);

        public IReadOnlyList<UserMessage> NextTurn => [Parked];

        public IReadOnlyList<UserMessage> NextStep => [];

        public bool HasPending => true;

        public void Clear() => throw new NotSupportedException();

        public IReadOnlyList<UserMessage> Splice(
            InboxTarget target,
            int start,
            int deleteCount,
            IReadOnlyList<UserMessage> inserted) =>
            throw new NotSupportedException("wait never splices");

        public IReadOnlyList<UserMessage> Claim(InboxTarget target, long turn) =>
            throw new NotSupportedException("wait never claims");

        public void Append(InboxTarget target, UserMessage message) =>
            throw new NotSupportedException("wait never appends");

        public void Prepend(InboxTarget target, UserMessage message) =>
            throw new NotSupportedException("wait never prepends");

        public bool Replace(MessageId messageId, UserMessage newMessage) =>
            throw new NotSupportedException("wait never replaces");

        public bool Remove(MessageId messageId) => throw new NotSupportedException("wait never removes");
    }

    private sealed class FakeAgent(string id) : IAgent
    {
        public int WhenIdleCalls { get; private set; }

        public Task? IdleGate { get; set; }

        public IInbox Inbox { get; set; } = new FakeInbox();

        public SessionId Id { get; } = new(id);

        public AgentOptions Options => new();

        public Session Session { get; } = Session.Create(new SessionId(id));

        public AgentStatus Status => AgentStatus.Idle;

        public Context Ctx { get; } = new();

        public void Cancel(AgentCancelCause cause, CancelOptions? options = null) =>
            throw new NotSupportedException();

        public async Task WhenIdleAsync()
        {
            WhenIdleCalls += 1;
            if (IdleGate is not null) await IdleGate;
        }

        public Task<T> RunMaintenanceAsync<T>(Func<CancellationToken, Task<T>> task) =>
            throw new NotSupportedException();

        public void Send(UserMessage message, InboxTarget target, bool wakeup) =>
            throw new NotSupportedException();

        public void Followup(UserMessage message) => throw new NotSupportedException();

        public void Steer(UserMessage message) => throw new NotSupportedException();

        public void Inject(UserMessage message) => throw new NotSupportedException();
    }
}
