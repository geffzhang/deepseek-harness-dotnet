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
/// §638：上游 <c>packages/sdk/server/src/server.ts</c> 的 <c>SessionRecord.failure</c> 三格——
/// 写入（<c>:113-116</c> 的 <c>agent/error</c>）、清除（<c>:102-108</c> 的 <c>session/event</c>）、
/// 读取（<c>:253</c> 的 <c>if (rec.failure !== undefined) throw rec.failure.error</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这组判的是一个真缺口，不是"再做一遍已经绿了的格"。</b> §637 的现状表写着：
/// <c>wait</c> 的四步准入都在，但**没有失败表** ⇒ 一次"代理失败且没有后续耐久终点"的
/// <c>wait</c> 会返回 <c>{}</c> 而不是抛给客户端（<c>N031</c>）。本片把那一格补上。
/// </para>
/// <para>
/// <b>⚠️ 三格必须各自能单独红。</b> 只判"失败后 wait 抛"会让下面这类错法全绿：
/// 把每次 <c>agent/error</c> 都记下来且**永不清理** —— 于是**普通错误回合**
/// （日志里已经有 <c>turn/end</c> 说"这回合以错误收口"）会被 <c>wait</c> 再抛一遍，
/// 客户端对同一次失败看到两次上报。上游对这一格的态度是明确的：
/// <c>wait.spec.ts:182-194</c>「leaves a represented turn error in the durable outcome」
/// 要求 <c>wait</c> **resolve <c>{}</c>**，而失败留在 <c>turn/end</c> 的 <c>reason</c> 里。
/// </para>
/// <para>
/// <b>⚠️ 全部走真事件源。</b> <c>AgentEvents.For(ctx, agent).EmitError(...)</c> 是驱动器
/// 真用的发布入口（<c>ReactLoopAgent.ThrowError</c> 调的就是它）；<c>Session.Append</c>
/// 是日志真入口。判据不手搓 payload、不直接写表 —— 否则"表能读"会退化成
/// "表能读自己刚写的东西"，而那正是本仓 §627 记过的那类自证。
/// </para>
/// <para>
/// <b>⚠️ 会话必须由 <see cref="SessionStore.Create"/> 造。</b> <c>Session.Create</c> 造出来的
/// 会话没有发布接缝（<c>publication</c> 为 <see langword="null"/>）⇒ <c>session/event</c>
/// 根本不会发 ⇒ 清除格永远跑不到，而判据会**全绿**。这条陷阱与 §627 的
/// 「前置检查自己坏掉时输出和成功一样」同族，所以会话来源写在这一段而不是藏在夹具里。
/// </para>
/// <para>
/// <b>⚠️ 两处一比一不下来的差距，如实记在这里：</b>
/// ① 上游用 <c>vi.spyOn(parent.session, 'append')</c> 让 <c>turn/start</c>／<c>turn/end</c>
/// 的**提交本身**抛错（<c>wait.spec.ts:134-180</c> 那 4 个 <c>it.each</c> 档）；
/// 本仓 <see cref="SessionEntity"/> 是 <c>sealed</c> 且 <c>Append</c> 非虚，注入不进去。
/// 那几档的**可观察后果**是"`agent/error` 发了、但没有够新的终点"，
/// 本片用同后果的构造直接验（不提交终点 / 在终点发布期间发）。
/// ② 上游有一档 <c>failure === undefined</c>（<c>wait.spec.ts:196</c> 的 <c>it.each</c> 第二元）；
/// 本仓 <see cref="AgentErrorPayload.Error"/> 是 <c>required Exception</c> 且构造时判空，
/// 表达不出"记下了一条没有错误的失败" ⇒ 该档不可达，不假造。
/// </para>
/// </remarks>
public sealed class SdkWaitFailureTests
{
    private const string ServerInfoJson =
        "{\"serverInfo\":{\"name\":\"deepseek-harness-sdk-runtime\",\"version\":\"0.0.1\"}}";

    private static JsonObject Baseline() =>
        new() { ["cwd"] = ".", ["provider"] = "mock", ["model"] = "mock" };

    private static JsonObject Wait(string sessionId = "s") => new() { ["sessionId"] = sessionId };

    private static void Wire(Pair pair, ISdkRequestHandlers handler)
    {
        var dispatcher = new SdkRequestDispatcher(handler);
        pair.A.OnRequest((method, parameters) => dispatcher.HandleAsync(method, parameters));
        pair.Start();
    }

    /// <summary>
    /// 一台真世界：真 <see cref="Context"/> ＋ 真 <see cref="AgentRegistry"/> ＋
    /// 真 <see cref="SessionStore"/> ＋ 真 <see cref="AgentRegistrySessionDirectory"/>。
    /// </summary>
    private sealed class World : IAsyncDisposable
    {
        private World(Context ctx, AgentRegistry registry, SessionStore store, FailureAgent agent)
        {
            Ctx = ctx;
            Registry = registry;
            Store = store;
            Agent = agent;
        }

        public Context Ctx { get; }

        public AgentRegistry Registry { get; }

        public SessionStore Store { get; }

        /// <summary>根会话的那个代理（已注册，是目录里的活条目）。</summary>
        public FailureAgent Agent { get; }

        public SdkWaitFailureTable Failures =>
            Ctx.Get<SdkWaitFailureTable>(SdkWaitFailureTable.ServiceName, strict: false)
            ?? throw new InvalidOperationException("the failure table was not attached");

        /// <summary>造一台世界。</summary>
        /// <param name="rootSessionId">根会话 id。</param>
        /// <param name="beforeDirectory">
        /// 抢在失败表订阅**之前**挂监听器的口子。上游 <c>wait.spec.ts:198</c> 的 <c>beforeServer</c>
        /// 就在 <c>new HarnessSdkJsonRpcServer(...)</c> 之前跑，于是判据的
        /// <c>ctx.on('session/event', ...)</c> 比服务器的清除订阅**先**执行 ——
        /// 「终点发布期间浮现的失败」那一格正好靠这个顺序。
        /// </param>
        /// <param name="registerAgent">为 <see langword="false"/> 时那个代理不进注册表（"不归本服务"档）。</param>
        public static World Create(
            string rootSessionId = "s",
            Action<Context, FailureAgent>? beforeDirectory = null)
        {
            var ctx = new Context();
            var registry = new AgentRegistry(ctx);
            var store = new SessionStore(ctx);

            // ⚠️ 必须 store.Create：只有它给会话装发布接缝。
            var session = store.Create(id: new SessionId(rootSessionId));
            var agent = new FailureAgent(rootSessionId, session, ctx);

            _ = registry.Register(agent);

            beforeDirectory?.Invoke(ctx, agent);

            // 造目录 = 挂失败表（§638）；宿主装配根走的是同一条路。
            _ = new AgentRegistrySessionDirectory(ctx);
            return new World(ctx, registry, store, agent);
        }

        /// <summary>真发布入口：驱动器报一次失败。</summary>
        public void EmitError(Exception error, long turn = 1, long step = 0) =>
            AgentEvents.For(Ctx, Agent).EmitError(turn, step, error);

        /// <summary>真日志入口：提交一条回合终点。</summary>
        public SessionEvent EndTurn(long turn = 1) =>
            Agent.Session.Append(new TurnEndEvent(turn, new CompletedTurnEnd()));

        public async ValueTask DisposeAsync() =>
            await Ctx.Fiber.DisposeAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// 上游 <c>record.handle.agent</c> 的替身。<c>Id</c> 与 <c>Session.Id</c> 同源
    /// （<see cref="AgentRegistry.Enter"/> 逐字校验两者一致），其余成员一律抛。
    /// </summary>
    private sealed class FailureAgent(string id, SessionEntity session, Context ctx) : IAgent
    {
        public SessionId Id { get; } = new(id);

        public AgentOptions Options =>
            throw new NotSupportedException("wait never reads agent options");

        public SessionEntity Session { get; } = session;

        public IInbox Inbox => throw new NotSupportedException("wait never reads the inbox");

        /// <summary>`wait` 靠它判"静止了"；这个替身一直空闲。</summary>
        public AgentStatus Status => AgentStatus.Idle;

        public Context Ctx { get; } = ctx;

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

    private static SdkInitializeHandler Handler(World world) =>
        new(
            new NoopRouteValidator(),
            new AgentRegistrySessionDirectory(world.Ctx),
            new NoopWorkingDirectoryReader());

    /// <summary>用真世界装配一台已握手的 server（帧层真入口）。</summary>
    private static async Task<Pair> ReadyAsync(World world)
    {
        var pair = Pair.Create();
        Wire(pair, Handler(world));
        Assert.Equal(
            ServerInfoJson,
            (await pair.B.RequestAsync("initialize", Baseline()))?.ToJsonString());
        return pair;
    }

    // ── 第一格：写入 ────────────────────────────────────────────────────────

    [Fact]
    public async Task ALiveFailureWithNoDurableTerminalIsThrownByWait()
    {
        // ⚠️ 上游 `wait.spec.ts:236-253` 的核心：**日志里没有任何一条记录说
        //    "这一回合以错误收口"** —— 客户端读日志看不到这次失败，只有 `wait` 能把它交出去。
        //
        //    这也是 §637 记的那个缺口：本片之前这里返回 `{}`，失败被静默吞掉。
        await using var world = World.Create();
        var final = new InvalidOperationException("terminal publication failed");
        world.EmitError(final);

        // 正对照：失败真的进了表（否则下面那条"wait 抛"可能只是因为别的原因抛）。
        Assert.Same(final, world.Failures.Find("s"));

        var pair = await ReadyAsync(world);
        try
        {
            var failure = await Assert.ThrowsAsync<JsonRpcResponseError>(
                () => pair.B.RequestAsync("session/wait", Wait()));

            // ⚠️ 抛出的是**原样那条消息**，不是"wait 失败了"之类的包装文案。
            Assert.Contains(final.Message, failure.Message, StringComparison.Ordinal);
        }
        finally
        {
            pair.Close();
        }
    }

    [Fact]
    public async Task WaitRethrowsTheOriginalObjectRatherThanAWrappedOne()
    {
        // ⚠️ 上游是 `throw rec.failure.error`（`wait.spec.ts:209` 的 `rejects.toBe(failure)`），
        //    判的是**对象身份**。帧层按协议必然把异常折成 -32603，身份在那里已经看不见了，
        //    所以这一格只能在 handler 边界判 —— 那一层以下的包装/替换会立刻显形。
        await using var world = World.Create();
        var final = new InvalidOperationException("unwrapped");
        world.EmitError(final);

        var handler = Handler(world);
        _ = await handler.InitializeAsync(Baseline());

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(
            () => handler.SessionWaitAsync("s"));

        Assert.Same(final, thrown);
    }

    // ── 第二格：清除 ────────────────────────────────────────────────────────

    [Fact]
    public async Task AnErrorRepresentedByItsOwnTurnEndIsNotReThrown()
    {
        // ⚠️ 上游 `wait.spec.ts:182-194`「leaves a represented turn error in the durable outcome」。
        //    普通错误回合的时序是 **先 `agent/error`、后 `turn/end`**（`ReactLoopAgent`
        //    在 catch 里 `ThrowError` 先跑、`finally` 里才 append 终点）。
        //    于是失败之后紧跟着提交的那条终点，序号**正好等于**失败时的日志长度 ⇒
        //    `event.seq >= atOffset` 成立 ⇒ 失败被清除 ⇒ `wait` 必须 resolve `{}`。
        //
        //    **这条判据是"永不清理"那类错法的唯一防线**：去掉清除，前两条判据照样绿，
        //    而客户端会对同一次失败看到两次上报。
        await using var world = World.Create();
        var final = new InvalidOperationException("represented failure");
        world.EmitError(final);

        var recorded = world.Failures.Inspect("s");
        Assert.NotNull(recorded);

        var end = world.EndTurn();

        // 正对照：终点序号与失败时的日志长度**相等**（相等即"够新"）。
        // 若 `atOffset` 被误取成"失败事件的序号"，这里会差 1、判据随之红。
        Assert.Equal(recorded!.AtOffset.Value, end.Seq.Value);

        Assert.Null(world.Failures.Find("s"));

        var pair = await ReadyAsync(world);
        try
        {
            Assert.Equal(
                "{}",
                (await pair.B.RequestAsync("session/wait", Wait()))?.ToJsonString());
        }
        finally
        {
            pair.Close();
        }
    }

    [Fact]
    public async Task AFailureEmittedDuringTerminalPublicationIsRetained()
    {
        // ⚠️ 上游 `wait.spec.ts:196-216`「retains an error emitted during terminal publication」。
        //    失败是在**终点已经进日志之后**才发出的（终点事件的监听器里发），于是
        //    `atOffset` = 终点序号 + 1 ⇒ 那条终点自己清不掉它 ⇒ `wait` 必须抛。
        //
        //    **这条判据专门钉 `atOffset` 的取法**：取"日志长度"⇒ 保留（本判据绿）；
        //    取"失败事件的序号"⇒ 清除 ⇒ 本判据红。
        var final = new InvalidOperationException("terminal publication failed");
        long? emittedAtOffset = null;

        await using var world = World.Create(beforeDirectory: (ctx, agent) =>
        {
            // ⚠️ 抢在失败表订阅**之前**挂（上游 `beforeServer` 就在那个位置）：
            //    否则这条监听器会在清除之后才发失败，判的就不是同一件事了。
            ctx.On(SessionStore.EventEvent, args =>
            {
                if (args.Length < 2
                    || args[0] is not SessionEntity session
                    || args[1] is not SessionEvent @event
                    || !string.Equals(@event.Type, SessionEventTypes.TurnEnd, StringComparison.Ordinal))
                {
                    return null;
                }

                _ = session;
                AgentEvents.For(ctx, agent).EmitError(1, 0, final);
                emittedAtOffset = agent.Session.Seq.Value;
                return null;
            });
        });

        var end = world.EndTurn();

        // 正对照：失败确实是"在终点之后"报出来的（atOffset 比终点序号大 1）。
        Assert.NotNull(emittedAtOffset);
        Assert.Equal(end.Seq.Value + 1, emittedAtOffset!.Value);

        // 并且它**没有被那条终点清掉**。
        Assert.Same(final, world.Failures.Find("s"));

        var pair = await ReadyAsync(world);
        try
        {
            var failure = await Assert.ThrowsAsync<JsonRpcResponseError>(
                () => pair.B.RequestAsync("session/wait", Wait()));
            Assert.Contains(final.Message, failure.Message, StringComparison.Ordinal);
        }
        finally
        {
            pair.Close();
        }
    }

    // ── 第三格：恢复 ────────────────────────────────────────────────────────

    [Fact]
    public async Task ASuccessfulTurnAfterTheThrowClearsTheFailure()
    {
        // ⚠️ 上游 `wait.spec.ts:211-213`：`rejects` 之后跑一次成功回合，再 `wait` 必须
        //    resolve `{}`。这条钉的是"**抛完不清**、等终点来清"——
        //    若把读取写成"取走即清"，第一次抛出之后表就空了，
        //    "终点到底清没清"这一步永远观察不到，判据会假绿。
        await using var world = World.Create();
        var final = new InvalidOperationException("first turn failed");
        world.EmitError(final);

        var handler = Handler(world);
        _ = await handler.InitializeAsync(Baseline());

        _ = await Assert.ThrowsAsync<InvalidOperationException>(
            () => handler.SessionWaitAsync("s"));

        // 失败**没有被第一次抛出消费掉**。
        Assert.Same(final, world.Failures.Find("s"));

        world.EndTurn();
        Assert.Null(world.Failures.Find("s"));

        Assert.Equal("{}", (await handler.SessionWaitAsync("s"))?.ToJsonString());
    }

    // ── 归属 ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AnAgentTheDirectoryDoesNotOwnCannotFailTheRootWait()
    {
        // ⚠️ 上游 `wait.spec.ts:99-132`「keeps an unowned descendant failure separate from
        //    the SDK root outcome」：未被根拥有的代理失败，**不许**算到根的 `wait` 上。
        //    上游写的是 `record?.handle.agent !== agent`；本仓"记录里那个代理"就是
        //    注册表的活条目，于是"没注册进来的代理"等于"不归本服务"。
        //
        //    ⚠️ 这条同时挡住一类很隐蔽的错法：把 `Record` 的归属判定删掉，
        //    表会按 sessionId 无差别收下 —— 而 sessionId 来自 `agent.Session.Id`，
        //    一个没注册的代理**仍然有 id** ⇒ 前面几条判据全绿。
        await using var world = World.Create();

        // 一个没进注册表的后代代理：它就是"未被拥有"的那一档。
        // ⚠️ 根代理**仍然是注册好的** —— 判据要在同一台世界上对比两档，
        //    否则"表恒空"和"归属拦住了"分不开（这是本条第一版的错）。
        var childSession = world.Store.Create(id: new SessionId("child"));
        var child = new FailureAgent("child", childSession, world.Ctx);
        var delegated = new InvalidOperationException("delegated work failed");
        AgentEvents.For(world.Ctx, child).EmitError(1, 0, delegated);

        // 正对照①：事件真发出去了（否则本判据只是在"没有事件"上恒真）。
        // 它被归属判定拦在表外 —— 这是唯一能分辨的分支。
        Assert.Null(world.Failures.Find("child"));

        // 正对照②：同一个发布入口，换成**已注册**的根代理 ⇒ 这次进表。
        // 两档只在"归不归本服务"上不同，于是"表恒空"这类错法会在这里红。
        var own = new InvalidOperationException("root failed");
        world.EmitError(own);
        Assert.Same(own, world.Failures.Find("s"));

        // 根会话的 wait 报的是**根自己的**失败，不是那个后代代理的。
        var pair = await ReadyAsync(world);
        try
        {
            var failure = await Assert.ThrowsAsync<JsonRpcResponseError>(
                () => pair.B.RequestAsync("session/wait", Wait()));
            Assert.Contains(own.Message, failure.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(delegated.Message, failure.Message, StringComparison.Ordinal);
        }
        finally
        {
            pair.Close();
        }
    }

    // ── 装配 ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task TheProductionDirectoryAttachesExactlyOneFailureTablePerContext()
    {
        // ⚠️ 上游那张表是服务器构造函数里的**一个字段**，天然只有一份。
        //    本仓的挂载点是目录的构造函数，而目录可能被造不止一次
        //    （宿主装配根一次、判据里再单独造一次）—— 若不幂等，第二次 `Provide`
        //    会让两个目录各读一张表，于是"一次失败写进 A、wait 从 B 读"，
        //    症状就是失败又变成静默丢失。
        var ctx = new Context();
        try
        {
            var registry = new AgentRegistry(ctx);
            var store = new SessionStore(ctx);
            var session = store.Create(id: new SessionId("s"));
            var agent = new FailureAgent("s", session, ctx);
            _ = registry.Register(agent);

            var first = new AgentRegistrySessionDirectory(ctx);
            var second = new AgentRegistrySessionDirectory(ctx);

            var table = ctx.Get<SdkWaitFailureTable>(SdkWaitFailureTable.ServiceName, strict: false);
            Assert.NotNull(table);

            var failure = new InvalidOperationException("shared");
            AgentEvents.For(ctx, agent).EmitError(1, 0, failure);

            // 两个目录必须看得见**同一条**失败。若 `Attach` 不幂等，
            // 第二个目录会持有第二张空表，这条断言就会红。
            Assert.Same(failure, first.PendingFailure("s"));
            Assert.Same(failure, second.PendingFailure("s"));
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }
}
