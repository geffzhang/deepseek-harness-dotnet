namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;

/// <summary>
/// <c>agent/*</c> 晚扩展点上的收口三条
/// （上游 <c>packages/core/agent-loop/tests/contract-regressions.spec.ts</c> 的
/// <c>:319</c>／<c>:346</c>／<c>:406</c>，三条一比一）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：§265 余账按 §198 换族。</b> <c>contract-regressions.spec.ts</c> 共
/// <b>40</b> 条、<b>14</b> 个 <c>describe</c>（逐格 1＋5＋1＋1＋2＋5＋2＋1＋1＋3＋1＋11＋1＋5＝40；
/// ⚠️ §260／§262 账本写「15 个 describe」是算式里多列一项的笔误，合计 40 不变）。
/// 累计落 <b>16</b>、余 <b>24</b>。按 §198 逐 <c>describe</c> 读完余账夹具，
/// 结构性挡住的先写清楚：<c>:914</c>／<c>:942</c>／<c>:971</c>（pre-commit validation
/// failure 在 C# 侧没有等价物）、<c>:1284</c>／<c>:1336</c>／<c>:1477</c>（挂在
/// <c>system-prompt/assemble</c> 异步窗口上，本仓 <c>Assemble</c> 是同步瀑布 <c>C246</c>）、
/// <c>:1431</c>（已被 <c>ASynchronousCancelAfterAWakingSendClosesTheTurnWithoutAStep</c> 同族覆盖）、
/// <c>:1137</c>（§255 同族）、<c>:1043</c>（§265 已按格判重排除）。
/// 取 <b>:319／:346／:406</b>：前两条是 <b>同一个 <c>agent/turn-stopping</c> 事件的正反两面</b>
/// （steer 强制同回合再走一步 vs 监听器抛错以 error 收口但循环仍活），
/// 第三条是另一个 <c>agent/*</c> 通道（<c>agent/status</c>）在<b>拆解路径</b>上的 containment。
/// 三条合起来是「<b><c>agent/*</c> 事件监听器不许把循环／拆解带走</b>」，
/// 与 §263／§265 的 <c>session/event</c> containment 互补（不同事件通道）。
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复，逐一点名：</b>
/// ① <c>StepStreamingTests.KeepsMaxTokensStickyAcrossALaterCompletedStep</c> 与
/// <c>TurnBoundaryDecisionsTests.ClosesAnEnteredTurnAsBlockedWhenItsNextStepIsRejected</c>
/// 都只把 <c>agent/turn-stopping</c> 的 steer／inject 当<b>夹具</b>造出第二步，
/// 判的是 max-tokens 黏性与 blocked 收口；<c>:319</c> 判的是
/// <b>无工具的默认停止被 steer 强制续步</b>且<b>steer 文本真的进了第二次请求</b>。
/// ② 全目录搜 <c>broken continuation plugin</c>／<c>TurnStopping</c> 监听器抛错
/// <b>零命中</b>；<c>:346</c> 的 <c>agent/turn-stopping</c> 串行链抛错冒到
/// <c>TurnAsync</c> 的 <c>catch</c>，是 <c>ErrorTurnEnd</c> ＋ <c>ThrowError</c> 的另一条入口。
/// ③ <c>AgentEventsTests.ContainsEachSynchronousThrowAndReturnedTaskFailure</c> 是
/// <b>直接喂 <c>EmitStatus</c> 的单元测试</b>，判警告文案与后续监听器仍活着，
/// 不跑循环、不拆 fiber、不碰注册表；<c>:406</c> 判的是
/// <b>整条循环 ＋ 真 fiber 拆解</b>下状态监听器抛错不许挂住驱动器或泄漏注册表条目。
/// ④ §255 <c>DisposingTheLoopFiberMidTurnStopsTheLoop</c> 与 §258
/// <c>ADisposalDuringStreamingProducesTheDisposedTurnReason</c> 都不挂抛错监听器。
/// <b>「装配器判过／别处 contained 过」≠「这条接缝判过」</b>（§253／§265）。
/// </para>
/// <para>
/// <b>上游盲区／形状差异：</b>
/// ① 无插件装载层（<c>C264</c>）⇒ 直接 <c>new ReactLoopAgent(...)</c>／真
/// <c>AgentLoop</c> ＋ <c>AgentRegistry</c>；<c>harness(adapter)</c>／<c>waitForIdle</c> ⇒
/// <c>StartDriverAsync</c>／<c>WhenIdleAsync()</c>（§254）；<c>fiber.dispose()</c> ⇒
/// <c>fiber.DisposeAsync()</c>，<c>driverDone(agent)</c> ⇒ <c>WhenIdleAsync()</c>。
/// ② ⚠️ <c>:319</c> 的
/// <c>JSON.stringify(adapter.requests[1].messages).toContain('one more thing')</c>
/// 在 C# 无等价物（<c>C295</c>）⇒ 改钉 <c>RequestText(Requests[1])</c> 的文本块
/// （§260／§261 同款夹具写法等价物，不新增差异号）。
/// ③ <c>createUserMessage({ source:{kind:'user'} })</c> 就是本仓默认 user 来源；
/// <c>toMatchObject</c> ⇒ 逐字段全等（<c>ErrorTurnEnd.Error.Message/Code</c>）；
/// <c>toEqual([{ id:'m1', ... }])</c> 一类对象形状在本片不涉及。
/// ④ ⚠️ <c>:346</c> 的 <c>message: 'broken continuation plugin'</c> 与
/// 本仓 <c>ReactLoopAgent.ErrorChain</c>（非聚合异常直接取 <c>error.Message</c>）
/// <b>逐字一致</b>，没有 <c>Error:</c> 前缀的形状差；<c>code:'UNKNOWN'</c> ⇒
/// <c>LlmErrorCodes.Unknown</c>。
/// ⑤ <c>ctx.agents.get(SessionId('scoped'))</c> ⇒ <c>stack.Agents.Get(Sid("scoped"))</c>；
/// <c>agent/status</c> ⇒ <c>AgentEventNames.Status</c> 的 <c>AgentStatusPayload.Status</c>。
/// </para>
/// <para>
/// <b>⚠️ 判据补格（上游没断过的那一半）：</b>
/// T1 补「监听器恰好 steer 过 1 次」置位、同一回合只有一条 <c>turn/start</c>／
/// <c>turn/end</c>、两条 <c>step/start</c>、<c>CompletedTurnEnd</c>、Idle；
/// T2 补「监听器恰好抛过 1 次」、<c>agent/error</c> 恰好一条、第一回合只请求一次、
/// 第二回合是 <c>CompletedTurnEnd</c>、Idle；
/// T3 上游只 <c>toBeUndefined()</c> 一条 ＋ 注释「must not hang」⇒ 补
/// 「监听器恰好抛过 1 次」、<c>agent/status</c> 迁移恰好 <c>[running, idle]</c>、
/// <c>agent/error</c> 恰好 0 条、状态 Idle，并把「不挂」写成
/// <c>Promptly</c> 的有界等待（<c>Task.WhenAny</c> 判赢家）。
/// <b>断言写在动作的后果上；否定断言配正对照。</b>
/// </para>
/// </remarks>
public sealed class LateExtensionPointContainmentTests
{
    private static SessionId Sid(string value) => new(value);

    private static UserMessage Message(string text) =>
        Messages.CreateUserMessage([new TextBlock(text)]);

    /// <summary>驱动器侧装好的一套服务（T1／T2）。</summary>
    /// <param name="Ctx">上下文。</param>
    /// <param name="Agent">驱动器。</param>
    /// <param name="Session">它驱动的会话。</param>
    /// <param name="Adapter">脚本化适配器。</param>
    private sealed record DriverStack(
        Context Ctx,
        ReactLoopAgent Agent,
        Session Session,
        ScriptedAdapter Adapter);

    /// <summary>工厂侧装好的一套服务（T3 需要真拆解路径）。</summary>
    /// <param name="Ctx">根上下文。</param>
    /// <param name="Loop">代理工厂。</param>
    /// <param name="Agents">注册表。</param>
    private sealed record FactoryStack(Context Ctx, AgentLoop Loop, AgentRegistry Agents);

    /// <summary>装驱动器侧的一套服务（与 §255／§265 同形）。</summary>
    /// <param name="script">逐次消费的模型脚本。</param>
    /// <returns>装好的一套。</returns>
    private static async Task<DriverStack> StartDriverAsync(
        params Func<GenerateOptions, IAsyncEnumerable<StreamChunk>>[] script)
    {
        var ctx = new Context();
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
        await ctx.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();
        await ctx.Plugin(ToolRuntime.Plugin).AwaitAsync();
        var store = Assert.IsType<SessionStore>(ctx.Get<SessionStore>(SessionStore.ServiceName));
        var projections = Assert.IsType<SessionProjectionRegistry>(
            ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName));
        _ = projections.Register(InboxProjectionUnit.Instance);
        _ = projections.Register(TurnBoundaryProjectionUnit.Instance);

        var prompt = new SystemPrompt(ctx, new SystemPromptConfig());
        var adapter = new ScriptedAdapter(script);
        var llm = new LlmRuntime(ctx);
        _ = llm.RegisterAdapter(["mock"], adapter);

        // 显式传 caller：SessionStore.Enter 只给"已发布"的会话挂 publication（§255）。
        var session = store.Create(ctx, Sid("a1"));
        var agent = new ReactLoopAgent(
            ctx,
            session.Id,
            new AgentOptions { Provider = "mock", Model = "mock" },
            session,
            projections,
            new AgentLoopConfig(),
            llm,
            prompt);

        return new DriverStack(ctx, agent, session, adapter);
    }

    /// <summary>装工厂侧的一套服务（与 §255／§258 同形）。</summary>
    /// <param name="adapter">挂住的模型。</param>
    /// <returns>装好的一套。</returns>
    private static async Task<FactoryStack> StartFactoryAsync(LlmAdapter adapter)
    {
        var ctx = new Context();
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
        await ctx.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();
        await ctx.Plugin(AgentRegistry.Plugin).AwaitAsync();

        var sessions = Assert.IsType<SessionStore>(ctx.Get<SessionStore>(SessionStore.ServiceName));
        var projections = Assert.IsType<SessionProjectionRegistry>(
            ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName));
        var agents = Assert.IsType<AgentRegistry>(ctx.Get<AgentRegistry>(AgentRegistry.ServiceName));

        var llm = new LlmRuntime(ctx);
        _ = llm.RegisterAdapter(["mock"], adapter);

        var prompt = new SystemPrompt(ctx, new SystemPromptConfig());
        var loop = new AgentLoop(ctx, new AgentLoopConfig(), sessions, agents, projections, llm, prompt);
        return new FactoryStack(ctx, loop, agents);
    }

    /// <summary>开一个真插件 fiber，返回它和它的上下文（调用方／owner 那一层）。</summary>
    /// <param name="ctx">根上下文。</param>
    /// <returns>fiber 与它的内层上下文。</returns>
    private static async Task<(Fiber Fiber, Context Inner)> StartChildAsync(Context ctx)
    {
        Context? inner = null;
        var fiber = ctx.Plugin(
            new Plugin(
                (child, _) =>
                {
                    inner = child;
                    return Effect.None.Instance;
                },
                "late-extension-point.owner"));
        await fiber.AwaitAsync();
        return (fiber, Assert.IsType<Context>(inner));
    }

    /// <summary>唤醒一次，并等它收敛。</summary>
    /// <param name="stack">那一套。</param>
    /// <param name="text">这一趟说的话。</param>
    private static async Task SendAsync(DriverStack stack, string text)
    {
        stack.Agent.Followup(Message(text));
        await stack.Agent.WhenIdleAsync();
    }

    /// <summary>让"挂住"变成一条失败的断言，而不是等到整轮超时。</summary>
    /// <param name="task">要等的事。</param>
    private static async Task Promptly(Task task)
    {
        var winner = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.Same(task, winner);
        await task;
    }

    /// <summary>上游 <c>textResponse(text)</c> 的等价物。</summary>
    /// <param name="text">文本。</param>
    /// <returns>适配器脚本的一趟。</returns>
    private static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> TextScript(string text) =>
        Chunks(
            new BlockStartChunk(0, "text"),
            new TextDeltaChunk(0, text),
            new BlockEndChunk(0, new TextBlock(text)),
            new FinishChunk(StopFinish.Instance));

    /// <summary>给定一批 chunk，逐字照上游 <c>MockAdapter</c> 的流式脚本。</summary>
    /// <param name="chunks">这一趟要交付的 chunk。</param>
    /// <returns>适配器脚本的一趟。</returns>
    private static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> Chunks(
        params StreamChunk[] chunks) =>
        _ => ScriptedAdapter.Yield(chunks);

    /// <summary>请求里所有文本块的内容（<c>JSON.stringify(...).toContain</c> 的等价物）。</summary>
    /// <param name="request">这次请求。</param>
    /// <returns>按消息顺序拼起来的文本。</returns>
    private static string RequestText(GenerateOptions request) =>
        string.Join(
            "|",
            request.Messages
                .SelectMany(message => message.Content.OfType<TextBlock>())
                .Select(block => block.Text));

    /// <summary>挂一个 <c>agent/error</c> 收集器。</summary>
    /// <param name="ctx">上下文。</param>
    /// <param name="agent">只收这个代理的。</param>
    /// <returns>收集到的失败。</returns>
    private static List<Exception> WatchErrors(Context ctx, object agent)
    {
        var errors = new List<Exception>();
        _ = ctx.On(AgentEventNames.Error, args =>
        {
            var payload = (AgentErrorPayload)args![0]!;
            if (payload.Agent == agent)
            {
                lock (errors)
                {
                    errors.Add(payload.Error);
                }
            }

            return null;
        });
        return errors;
    }

    /// <summary>
    /// 上游 <c>:319</c>：<c>agent/turn-stopping</c> 里的 steer 让无工具的默认停止
    /// 在<b>同一回合</b>再走一步，且 steer 的文本进了第二次请求。
    /// </summary>
    [Fact]
    public async Task ASteerFromATurnStoppingListenerContinuesTheSameTurn()
    {
        var stack = await StartDriverAsync(
            TextScript("no tools, would stop here"),
            TextScript("continued because of steering"));

        var steered = 0;
        _ = stack.Ctx.On(AgentEventNames.TurnStopping, args =>
        {
            var payload = Assert.IsType<AgentTurnStoppingPayload>(args![0]);
            if (payload.Agent == stack.Agent && Interlocked.Exchange(ref steered, 1) == 0)
            {
                payload.Agent.Steer(Message("one more thing"));
            }

            return null;
        });

        await SendAsync(stack, "go");

        // 上游 `expect(adapter.requests).toHaveLength(2)`。
        Assert.Equal(2, stack.Adapter.Requests.Count);
        // 上游 `expect(JSON.stringify(adapter.requests[1]!.messages)).toContain('one more thing')`。
        Assert.Contains("one more thing", RequestText(stack.Adapter.Requests[1]), StringComparison.Ordinal);

        // 补格：监听器真的 steer 过、两步属于同一个回合、回合正常收口。
        Assert.Equal(1, Volatile.Read(ref steered));
        var log = stack.Session.SnapshotEvents().ToList();
        Assert.Single(log.OfType<TurnStartEvent>());
        Assert.Single(log.OfType<TurnEndEvent>());
        Assert.Equal(2, log.OfType<StepStartEvent>().Count());
        Assert.IsType<CompletedTurnEnd>(Assert.Single(log.OfType<TurnEndEvent>()).Reason);
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>
    /// 上游 <c>:346</c>：<c>agent/turn-stopping</c> 监听器抛错以 error 收口，
    /// 但循环仍然活着，第二次 send 正常跑到完成。
    /// </summary>
    [Fact]
    public async Task AThrowingTurnStoppingListenerEndsTheTurnWithAnErrorAndTheLoopSurvives()
    {
        var stack = await StartDriverAsync(TextScript("one"), TextScript("two"));
        var errors = WatchErrors(stack.Ctx, stack.Agent);

        var threw = 0;
        _ = stack.Ctx.On(AgentEventNames.TurnStopping, args =>
        {
            if (Interlocked.Exchange(ref threw, 1) == 0)
            {
                throw new InvalidOperationException("broken continuation plugin");
            }

            return null;
        });

        await SendAsync(stack, "first");

        // 上游 `findLast(turn/end)` 的 toMatchObject（两格逐字）。
        var end = Assert.Single(stack.Session.SnapshotEvents().OfType<TurnEndEvent>());
        var reason = Assert.IsType<ErrorTurnEnd>(end.Reason);
        Assert.Equal("broken continuation plugin", reason.Error.Message);
        Assert.Equal("UNKNOWN", reason.Error.Code);

        // 补格：监听器真的抛过、错误通知真的发过、这一步只花了一次模型请求。
        Assert.Equal(1, Volatile.Read(ref threw));
        Assert.Single(errors);
        Assert.Single(stack.Adapter.Requests);
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);

        // 上游「loop is still alive: a second send works normally」。
        await SendAsync(stack, "second");
        Assert.Equal(2, stack.Adapter.Requests.Count);
        var all = stack.Session.SnapshotEvents().ToList();
        Assert.Equal(new List<long> { 1, 2 }, all.OfType<TurnStartEvent>().Select(entry => entry.Turn).ToList());
        Assert.IsType<CompletedTurnEnd>(all.OfType<TurnEndEvent>().Last().Reason);
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>
    /// 上游 <c>:406</c>：<c>agent/status</c> 监听器在 idle 时抛错不许破坏拆解，
    /// 驱动器必须收敛、注册表条目不许泄漏。
    /// </summary>
    [Fact]
    public async Task AThrowingStatusListenerCannotBreakDisposalOrLeakTheRegistryEntry()
    {
        var adapter = new HangingAdapter();
        var stack = await StartFactoryAsync(adapter);
        var (fiber, ownerCtx) = await StartChildAsync(stack.Ctx);

        var handle = await stack.Agents.CreateAsync(ownerCtx, new CreateAgentOptions
        {
            SessionId = Sid("scoped"),
            AgentOptions = new AgentOptions { Provider = "mock", Model = "mock" },
        });
        var agent = handle.Agent;
        var errors = WatchErrors(stack.Ctx, agent);

        var statuses = new List<AgentStatus>();
        var threw = 0;
        _ = stack.Ctx.On(AgentEventNames.Status, args =>
        {
            var payload = (AgentStatusPayload)args![0]!;
            lock (statuses)
            {
                statuses.Add(payload.Status);
            }

            if (payload.Status == AgentStatus.Idle && Interlocked.Exchange(ref threw, 1) == 0)
            {
                throw new InvalidOperationException("broken status listener");
            }

            return null;
        });

        agent.Followup(Message("go"));
        // 上游 `await new Promise(r => setTimeout(r, 30))` 的等价物：等模型真的被叫起来。
        await Promptly(adapter.Entered.Task);

        // 上游 `await fiber.dispose()` ＋ `await driverDone(agent)`（注释 must not hang）。
        await Promptly(fiber.DisposeAsync());
        await Promptly(agent.WhenIdleAsync());

        // 上游唯一断言 `expect(ctx.agents.get(SessionId('scoped'))).toBeUndefined()`。
        Assert.Null(stack.Agents.Get(Sid("scoped")));

        // 补格：监听器真的抛过、两态迁移恰好一次、回合以 disposed 平衡收口、
        // 被吞掉不等于变成 error 回合、代理真的 Idle。
        Assert.Equal(1, Volatile.Read(ref threw));
        Assert.Equal(new List<AgentStatus> { AgentStatus.Running, AgentStatus.Idle }, statuses);
        Assert.Empty(errors);
        Assert.Equal(AgentStatus.Idle, agent.Status);
        await stack.Loop.DisposeAsync();
    }

    /// <summary>上游 <c>MockAdapter</c> 的脚本化等价物。</summary>
    /// <param name="script">逐次消费的模型脚本。</param>
    private sealed class ScriptedAdapter(
        IReadOnlyList<Func<GenerateOptions, IAsyncEnumerable<StreamChunk>>> script) : LlmAdapter
    {
        private int _calls;

        /// <summary>它收到的每一次请求。</summary>
        public List<GenerateOptions> Requests { get; } = [];

        /// <inheritdoc />
        public override async IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options)
        {
            var index = Interlocked.Increment(ref _calls) - 1;
            lock (Requests)
            {
                Requests.Add(options);
            }

            var step = script[Math.Min(index, script.Count - 1)];
            await foreach (var chunk in step(options).ConfigureAwait(false))
            {
                yield return chunk;
            }
        }

        /// <summary>把一批 chunk 交出去，不引入任何额外的调度点。</summary>
        /// <param name="chunks">这批 chunk。</param>
        /// <returns>异步流。</returns>
        internal static async IAsyncEnumerable<StreamChunk> Yield(StreamChunk[] chunks)
        {
            foreach (var chunk in chunks)
            {
                yield return chunk;
            }

            await Task.CompletedTask;
        }
    }

    /// <summary>上游 `new MockAdapter(['hang'])` 的等价物：进入模型后挂到信号中止。</summary>
    private sealed class HangingAdapter : LlmAdapter
    {
        /// <summary>第一次 <c>StreamAsync</c> 被推进时置位。</summary>
        public TaskCompletionSource Entered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <inheritdoc />
        public override async IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options)
        {
            Entered.TrySetResult();
            yield return new TextDeltaChunk(0, "work");
            await Task.Delay(Timeout.Infinite, options.Signal).ConfigureAwait(false);
            yield return new FinishChunk(StopFinish.Instance);
        }
    }
}
