namespace Dsh.AgentLoop.Tests;

using System.Reflection;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;

/// <summary>
/// 回合边界上的三种决策（上游 <c>packages/core/agent-loop/tests/coverage-edges.spec.ts</c>
/// 的 <c>:202</c>／<c>:482</c>／<c>:490</c>，三条一比一）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片。</b> §257 之后 <c>coverage-edges.spec.ts</c> 余 12 条，其中 8 条已按行号归属
/// 与夹具判成结构性挡住／既有同族（JS 抛非 Error 值、<c>step/end</c> 恒真、recovery 同族、
/// <c>finally</c> veto 后没有 <c>agent/error</c> 通道）。剩下 4 条待核，
/// <b><c>:452</c> 本片判为结构性挡住</b>：上游用 <c>Object.defineProperty</c> 把
/// <c>LlmError.message</c> 换成会抛的 getter，让 <c>errorChain</c> 塌成
/// <c>&lt;unrenderable value&gt;</c>；本仓 <c>LlmError</c> 是 <c>sealed</c>、
/// <c>Message</c> 无法覆盖，而 <c>ReactLoopAgent.ErrorChain</c> 直读
/// <c>error.Message</c> 且<b>不 catch</b>（带 sentinel 的 <c>Errors.RenderChain</c> 在
/// 另一条链上），hostile getter 会直接冒出 append ⇒ 那一格在本仓没有落点。
/// 取其余三条，它们同属「<b>回合边界上的决策</b>」一族：拆解时 disposed 优先于 aborted、
/// 没有驱动器预留不许开回合、收口时注入的下一步被前步否决。
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复，逐一点名：</b>
/// ① <c>ReactLoopAgentTests.ADisposalNeverLatchesAWake</c> 用
/// <c>Cancel(new DisposedAgentCancel())</c> 判的是「拆解不闩 wake」，
/// <c>ACancelledTurnRecordsTheAbortedReasonAndCloses</c> 判的是普通取消的
/// <c>AbortedTurnEnd</c>；<c>:202</c> 判的是<b>拆 owner fiber 时</b>
/// <c>turn/end.reason</c> 恰为 <c>{ kind: 'aborted', reason: { kind: 'disposed' } }</c>。
/// ② <c>:482</c> 的错误文案 <c>turn without driver reservation</c> 在本仓测试里
/// <b>零命中</b>；§255 T3 拆 fiber 判的是注册表与状态，不碰「直射入口守卫」。
/// ③ <c>ReactLoopAgentTests.APreStepListenerCanRejectTheStepAndTheTurnEndsBlocked</c>
/// 是<b>第一步就拒</b>（<c>model.Calls == 0</c>）；<c>:490</c> 是走完一趟模型、
/// 由 <c>agent/turn-stopping</c> 注入下一步、再在<b>第二次</b> pre-step 拒
/// （上游独有 <c>proposals === 2</c> 与 <c>requests.length === 1</c>）。
/// <c>StepStreamingTests</c> 用 <c>TurnStopping</c> 的 steer 判的是 max-tokens 黏性，
/// 不是 blocked 收口。
/// </para>
/// <para>
/// <b>上游盲区／形状差异，逐格写明：</b> ① 无插件装载层（<c>C264</c>）⇒ 直接
/// <c>new ReactLoopAgent(...)</c>；工厂侧用真 <c>AgentLoop</c> ＋ <c>AgentRegistry</c>。
/// ② 上游 <c>(agent as unknown as { turn(): Promise&lt;boolean&gt; }).turn()</c> 用 TS
/// 类型断言调私有 <c>turn()</c>；本仓 <c>TurnAsync()</c> 是 <c>private</c>，
/// 用反射 <c>GetMethod(..., NonPublic | Instance)</c> 调用 —— <b>测试写法等价物，
/// 不新增差异号</b>。③ <c>driverDone(agent)</c> 读私有 <c>done</c> ⇒
/// <c>WhenIdleAsync()</c>；④ 上游 <c>setTimeout(30)</c> ⇒ <c>HangingAdapter.Entered</c>
/// TCS 有界等，不靠固定睡眠。⑤ 上游 <c>createUserMessage({ source: { kind: 'test' } })</c>
/// 靠 <c>declare module</c> 扩展 <c>MessageSourceMap</c>；本仓 <c>MessageSource</c> 是
/// 封闭类型，用默认 user 来源（上游这三条断言都不判 source）。
/// ⑥ <c>toEqual({ kind: 'aborted', reason: { kind: 'disposed' } })</c> ⇒ 本仓
/// <c>AbortedTurnEnd(DisposedAgentCancel)</c> 的 record 相等；
/// <c>toEqual({ kind: 'blocked' })</c> ⇒ <c>BlockedTurnEnd</c> 的 record 相等。
/// ⑦ 上游 <c>inner.agentLoop.create(...)</c> 靠 cordis 的 <c>this.ctx</c> 重绑 ⇒
/// 本仓显式收 <c>ownerCtx</c>（<c>C001</c>／<c>C037</c>／<c>C247</c>）。
/// </para>
/// <para>
/// <b>⚠️ 判据补格（上游没判的那一半）：</b> <c>:202</c> 上游只
/// <c>toContainEqual</c> 一条 reason ⇒ 补 <c>turn/end</c> 恰好一条、注册表里查不到代理、
/// 状态 Idle。<c>:482</c> 上游只判抛错文案与 idle ⇒ 补模型零请求、
/// <c>turn/start</c> 未落盘（守卫发生在任何 append 之前）。<c>:490</c> 补状态 Idle、
/// 第一步的 <c>step/start</c> 真的进日志（证明第二次提议不是凭空来的）、
/// <c>turn/end</c> 恰好一条。
/// </para>
/// </remarks>
public sealed class TurnBoundaryDecisionsTests
{
    private static SessionId Sid(string value) => new(value);

    private static UserMessage Message(string text) =>
        Messages.CreateUserMessage([new TextBlock(text)]);

    /// <summary>驱动器侧装好的一套服务（T2／T3）。</summary>
    /// <param name="Ctx">上下文。</param>
    /// <param name="Agent">驱动器。</param>
    /// <param name="Session">它驱动的会话。</param>
    /// <param name="Adapter">脚本化适配器。</param>
    private sealed record DriverStack(
        Context Ctx,
        ReactLoopAgent Agent,
        Session Session,
        ScriptedAdapter Adapter);

    /// <summary>工厂侧装好的一套服务（T1）。</summary>
    /// <param name="Ctx">根上下文。</param>
    /// <param name="Loop">代理工厂。</param>
    /// <param name="Agents">注册表。</param>
    private sealed record FactoryStack(Context Ctx, AgentLoop Loop, AgentRegistry Agents);

    /// <summary>装驱动器侧的一套服务（与 §257 同形）。</summary>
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

    /// <summary>装工厂侧的一套服务（T1 需要真拆解路径）。</summary>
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
                "turn-boundary-decisions.owner"));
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

    /// <summary>日志里所有事件的类型（按落盘顺序）。</summary>
    /// <param name="session">会话。</param>
    /// <returns>类型序列。</returns>
    private static List<string> Types(Session session) =>
        session.SnapshotEvents().Select(entry => entry.Type).ToList();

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

    /// <summary>上游 <c>:202</c>：拆 owner fiber 时，disposed 赢得 aborted 分类。</summary>
    /// <remarks>
    /// 上游只 <c>toContainEqual({ kind: 'aborted', reason: { kind: 'disposed' } })</c>。
    /// 本片用 record 相等逐字对应，并补耐久日志里 <c>turn/end</c> 恰好一条、
    /// 注册表查不到代理、状态 Idle（§255 T3 的三个观察面换个角度看同一条拆解路径）。
    /// </remarks>
    [Fact]
    public async Task ADisposalDuringStreamingProducesTheDisposedTurnReason()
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

        var reasons = new List<TurnEndReason>();
        _ = stack.Ctx.On(SessionStore.EventEvent, args =>
        {
            if (args[1] is TurnEndEvent end)
            {
                lock (reasons)
                {
                    reasons.Add(end.Reason);
                }
            }

            return null;
        });

        agent.Followup(Message("go"));
        // 上游 `await new Promise(r => setTimeout(r, 30))` 的等价物。
        await Promptly(adapter.Entered.Task);

        await Promptly(fiber.DisposeAsync());
        await Promptly(agent.WhenIdleAsync());

        // 上游 `expect(reasons).toContainEqual({ kind: 'aborted', reason: { kind: 'disposed' } })`。
        Assert.Contains(new AbortedTurnEnd(new DisposedAgentCancel()), reasons);

        // 判据补格。
        Assert.Single(reasons);
        Assert.Null(stack.Agents.Get(Sid("scoped")));
        Assert.Equal(AgentStatus.Idle, agent.Status);
        await stack.Loop.DisposeAsync();
    }

    /// <summary>上游 <c>:482</c>：没有驱动器预留时，直射 <c>turn()</c> 被拒、代理仍 idle。</summary>
    /// <remarks>
    /// 上游用 TS 类型断言调私有 <c>turn()</c>；本仓用反射调 <c>private TurnAsync()</c>。
    /// <c>async</c> 方法的守卫异常落在返回的 Task 里，<c>MethodInfo.Invoke</c> 不包
    /// <c>TargetInvocationException</c>，于是断言能直接看到原始
    /// <c>InvalidOperationException</c>。补格钉住「守卫发生在任何 append／请求之前」。
    /// </remarks>
    [Fact]
    public async Task RejectsADirectTurnInvocationWithoutADriverReservation()
    {
        var stack = await StartDriverAsync();

        var method = typeof(ReactLoopAgent).GetMethod(
            "TurnAsync",
            BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(method);

        var task = Assert.IsAssignableFrom<Task<bool>>(method.Invoke(stack.Agent, null));

        // 上游 `await expect(...turn()).rejects.toThrow('turn without driver reservation')`。
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () => await task);
        Assert.Contains("turn without driver reservation", error.Message);

        // 上游 `expect(agent.status).toBe('idle')`。
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);

        // 判据补格：守卫在任何 append 与模型请求之前。
        Assert.Empty(stack.Adapter.Requests);
        Assert.DoesNotContain(SessionEventTypes.TurnStart, Types(stack.Session));
    }

    /// <summary>上游 <c>:490</c>：收口时注入的下一步被前步否决 ⇒ 回合以 blocked 收口。</summary>
    /// <remarks>
    /// 上游三格：<c>proposals === 2</c>、<c>requests.length === 1</c>、
    /// <c>end.data.reason</c> <c>toEqual({ kind: 'blocked' })</c>。
    /// 与既有「第一步就拒」判据的区别在<b>第二次提议由 turn-stopping 的注入触发</b>；
    /// 本片补状态 Idle、第一步 <c>step/start</c> 真的进日志、<c>turn/end</c> 恰好一条。
    /// </remarks>
    [Fact]
    public async Task ClosesAnEnteredTurnAsBlockedWhenItsNextStepIsRejected()
    {
        var stack = await StartDriverAsync(TextScript("first step"));

        var proposals = 0;
        _ = stack.Ctx.On(AgentEventNames.PreStep, args =>
        {
            if (Interlocked.Increment(ref proposals) == 2)
            {
                return PreStepDecision.Reject;
            }

            var next = (Func<object?>)args[^1]!;
            return next();
        });

        _ = stack.Ctx.On(AgentEventNames.TurnStopping, args =>
        {
            var payload = Assert.IsType<AgentTurnStoppingPayload>(args![0]);
            if (payload.Agent == stack.Agent)
            {
                // 上游 `createUserMessage({ source: { kind: 'test' } })`；
                // 本仓 MessageSource 封闭，用默认 user 来源（断言不判 source）。
                payload.Agent.Inject(Message("do not enter the next step"));
            }

            return null;
        });

        await SendAsync(stack, "go");

        // 上游 `expect(proposals).toBe(2)` / `expect(adapter.requests).toHaveLength(1)`。
        Assert.Equal(2, proposals);
        Assert.Single(stack.Adapter.Requests);

        // 上游 `expect(end?.type === 'turn/end' && end.data.reason).toEqual({ kind: 'blocked' })`。
        var end = Assert.Single(stack.Session.SnapshotEvents().OfType<TurnEndEvent>());
        Assert.Equal(new BlockedTurnEnd(), end.Reason);

        // 判据补格。
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
        Assert.Contains(SessionEventTypes.StepStart, Types(stack.Session));
    }

    /// <summary>逐次消费脚本的适配器（与 §257 同形）。</summary>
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

            await Task.CompletedTask.ConfigureAwait(false);
        }
    }

    /// <summary>说半句就挂住的假适配器（回合中拆 fiber 的那个现场）。</summary>
    /// <remarks>
    /// 挂在请求信号上，不是挂在 <c>Task.Yield</c> 上（§237 的同形坑）。
    /// <see cref="Entered"/> 是「模型真的被叫起来了」的同步点，替代上游的 30ms 睡眠。
    /// </remarks>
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
