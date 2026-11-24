namespace Dsh.Sdk.Tests;

using System.Text.Json.Nodes;
using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Sdk.Protocol;
using Dsh.Session;

/// <summary>
/// <c>session/wait</c> 的退化实现判据（§612）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这组判的是一个**退化**实现，不是"等子代理"已经实现。</b>
/// 上游 `wait` 的循环里有 `subagents.waitForChildren(agent)` 那一步；本仓没有子代理运行时
/// （`SubagentRuntime` 整包 5143 行、10 个核心概念一个都没有，见 §612 评估），
/// 所以那一步按"空集"处理：**一个没有子代理的宿主，"等所有子代理"就是对空集等待**。
/// </para>
/// <para>
/// <b>⚠️ 判据要钉住的是"退化之后还剩什么"</b>：`whenIdle` 真的被等、
/// 在场判断每轮都做、`seq` 变了要继续等。**这三件事一件都不能因为退化而丢掉**——
/// 丢掉任何一件，一个"看起来等到静止"的返回就可能是错的。
/// </para>
/// </remarks>
public sealed class SdkWaitDegradedTests
{
    private const string ServerInfoJson =
        "{\"serverInfo\":{\"name\":\"deepseek-harness-sdk-runtime\",\"version\":\"0.0.1\"}}";

    private static JsonObject Baseline() =>
        new() { ["cwd"] = ".", ["provider"] = "mock", ["model"] = "mock" };

    private static JsonObject Wait(string sessionId = "s") => new() { ["sessionId"] = sessionId };

    private static void Wire(Pair pair, SdkInitializeHandler handler)
    {
        var dispatcher = new SdkRequestDispatcher(handler);
        pair.A.OnRequest((method, parameters) => dispatcher.HandleAsync(method, parameters));
        pair.Start();
    }

    private static async Task<Pair> ReadyAsync(SdkInitializeHandler handler)
    {
        var pair = Pair.Create();
        Wire(pair, handler);
        Assert.Equal(
            ServerInfoJson,
            (await pair.B.RequestAsync("initialize", Baseline()))?.ToJsonString());
        return pair;
    }

    [Fact]
    public async Task AnIdleSessionReturnsTheUpstreamEmptyShape()
    {
        // ⚠️ 上游 `wait` 的返回值形状就是 `Record<string, never>`——一个空对象。
        //    多给一个键（例如 `{"cwd":...}`）会让客户端以为那是一次目录查询。
        var agent = new ScriptedAgent("s");
        var pair = await ReadyAsync(new SdkInitializeHandler(
            new NoopRouteValidator(),
            new SdkSessionDirectoryStub("r") { Agent = agent },
            new NoopWorkingDirectoryReader()));

        var result = (await pair.B.RequestAsync("session/wait", Wait()))?.ToJsonString();

        Assert.Equal("{}", result);
        pair.Close();
    }

    [Fact]
    public async Task WhenIdleIsActuallyAwaited()
    {
        // ⚠️ 本片最容易做错的一步：**没有子代理**不等于"不用等"。
        //    丢掉 `whenIdle` 会让 wait 立即返回，而那个回合还在跑。
        //    用"释放信号之后才返回"来分辨——如果没等，结果会在信号之前就回来。
        var gate = new TaskCompletionSource();
        var agent = new ScriptedAgent("s") { IdleGate = gate.Task };
        var pair = await ReadyAsync(new SdkInitializeHandler(
            new NoopRouteValidator(),
            new SdkSessionDirectoryStub("r") { Agent = agent },
            new NoopWorkingDirectoryReader()));

        var waiting = pair.B.RequestAsync("session/wait", Wait());
        // 门没开就说明它还在等。
        Assert.False(waiting.IsCompleted);
        gate.SetResult();

        Assert.Equal("{}", (await waiting)?.ToJsonString());
        Assert.Equal(1, agent.WhenIdleCalls);
        pair.Close();
    }

    [Fact]
    public async Task ADetachedAgentIsCaughtBeforeWaiting()
    {
        // ⚠️ 入口的在场判断不能因为退化而丢：一条已经不在目录里的会话
        //    应该被拒绝，而不是"等一个不存在的代理"。
        var pair = await ReadyAsync(new SdkInitializeHandler(
            new NoopRouteValidator(),
            new SdkSessionDirectoryStub { Present = false },
            new NoopWorkingDirectoryReader()));

        var failure = await Assert.ThrowsAsync<JsonRpcResponseError>(
            () => pair.B.RequestAsync("session/wait", Wait()));

        Assert.Equal("unknown SDK session: s", failure.Message);
        pair.Close();
    }

    [Fact]
    public async Task TheSessionSequenceIsReadAfterIdleNotBefore()
    {
        // ⚠️ `seq` 必须在 `whenIdle` **之后**读：先读会拿到"还在跑时"的序号，
        //    于是"序号没变"这个条件变成了一次平凡真。
        //    这里让 `whenIdle` 在返回前追加一条事件——只有"之后读"才会看到新序号。
        var agent = new ScriptedAgent("s") { AppendOnIdle = true };
        var pair = await ReadyAsync(new SdkInitializeHandler(
            new NoopRouteValidator(),
            new SdkSessionDirectoryStub("r") { Agent = agent },
            new NoopWorkingDirectoryReader()));

        var result = (await pair.B.RequestAsync("session/wait", Wait()))?.ToJsonString();

        // ⚠️ **一次**才对：`seq` 在 `whenIdle` **之后**读，所以追加的那条已经算进去了。
        //    若有人把读挪到 `whenIdle` **之前**，这里会变成 2——那正是"序号没变"
        //    这个条件退化成平凡真的地方（读的是旧序号，永远对不上新序号，于是多转一轮）。
        //    所以"1 vs 2"就是这条判据的分辨力。
        Assert.Equal("{}", result);
        Assert.Equal(1, agent.WhenIdleCalls);
        pair.Close();
    }

    [Fact]
    public async Task ALiveFailureDuringTheWaitIsNotSwallowed()
    {
        // ⚠️ 代理在等待期间被摘掉：第二轮的在场判断要抓住它。
        var agent = new ScriptedAgent("s") { DetachOnIdle = true };
        var sessions = new SdkSessionDirectoryStub("r") { Agent = agent };
        // ⚠️ 把"摘掉"接到目录上：`whenIdle` 返回前翻成"不在场"。
        agent.Detach = () => sessions.Present = false;
        var pair = await ReadyAsync(new SdkInitializeHandler(
            new NoopRouteValidator(), sessions, new NoopWorkingDirectoryReader()));
        var failure = await Assert.ThrowsAsync<JsonRpcResponseError>(
            () => pair.B.RequestAsync("session/wait", Wait()));

        Assert.Contains("was disposed outside the server", failure.Message, StringComparison.Ordinal);
        pair.Close();
    }

    /// <summary>可以被脚本化的代理替身。</summary>
    private sealed class ScriptedAgent(string sessionId) : IAgent
    {
        public int WhenIdleCalls { get; private set; }

        /// <summary>非空时 `whenIdle` 等它；用来证明"真的在等"。</summary>
        public Task? IdleGate { get; init; }

        /// <summary>`whenIdle` 返回前追加一条事件（让 `seq` 变化）。</summary>
        public bool AppendOnIdle { get; init; }

        /// <summary>`whenIdle` 返回前把会话翻成"已摘掉"。</summary>
        public bool DetachOnIdle { get; init; }

        /// <summary>由外部设置的回调：把目录翻成缺席。</summary>
        public Action? Detach { get; set; }

        public SessionId Id { get; } = new(sessionId);

        public AgentOptions Options => throw new NotSupportedException("wait never reads options");

        public Dsh.Session.Session Session { get; } = Dsh.Session.Session.Create(new SessionId(sessionId));

        public IInbox Inbox => throw new NotSupportedException("wait never reads the inbox");

        public AgentStatus Status => AgentStatus.Idle;

        public Context Ctx { get; } = new();

        public void Cancel(AgentCancelCause cause, CancelOptions? options = null) =>
            throw new NotSupportedException("wait never cancels");

        public async Task WhenIdleAsync()
        {
            WhenIdleCalls += 1;
            if (IdleGate is not null)
            {
                await IdleGate.ConfigureAwait(false);
            }

            if (AppendOnIdle && WhenIdleCalls == 1)
            {
                Session.Append(new UnknownSessionEvent("test/ping"));
            }

            if (DetachOnIdle && WhenIdleCalls == 1)
            {
                Detach?.Invoke();
            }
        }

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
