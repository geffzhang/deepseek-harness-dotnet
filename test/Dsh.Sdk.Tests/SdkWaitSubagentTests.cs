namespace Dsh.Sdk.Tests;

using System.Text.Json.Nodes;
using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Cordis;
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
}
