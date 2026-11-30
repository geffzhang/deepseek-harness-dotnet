namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Session;

/// <summary>
/// subagents 表的最小边界：空后代集返回 false，不把"没有孩子"说成 join 过工作。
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

    private sealed class FakeAgent(string id) : IAgent
    {
        public SessionId Id { get; } = new(id);

        public AgentOptions Options => throw new NotSupportedException();

        public Session Session { get; } = Session.Create(new SessionId(id));

        public IInbox Inbox => throw new NotSupportedException();

        public AgentStatus Status => AgentStatus.Idle;

        public Context Ctx { get; } = new();

        public void Cancel(AgentCancelCause cause, CancelOptions? options = null) =>
            throw new NotSupportedException();

        public Task WhenIdleAsync() => Task.CompletedTask;

        public Task<T> RunMaintenanceAsync<T>(Func<CancellationToken, Task<T>> task) =>
            throw new NotSupportedException();

        public void Send(UserMessage message, InboxTarget target, bool wakeup) =>
            throw new NotSupportedException();

        public void Followup(UserMessage message) => throw new NotSupportedException();

        public void Steer(UserMessage message) => throw new NotSupportedException();

        public void Inject(UserMessage message) => throw new NotSupportedException();
    }
}
