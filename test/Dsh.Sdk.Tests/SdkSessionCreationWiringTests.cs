namespace Dsh.Sdk.Tests;

using System.Text.Json.Nodes;

using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Cordis;

/// <summary>
/// 上游 <c>server.spec.ts:1204</c> / <c>:288-324</c> 的接线格：
/// 空表 prompt 会创建会话，shutdown 等在建落定、先排空后代、再逐个 dispose 本层句柄。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 判重：</b>并发合并与失败重试由 <c>SdkSessionCoordinatorTests</c> 判，
/// 订阅排空与失败聚合由 <c>SdkShutdownTeardownTests</c> 判；本片只判
/// 「组件真的接到了 handler 的 prompt / shutdown 上」这条线。
/// </para>
/// </remarks>
public sealed class SdkSessionCreationWiringTests
{
    private static readonly SdkInitializeRoute Route = new(".", "mock", "mock", null, null);

    private sealed class GrowingDirectory : ISdkSessionDirectory
    {
        private readonly Dictionary<string, IAgent> _live = new(StringComparer.Ordinal);

        public void Admit(string sessionId, IAgent agent) => _live[sessionId] = agent;

        public bool Has(string sessionId) => _live.ContainsKey(sessionId);

        public IAgent? Find(string sessionId) => _live.GetValueOrDefault(sessionId);

        public Exception? PendingFailure(string sessionId) => null;

        public Task<IReadOnlyList<Exception>> ReleaseAsync() =>
            Task.FromResult<IReadOnlyList<Exception>>([]);
    }

    private sealed class RecordingCreator(Func<string, Task<AgentHandle>> create) : ISdkSessionCreator
    {
        public List<string> Calls { get; } = [];

        public Task<AgentHandle> CreateAsync(string sessionId, SdkInitializeRoute route)
        {
            Calls.Add(sessionId);
            return create(sessionId);
        }
    }

    private sealed class RecordingDrainer(Action drain) : ISdkSubagentDrainer
    {
        public List<IAgent> Parents { get; } = [];

        public Task DrainAsync(IReadOnlyCollection<IAgent> parents)
        {
            Parents.AddRange(parents);
            drain();
            return Task.CompletedTask;
        }
    }

    private static JsonObject Baseline() =>
        new() { ["cwd"] = ".", ["provider"] = "mock", ["model"] = "mock" };

    private static SdkInitializeHandler Handler(
        ISdkSessionDirectory sessions,
        SdkSessionCoordinator? coordinator = null,
        ISdkSessionCreator? creator = null,
        ISdkSubagentDrainer? drainer = null) =>
        new(
            new NoopRouteValidator(), sessions, new NoopWorkingDirectoryReader(),
            coordinator: coordinator, creator: creator, drainer: drainer);

    private static async Task<SdkInitializeHandler> Ready(
        SdkInitializeHandler handler)
    {
        await handler.InitializeAsync(Baseline());
        Assert.True(handler.Initialized);
        return handler;
    }

    [Fact]
    public async Task APromptOnAnEmptyTableCreatesTheSessionThroughTheWiredCreator()
    {
        var directory = new GrowingDirectory();
        var agent = new SilentAgent("s");
        var disposals = 0;
        var coordinator = SdkSessionCoordinator.Attach(new Context());
        var creator = new RecordingCreator(id =>
        {
            directory.Admit(id, agent);
            return Task.FromResult(new AgentHandle(agent, () => { disposals++; return Task.CompletedTask; }));
        });
        var handler = await Ready(Handler(directory, coordinator, creator));

        var result = await handler.SessionPromptAsync(new JsonObject
        {
            ["sessionId"] = "s",
            ["contentBlocks"] = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = "go" } },
        });

        Assert.Contains("messageId", result?.ToJsonString() ?? "", StringComparison.Ordinal);
        Assert.Equal(["s"], creator.Calls);
        Assert.True(coordinator.Has("s"));
        Assert.Single(agent.Followed);
        Assert.Equal(0, disposals); // shutdown 之前不拆
    }

    [Fact]
    public async Task ShutdownWaitsForPendingCreationsBeforeDisposingTheirHandles()
    {
        var directory = new SdkSessionDirectoryStub();
        var coordinator = SdkSessionCoordinator.Attach(new Context());
        var gate = new TaskCompletionSource<AgentHandle>(TaskCreationOptions.RunContinuationsAsynchronously);
        var creator = new RecordingCreator(_ => gate.Task);
        var disposed = 0;

        // 挂一条还没落定的创建，shutdown 必须等它而不是漏掉。
        var pending = coordinator.GetOrCreateAsync("s", Route, creator);
        Assert.Equal(1, coordinator.PendingCount);
        var handler = await Ready(Handler(directory, coordinator, creator, new RecordingDrainer(static () => { })));

        var shutdown = handler.ShutdownAsync();
        Assert.False(shutdown.IsCompleted);
        gate.SetResult(new AgentHandle(new SilentAgent("s"), () => { disposed++; return Task.CompletedTask; }));
        await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("{}", (await shutdown.WaitAsync(TimeSpan.FromSeconds(5)))?.ToJsonString());

        Assert.Equal(1, disposed);
        Assert.Equal(0, coordinator.PendingCount);
    }

    [Fact]
    public async Task DescendantsAreDrainedBeforeRootHandlesAreDisposed()
    {
        var order = new List<string>();
        var directory = new GrowingDirectory();
        var coordinator = SdkSessionCoordinator.Attach(new Context());
        var agent = new SilentAgent("s");
        var creator = new RecordingCreator(id =>
        {
            directory.Admit(id, agent);
            return Task.FromResult(new AgentHandle(agent, () =>
            {
                order.Add("dispose");
                return Task.CompletedTask;
            }));
        });
        var drainer = new RecordingDrainer(() => order.Add("drain"));
        var handler = await Ready(Handler(directory, coordinator, creator, drainer));
        await handler.SessionPromptAsync(new JsonObject
        {
            ["sessionId"] = "s",
            ["contentBlocks"] = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = "go" } },
        });

        await handler.ShutdownAsync();

        Assert.Equal(["drain", "dispose"], order);
        Assert.Single(drainer.Parents);
        Assert.Same(agent, drainer.Parents[0]);
    }

    [Fact]
    public async Task OneFailingDisposeSurfacesAsItselfWithoutBlockingTheRest()
    {
        var order = new List<string>();
        var directory = new GrowingDirectory();
        var coordinator = SdkSessionCoordinator.Attach(new Context());
        var creator = new RecordingCreator(id =>
        {
            var sessionAgent = new SilentAgent(id);
            directory.Admit(id, sessionAgent);
            return Task.FromResult(id == "a"
                ? new AgentHandle(sessionAgent, () =>
                {
                    order.Add("a-failed");
                    throw new InvalidOperationException("dispose failed");
                })
                : new AgentHandle(sessionAgent, () =>
                {
                    order.Add("b-ok");
                    return Task.CompletedTask;
                }));
        });
        var handler = await Ready(Handler(directory, coordinator, creator, new RecordingDrainer(static () => { })));
        foreach (var id in new[] { "a", "b" })
        {
            await handler.SessionPromptAsync(new JsonObject
            {
                ["sessionId"] = id,
                ["contentBlocks"] = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = "go" } },
            });
        }

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => handler.ShutdownAsync());
        Assert.Equal("dispose failed", failure.Message);
        Assert.Equal(["a-failed", "b-ok"], order); // 一条失败不挡住其余
    }
}
