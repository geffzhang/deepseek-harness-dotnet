namespace Dsh.Sdk.Tests;

using System.Text.Json.Nodes;
using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Sdk.Protocol;
using Dsh.Session;

/// <summary>
/// <c>session/wait</c> 真的调用 <c>subagents.waitForChildren</c>，并按返回值重查。
/// </summary>
public sealed class SdkWaitSubagentTests
{
    private const string ServerInfoJson =
        "{\"serverInfo\":{\"name\":\"deepseek-harness-sdk-runtime\",\"version\":\"0.0.1\"}}";

    private static JsonObject Baseline() =>
        new() { ["cwd"] = ".", ["provider"] = "mock", ["model"] = "mock" };

    private static JsonObject Wait() => new() { ["sessionId"] = "s" };

    [Fact]
    public async Task T2547TheWaiterSeesTheSameAgentAndAnEmptyResultCompletes()
    {
        var agent = new IdleAgent("s");
        var waiter = new RecordingSubagentWaiter();
        var pair = await ReadyAsync(agent, waiter);

        var result = (await pair.B.RequestAsync("session/wait", Wait()))?.ToJsonString();

        Assert.Equal("{}", result);
        Assert.Same(agent, Assert.Single(waiter.Calls));
        pair.Close();
    }

    [Fact]
    public async Task T2548AJoinResultForcesAnotherLoopInsteadOfEarlyCompletion()
    {
        var agent = new IdleAgent("s");
        var gate = new TaskCompletionSource();
        var entered = new TaskCompletionSource();
        var calls = 0;
        var waiter = new RecordingSubagentWaiter
        {
            Handler = async _ =>
            {
                var index = Interlocked.Increment(ref calls);
                entered.TrySetResult();
                await gate.Task;
                return index == 1; // 第一圈 join 过工作，第二圈空集。
            },
        };
        var pair = await ReadyAsync(agent, waiter);

        var waiting = pair.B.RequestAsync("session/wait", Wait());
        await entered.Task;
        Assert.False(waiting.IsCompleted);

        gate.SetResult();
        Assert.Equal("{}", (await waiting)?.ToJsonString());
        Assert.Equal(2, waiter.Calls.Count);
        Assert.All(waiter.Calls, call => Assert.Same(agent, call));
        pair.Close();
    }

    [Fact]
    public async Task T2549AWaiterFailurePropagatesWithoutWrapping()
    {
        var waiter = new RecordingSubagentWaiter
        {
            Handler = _ => throw new InvalidOperationException("subagents went away"),
        };
        var pair = await ReadyAsync(new IdleAgent("s"), waiter);

        var failure = await Assert.ThrowsAsync<JsonRpcResponseError>(
            () => pair.B.RequestAsync("session/wait", Wait()));

        Assert.Equal("subagents went away", failure.Message);
        pair.Close();
    }

    [Fact]
    public async Task T2562SessionWaitJoinsProductionSubagentMaterialization()
    {
        var ctx = new Context();
        var llm = new LlmRuntime(ctx);
        llm.RegisterAdapter(["mock"], new MinimalAdapter());
        var registry = new AgentRegistry(ctx);
        var factory = new GatedFactory(registry);
        registry.SetFactory(factory);
        var parent = new ProductionAgent("s");
        var detachParent = registry.Enter(parent, owner: null);
        _ = new SubagentWaiter(ctx);

        var pair = Pair.Create();
        var dispatcher = new SdkRequestDispatcher(SdkServer.CreateHandlers(ctx));
        pair.A.OnRequest((method, parameters) => dispatcher.HandleAsync(method, parameters));
        pair.Start();
        Assert.Equal(ServerInfoJson, (await pair.B.RequestAsync("initialize", Baseline()))?.ToJsonString());

        var creating = registry.CreateAsync(ctx, new CreateAgentOptions
        {
            SessionId = new SessionId("c"),
            ParentAgent = parent,
            AgentOptions = new AgentOptions(),
        });
        await factory.FactoryEntered.Task;

        var waiting = pair.B.RequestAsync("session/wait", Wait());
        factory.ReleaseFactory.TrySetResult();
        var child = await creating;
        var childAgent = (ProductionAgent)child.Agent;
        await childAgent.WhenIdleStarted.Task;
        Assert.False(waiting.IsCompleted);

        childAgent.Status = AgentStatus.Idle;
        childAgent.IdleGate.TrySetResult();
        Assert.Equal("{}", (await waiting)?.ToJsonString());

        await child.Dispose();
        detachParent();
        pair.Close();
        await ctx.Fiber.DisposeAsync();
    }

    private static async Task<Pair> ReadyAsync(IAgent agent, RecordingSubagentWaiter waiter)
    {
        var pair = Pair.Create();
        var handler = new SdkInitializeHandler(
            new NoopRouteValidator(),
            new SdkSessionDirectoryStub("r") { Agent = agent },
            new NoopWorkingDirectoryReader(),
            subagentWaiter: waiter);
        var dispatcher = new SdkRequestDispatcher(handler);
        pair.A.OnRequest((method, parameters) => dispatcher.HandleAsync(method, parameters));
        pair.Start();
        Assert.Equal(ServerInfoJson, (await pair.B.RequestAsync("initialize", Baseline()))?.ToJsonString());
        return pair;
    }

    private sealed class IdleAgent(string sessionId) : IAgent
    {
        public SessionId Id { get; } = new(sessionId);

        public AgentOptions Options => throw new NotSupportedException("wait never reads options");

        public Session Session { get; } = Session.Create(new SessionId(sessionId));

        public IInbox Inbox => throw new NotSupportedException("wait never reads the inbox");

        public AgentStatus Status => AgentStatus.Idle;

        public Context Ctx { get; } = new();

        public void Cancel(AgentCancelCause cause, CancelOptions? options = null) =>
            throw new NotSupportedException("wait never cancels");

        public Task WhenIdleAsync() => Task.CompletedTask;

        public Task<T> RunMaintenanceAsync<T>(Func<CancellationToken, Task<T>> task) =>
            throw new NotSupportedException("wait never runs maintenance");

        public void Send(UserMessage message, InboxTarget target, bool wakeup) =>
            throw new NotSupportedException("wait never sends");

        public void Followup(UserMessage message) =>
            throw new NotSupportedException("wait never queues input");

        public void Steer(UserMessage message) =>
            throw new NotSupportedException("wait never steers");

        public void Inject(UserMessage message) =>
            throw new NotSupportedException("wait never injects");
    }

    private sealed class MinimalAdapter : LlmAdapter
    {
        public override IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options) =>
            throw new NotSupportedException("unreachable");
    }

    private sealed class ProductionAgent(string sessionId, AgentStatus status = AgentStatus.Idle) : IAgent
    {
        public SessionId Id { get; } = new(sessionId);

        public AgentOptions Options => new();

        public Session Session { get; } = Session.Create(new SessionId(sessionId));

        public IInbox Inbox { get; } = new ParkedInbox();

        public AgentStatus Status { get; set; } = status;

        public Context Ctx { get; } = new();

        public TaskCompletionSource WhenIdleStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource IdleGate { get; } = CreateIdleGate(status);

        public void Cancel(AgentCancelCause cause, CancelOptions? options = null) =>
            throw new NotSupportedException("session/wait does not cancel agents");

        public Task WhenIdleAsync()
        {
            WhenIdleStarted.TrySetResult();
            return IdleGate.Task;
        }

        public Task<T> RunMaintenanceAsync<T>(Func<CancellationToken, Task<T>> task) =>
            throw new NotSupportedException("session/wait does not run maintenance");

        public void Send(UserMessage message, InboxTarget target, bool wakeup) =>
            throw new NotSupportedException("session/wait does not send messages");

        public void Followup(UserMessage message) =>
            throw new NotSupportedException("session/wait does not queue followups");

        public void Steer(UserMessage message) =>
            throw new NotSupportedException("session/wait does not steer messages");

        public void Inject(UserMessage message) =>
            throw new NotSupportedException("session/wait does not inject messages");

        private static TaskCompletionSource CreateIdleGate(AgentStatus status)
        {
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (status == AgentStatus.Idle)
            {
                gate.SetResult();
            }

            return gate;
        }
    }

    private sealed class GatedFactory(AgentRegistry registry) : AgentFactory
    {
        public TaskCompletionSource FactoryEntered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource ReleaseFactory { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<AgentHandle> CreateAgentAsync(Context ownerCtx, CreateAgentOptions options)
        {
            FactoryEntered.TrySetResult();
            await ReleaseFactory.Task;

            var agent = new ProductionAgent(options.SessionId.Value, AgentStatus.Running);
            var detach = registry.Enter(agent, options.ParentAgent);
            return new AgentHandle(agent, () =>
            {
                detach();
                return Task.CompletedTask;
            });
        }

        public Task<AgentHandle> ResumeAsync(Context ownerCtx, ResumeAgentOptions options) =>
            throw new NotSupportedException("the integration test creates a child");
    }

    private sealed class ParkedInbox : IInbox
    {
        private static readonly UserMessage Parked = new(
            new MessageId("parked"), [], UserMessageSource.Instance);

        public IReadOnlyList<UserMessage> NextTurn => [];

        public IReadOnlyList<UserMessage> NextStep => [Parked];

        public bool HasPending => true;

        public void Clear() => throw new NotSupportedException();

        public IReadOnlyList<UserMessage> Splice(
            InboxTarget target,
            int start,
            int deleteCount,
            IReadOnlyList<UserMessage> inserted) =>
            throw new NotSupportedException();

        public IReadOnlyList<UserMessage> Claim(InboxTarget target, long turn) =>
            throw new NotSupportedException();

        public void Append(InboxTarget target, UserMessage message) =>
            throw new NotSupportedException();

        public void Prepend(InboxTarget target, UserMessage message) =>
            throw new NotSupportedException();

        public bool Replace(MessageId messageId, UserMessage newMessage) =>
            throw new NotSupportedException();

        public bool Remove(MessageId messageId) => throw new NotSupportedException();
    }
}
