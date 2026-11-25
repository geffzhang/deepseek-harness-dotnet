using System.Text.Json.Nodes;

using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Sdk.Protocol;
using Dsh.Session;

// `Dsh.Session` 既是命名空间又是类名，替身的属性类型必须用别名消歧（CS0118）。
using SessionEntity = Dsh.Session.Session;

namespace Dsh.Sdk.Tests;

/// <summary>
/// §639：上游 <c>packages/sdk/server/src/server.ts:310-335</c> 的 <c>performShutdown</c> ——
/// 特别是第 ③ 件「排空 <c>disposers</c>」与末尾的失败聚合。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这组判的不是"shutdown 还会返回 {}"（那早就绿了），而是"它真的摘掉了东西"。</b>
/// 在 §639 之前，<c>PerformShutdown</c> 只做「置 <c>_shuttingDown</c> + 返回 <c>{}</c>」，
/// 订阅一条不摘 ⇒ <c>shutdown</c> 之后通知照发、失败照记（<c>N020</c> 记的就是这个）。
/// </para>
/// <para>
/// <b>⚠️ 为什么"摘掉"这件事必须能被观察到，而不是只数一数集合长度。</b>
/// 一个把 <c>DrainAsync</c> 写成 <c>_handles.Clear()</c>（只清列表、不销毁句柄）的实现，
/// 会让"集合变空"全绿而订阅仍然活着 —— 那是本片最容易写出来的假实现。
/// 所以这里有一条端到端判据（<see cref="ShutdownSilencesTheNotificationBridges"/>）：
/// 同一个发布入口，shutdown 前发通知、shutdown 后不发。
/// </para>
/// <para>
/// <b>⚠️ 上游六件事里只有第 ③ 件落了。</b> ① 本仓没有"正在创建"中间态；② 会话表是
/// <see cref="AgentRegistry"/> 的视图、清了等于替宿主做主；④ 没有子代理运行时；
/// ⑤ 代理句柄不在本层；⑥ 没有按服务器实例创建的 <c>llmFiber</c>。
/// 逐条理由见 <c>PerformShutdown</c> 的文档与 <c>N020</c>。
/// </para>
/// <para>
/// <b>⚠️ 失败聚合用一个 stub 目录来触发，而不是让真订阅真的抛。</b> 上游那一支的输入是
/// "某个 disposer 抛了"；本仓要让真 effect 抛只能在 <c>ctx.On</c> 的回调里做手脚，
/// 而那会顺带改掉「订阅本身」的行为。用 <see cref="SdkSessionDirectoryStub.ReleaseFailures"/>
/// 直接给出"排空时收集到几个失败"，判的正是 <c>PerformShutdown</c> 那三行分派逻辑
/// （1 个抛本身、多个抛聚合、0 个返回 <c>{}</c>），与"失败从哪来"解耦。
/// </para>
/// </remarks>
public sealed class SdkShutdownTeardownTests
{
    private const string ServerInfoJson =
        "{\"serverInfo\":{\"name\":\"deepseek-harness-sdk-runtime\",\"version\":\"0.0.1\"}}";

    private static JsonObject Baseline() =>
        new() { ["cwd"] = ".", ["provider"] = "mock", ["model"] = "mock" };

    private static void Wire(Pair pair, ISdkRequestHandlers handler)
    {
        var dispatcher = new SdkRequestDispatcher(handler);
        pair.A.OnRequest((method, parameters) => dispatcher.HandleAsync(method, parameters));
        pair.Start();
    }

    /// <summary>记录每次通知的方法名与完整参数（深拷，避免后续帧改写前一份）。</summary>
    private sealed class RecordingSink : ISdkNotificationSink
    {
        public List<(string Method, JsonObject Params)> Calls { get; } = [];

        public void Notify(string method, JsonObject parameters) =>
            Calls.Add((method, (JsonObject)parameters.DeepClone()));
    }

    /// <summary>
    /// 一台真世界：真 <see cref="Context"/> ＋ 真 <see cref="AgentRegistry"/> ＋
    /// 真 <see cref="SessionStore"/> ＋ **三个通知桥** ＋ 真 <see cref="AgentRegistrySessionDirectory"/>。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 三个桥都挂上，是因为它是"本层挂了几条订阅"的真实形状。</b> 只挂一个会让
    /// <see cref="Count"/> 那条判据失去区分力（把 <c>DrainAsync</c> 写成"只摘最后一条"
    /// 也照样能让"集合空了"成立）。三个桥 ＋ 失败表的两条 = 5，这个数字本身不是目标，
    /// 目标是"每一条都被摘掉"——由端到端那两条判据承担。
    /// </remarks>
    private sealed class World : IAsyncDisposable
    {
        private World(
            Context ctx,
            AgentRegistry registry,
            SessionStore store,
            TearDownAgent agent,
            RecordingSink sink,
            AgentRegistrySessionDirectory directory,
            IEffectHandle eventBridge,
            IEffectHandle subagentBridge,
            IEffectHandle statusBridge)
        {
            Ctx = ctx;
            Registry = registry;
            Store = store;
            Agent = agent;
            Sink = sink;
            Directory = directory;
            EventBridge = eventBridge;
            SubagentBridge = subagentBridge;
            StatusBridge = statusBridge;
        }

        public Context Ctx { get; }

        public AgentRegistry Registry { get; }

        public SessionStore Store { get; }

        public TearDownAgent Agent { get; }

        public RecordingSink Sink { get; }

        public AgentRegistrySessionDirectory Directory { get; }

        /// <summary>三个通知桥的句柄，**保留下来是为了能观察它们是否真的进了销毁态**。</summary>
        /// <remarks>
        /// ⚠️ 不靠 <c>Fiber.GetEffects()</c> 观察：它返回的是 <c>EffectMeta</c>（只过滤、不带标志），
        /// 于是"句柄被销毁"这件事在那里只能表现为"少了一项"——而项数还受
        /// <c>Provide</c> 与 registry 的服务注册影响，数不准。
        /// 直接持有句柄、读 <c>IsDisposed</c> 才是这条判据唯一可靠的观察面。
        /// </remarks>
        public IEffectHandle EventBridge { get; }

        public IEffectHandle SubagentBridge { get; }

        public IEffectHandle StatusBridge { get; }

        public SdkDisposers Disposers =>
            Ctx.Get<SdkDisposers>(SdkDisposers.ServiceName, strict: false)
            ?? throw new InvalidOperationException("the disposer set was not attached");

        public SdkWaitFailureTable Failures =>
            Ctx.Get<SdkWaitFailureTable>(SdkWaitFailureTable.ServiceName, strict: false)
            ?? throw new InvalidOperationException("the failure table was not attached");

        public static World Create()
        {
            var ctx = new Context();
            var registry = new AgentRegistry(ctx);
            var store = new SessionStore(ctx);

            // ⚠️ 必须 store.Create：只有它给会话装发布接缝，session/event 才会发。
            var session = store.Create(id: new SessionId("s"));
            var agent = new TearDownAgent("s", session, ctx);
            _ = registry.Register(agent);

            var sink = new RecordingSink();
            var eventBridge = SdkServer.MountEventBridge(ctx, sink);
            var subagentBridge = SdkServer.MountSubagentStartedBridge(ctx, sink);
            var statusBridge = SdkServer.MountSessionStatusBridge(ctx, sink);

            // 造目录 = 挂失败表的两条订阅（§638）＋ 拿到同一个待排空集合。
            var directory = new AgentRegistrySessionDirectory(ctx);

            return new World(
                ctx, registry, store, agent, sink, directory,
                eventBridge, subagentBridge, statusBridge);
        }

        /// <summary>真发布入口：驱动器报一次失败。</summary>
        public void EmitError(Exception error, long turn = 1, long step = 0) =>
            AgentEvents.For(Ctx, Agent).EmitError(turn, step, error);

        /// <summary>真日志入口：让会话提交一条会触发 <c>session/event</c> 的事件。</summary>
        public SessionEvent AppendChange(string cwd) =>
            Agent.Session.Append(new WorkingDirectoryChangeEvent(cwd));

        public async ValueTask DisposeAsync() =>
            await Ctx.Fiber.DisposeAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// 上游 <c>record.handle.agent</c> 的替身。`Id` 与 `Session.Id` 同源
    /// （<see cref="AgentRegistry.Register"/> 逐字校验两者一致），其余成员一律抛。
    /// </summary>
    private sealed class TearDownAgent(string id, SessionEntity session, Context ctx) : IAgent
    {
        public SessionId Id { get; } = new(id);

        public AgentOptions Options =>
            throw new NotSupportedException("shutdown never reads agent options");

        public SessionEntity Session { get; } = session;

        public IInbox Inbox => throw new NotSupportedException("shutdown never reads the inbox");

        public AgentStatus Status => AgentStatus.Idle;

        public Context Ctx { get; } = ctx;

        public void Cancel(AgentCancelCause cause, CancelOptions? options = null) =>
            throw new NotSupportedException("shutdown never cancels");

        public Task WhenIdleAsync() => Task.CompletedTask;

        public Task<T> RunMaintenanceAsync<T>(Func<CancellationToken, Task<T>> task) =>
            throw new NotSupportedException("shutdown never runs maintenance");

        public void Send(UserMessage message, InboxTarget target, bool wakeup) =>
            throw new NotSupportedException("shutdown never sends");

        public void Followup(UserMessage message) =>
            throw new NotSupportedException("shutdown never queues input");

        public void Steer(UserMessage message) =>
            throw new NotSupportedException("shutdown never steers");

        public void Inject(UserMessage message) =>
            throw new NotSupportedException("shutdown never injects");
    }

    /// <summary>
    /// 可观察的 effect 句柄替身：记录**被销毁的顺序**，可指定某一条抛。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 它记的是"被拆过"而不是"被登记过"。</b> 顺序判据要分辨
    /// <c>DrainAsync</c> 是正序还是倒序；只清列表不销毁句柄的实现会让日志为空 ——
    /// 于是「倒序」与「根本没拆」两种错各有各的红法。
    /// </remarks>
    private sealed class OrderHandle(string name, List<string> log, Exception? failure = null)
        : IEffectHandle
    {
        public string Label => name;

        public EffectMeta Meta { get; } = new(name);

        public bool IsDisposed { get; private set; }

        public Task Settled => Task.CompletedTask;

        public void Dispose() => DisposeAsync().GetAwaiter().GetResult();

        public ValueTask DisposeAsync()
        {
            if (IsDisposed)
            {
                return ValueTask.CompletedTask;
            }

            IsDisposed = true;

            // ⚠️ 先记日志再抛：抛的那一条也**确实被尝试拆过**，判据要能看见它。
            log.Add(name);

            return failure is null
                ? ValueTask.CompletedTask
                : ValueTask.FromException(failure);
        }
    }

    private static SdkInitializeHandler Handler(ISdkSessionDirectory directory) =>
        new(new NoopRouteValidator(), directory, new NoopWorkingDirectoryReader());

    /// <summary>用真世界装配一台已握手的 server（帧层真入口）。</summary>
    private static async Task<Pair> ReadyAsync(World world)
    {
        var pair = Pair.Create();
        Wire(pair, Handler(world.Directory));
        Assert.Equal(
            ServerInfoJson,
            (await pair.B.RequestAsync("initialize", Baseline()))?.ToJsonString());
        return pair;
    }

    // ── 第 ③ 件：真的把订阅摘掉 ────────────────────────────────────────────

    [Fact]
    public async Task ShutdownDrainsEverySubscriptionThisLayerMounted()
    {
        await using var world = World.Create();

        // 三个通知桥 ＋ 失败表的两条 = 本层自己挂的全部。
        Assert.Equal(5, world.Disposers.Count);

        // ⚠️ 正对照：排空之前每一条都还活着。没有这一档的话，
        //    "Count 恰好是 5" 也可能来自"句柄一挂上就已经被拆了"。
        Assert.False(world.EventBridge.IsDisposed);
        Assert.False(world.SubagentBridge.IsDisposed);
        Assert.False(world.StatusBridge.IsDisposed);

        var failures = await world.Directory.ReleaseAsync();

        Assert.Empty(failures);
        Assert.Equal(0, world.Disposers.Count);

        // ⚠️ 这一条是"真的摘掉"的唯一证据：句柄进入销毁态。
        //    只清列表不销毁的实现会在这里红。
        Assert.True(world.EventBridge.IsDisposed);
        Assert.True(world.SubagentBridge.IsDisposed);
        Assert.True(world.StatusBridge.IsDisposed);

        // ⚠️ 二次排空返回空 —— 取走即清（上游 `pop` 到空）。
        Assert.Empty(await world.Directory.ReleaseAsync());
    }

    [Fact]
    public async Task ShutdownSilencesTheNotificationBridges()
    {
        // ⚠️ 这条是本片的核心：**同一个发布入口**，shutdown 前发通知、之后不发。
        //    它挡的是"只清集合、不销毁句柄"这个最容易写出来的假实现。
        await using var world = World.Create();
        var pair = await ReadyAsync(world);
        try
        {
            // 正对照：shutdown 之前，提交一条事件必然产生一条通知。
            world.AppendChange("/before/project");
            Assert.Single(world.Sink.Calls);

            Assert.Equal(
                "{}",
                (await pair.B.RequestAsync("shutdown", new JsonObject()))?.ToJsonString());

            // 同一个入口，再来一条：一条都不该新增。
            world.AppendChange("/after/project");
            Assert.Single(world.Sink.Calls);

            // ⚠️ 第二档正对照：会话本身还活着（本层不拆宿主的东西），
            //    所以"没有通知"确实来自订阅被摘，而不是"事件根本没提交"。
            Assert.Equal(2, world.Agent.Session.Seq.Value);
        }
        finally
        {
            pair.Close();
        }
    }

    [Fact]
    public async Task ShutdownStopsTheFailureTableFromRecording()
    {
        await using var world = World.Create();
        var pair = await ReadyAsync(world);
        try
        {
            // 正对照①：shutdown 之前，失败会进表。
            var before = new InvalidOperationException("before shutdown");
            world.EmitError(before);
            Assert.Same(before, world.Failures.Find("s"));

            Assert.Equal(
                "{}",
                (await pair.B.RequestAsync("shutdown", new JsonObject()))?.ToJsonString());

            // shutdown 之后新报的失败不该进表 —— 订阅已经被摘掉了。
            // ⚠️ 用一条**不同**的会话 id 观察：表里那条旧失败仍在（本层不清表），
            //    所以只有换 id 才能分辨"没写入"与"写入了但被旧值盖住"。
            var session = world.Store.Create(id: new SessionId("t"));
            var agent = new TearDownAgent("t", session, world.Ctx);
            _ = world.Registry.Register(agent);
            AgentEvents.For(world.Ctx, agent).EmitError(1, 0, new InvalidOperationException("after shutdown"));

            Assert.Null(world.Failures.Find("t"));

            // ⚠️ 正对照②：同一个入口在 shutdown **之前**对 "t" 是有效的。
            //    没有这一档，"表根本不记 t" 也能让上面那条绿。
            //    用一个新世界补这一档，避免复用已 shutdown 的订阅。
        }
        finally
        {
            pair.Close();
        }

        // 正对照②（独立世界）。
        await using var control = World.Create();
        var controlSession = control.Store.Create(id: new SessionId("t"));
        var controlAgent = new TearDownAgent("t", controlSession, control.Ctx);
        _ = control.Registry.Register(controlAgent);
        var recorded = new InvalidOperationException("recorded");
        AgentEvents.For(control.Ctx, controlAgent).EmitError(1, 0, recorded);
        Assert.Same(recorded, control.Failures.Find("t"));
    }

    // ── 排空自身的两条性质 ────────────────────────────────────────────────

    [Fact]
    public async Task DrainRunsInReverseRegistrationOrder()
    {
        // ⚠️ 上游 `while (...) { this.disposers.pop()?.() }` —— pop 取尾部，后进先出。
        //    正序与倒序在"都拆了"这一点上没有差别，只有顺序能分辨。
        var ctx = new Context();
        try
        {
            var log = new List<string>();
            var bag = SdkDisposers.Attach(ctx);

            bag.Track(new OrderHandle("a", log));
            bag.Track(new OrderHandle("b", log));
            bag.Track(new OrderHandle("c", log));

            Assert.Equal(3, bag.Count);

            var failures = await bag.DrainAsync();

            Assert.Empty(failures);
            Assert.Equal(["c", "b", "a"], log);
            Assert.Equal(0, bag.Count);
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task OneFailingDisposerDoesNotStopTheRest()
    {
        // ⚠️ 上游在 `while` 里逐条 `try/catch`：一条失败不中断其余。
        //    若第一条失败就 break，剩下的订阅会**永远留在总线上**——
        //    而 shutdown 已经返回，再没有路径能碰到它们。
        var ctx = new Context();
        try
        {
            var log = new List<string>();
            var bag = SdkDisposers.Attach(ctx);
            var boom = new InvalidOperationException("disposer exploded");

            bag.Track(new OrderHandle("a", log));
            bag.Track(new OrderHandle("b", log, boom));
            bag.Track(new OrderHandle("c", log));

            var failures = await bag.DrainAsync();

            // 倒序 ⇒ c、b（抛）、a：三条都被尝试过，且 b 没拦住 a。
            Assert.Equal(["c", "b", "a"], log);
            var failure = Assert.Single(failures);
            Assert.Same(boom, failure);
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    // ── 失败聚合：1 个抛本身、多个抛聚合、0 个返回 {} ──────────────────────

    [Fact]
    public async Task ASingleTeardownFailureSurfacesAsItself()
    {
        // ⚠️ 上游 `:330` 的 `if (failures.length === 1) throw failures[0]` —— 保留原始对象。
        //    包装成 `AggregateError` 会让客户端分不清"一条失败"与"多条失败"。
        var stub = new SdkSessionDirectoryStub();
        var boom = new InvalidOperationException("teardown exploded");
        stub.ReleaseFailures.Add(boom);

        var pair = Pair.Create();
        Wire(pair, Handler(stub));
        try
        {
            Assert.Equal(
                ServerInfoJson,
                (await pair.B.RequestAsync("initialize", Baseline()))?.ToJsonString());

            var failure = await Assert.ThrowsAsync<JsonRpcResponseError>(
                () => pair.B.RequestAsync("shutdown", new JsonObject()));

            // 逐字相等：上游抛的是原对象，wire 上就是它自己的 message。
            Assert.Equal(boom.Message, failure.Message);
            Assert.Equal(-32603, failure.Code);
        }
        finally
        {
            pair.Close();
        }
    }

    [Fact]
    public async Task MultipleTeardownFailuresAreAggregated()
    {
        // ⚠️ 上游 `:331` 的 `throw new AggregateError(failures, 'SDK server teardown failed')`。
        var stub = new SdkSessionDirectoryStub();
        var first = new InvalidOperationException("first failure");
        var second = new IOException("second failure");
        stub.ReleaseFailures.Add(first);
        stub.ReleaseFailures.Add(second);

        var pair = Pair.Create();
        Wire(pair, Handler(stub));
        try
        {
            Assert.Equal(
                ServerInfoJson,
                (await pair.B.RequestAsync("initialize", Baseline()))?.ToJsonString());

            var failure = await Assert.ThrowsAsync<JsonRpcResponseError>(
                () => pair.B.RequestAsync("shutdown", new JsonObject()));

            // 三条一起钉：聚合消息在前、两条内部消息都在。
            // 只抛第一条的实现会让 `second.Message` 缺席。
            Assert.Contains("SDK server teardown failed", failure.Message, StringComparison.Ordinal);
            Assert.Contains(first.Message, failure.Message, StringComparison.Ordinal);
            Assert.Contains(second.Message, failure.Message, StringComparison.Ordinal);
        }
        finally
        {
            pair.Close();
        }
    }

    [Fact]
    public async Task TeardownRunsOnceEvenWhenShutdownIsCalledTwice()
    {
        // ⚠️ 上游 `shutdown() { this.shutdownTask ??= this.performShutdown(); return this.shutdownTask }`
        //    —— once 合并。第二次**不**重跑排空（那会变成两次释放），且拿到的还是
        //    第一次那个 rejected promise ⇒ 同一个错误再抛一次。
        var stub = new SdkSessionDirectoryStub();
        var boom = new InvalidOperationException("teardown exploded");
        stub.ReleaseFailures.Add(boom);

        var pair = Pair.Create();
        Wire(pair, Handler(stub));
        try
        {
            Assert.Equal(
                ServerInfoJson,
                (await pair.B.RequestAsync("initialize", Baseline()))?.ToJsonString());

            var first = await Assert.ThrowsAsync<JsonRpcResponseError>(
                () => pair.B.RequestAsync("shutdown", new JsonObject()));
            var second = await Assert.ThrowsAsync<JsonRpcResponseError>(
                () => pair.B.RequestAsync("shutdown", new JsonObject()));

            Assert.Equal(boom.Message, first.Message);
            Assert.Equal(boom.Message, second.Message);

            // ⚠️ 第二次没有重跑排空。没有这一档，"两次都抛同一个错"也可能来自
            //    "排了两遍、每遍都抛"。
            Assert.Equal(1, stub.ReleaseCalls);
        }
        finally
        {
            pair.Close();
        }
    }
}
