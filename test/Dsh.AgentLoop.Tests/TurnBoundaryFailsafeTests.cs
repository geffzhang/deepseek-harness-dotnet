namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;

/// <summary>
/// 回合边界上的三道 fail-safe（上游 <c>loop.spec.ts</c> 的 <c>:1729</c>／<c>:1861</c>／
/// <c>:1888</c>，三条一比一）。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么这三条自立成一片。</b> <c>loop.spec.ts</c> 余下的七条里，<c>:1759</c>／<c>:1784</c>／
/// <c>:1806</c>／<c>:1832</c> 是一组「重入 send」判据，全靠 <c>await Promise.resolve()</c>／
/// <c>queueMicrotask</c> 卡微任务顺序，.NET 上照抄只会得到一条假缝；本片取另外三条，
/// 它们分别落在<b>提交点之后</b>、<b>回合收口处</b>、<b>owner fiber 边界</b>，
/// 都是"出错/被拆时不能把整条循环带走"的同一族防御，但机制互不等价。
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复，逐一点名：</b>
/// ① <c>AgentEventsTests.ContainsEachSynchronousThrowAndReturnedTaskFailure</c> 是
/// <c>tests/agent.spec.ts</c> 的事件分发层，直接喂 <c>AgentEventDispatch</c>，一次循环都没跑；
/// 本片 T1 判的是<b>整条循环</b>在 <c>step/end</c> 观察者抛错后仍然发起第二次模型请求。
/// ② <c>StepStreamingTests.PreservesTheStreamFailureWhenItsDurableSettlementIsRejected</c> 是
/// "流失败 ＋ 结算被拒"（<c>cancel.spec.ts</c> 同族），不是 <c>MockAdapter([])</c> 的
/// <i>script exhausted</i> 归一化；<c>ReactLoopInboxTests.KeepsOtherListenersRunningWhenOneThrows</c>
/// 是 <c>AgentInboxEvents.Inserted</c> 那一层，不是 <c>session/event</c> 的 post-commit 观察者。
/// ③ <c>AgentLoopFactoryTests.OwnerUnloadDrainsBeforeUnregisteringAndBeforeDetachingTheSession</c>
/// 属 <b>resume.spec.ts</b>，判的是"排干 → 摘代理 → 摘会话"的先后<b>顺序</b>；本片 T3 属
/// <b>loop.spec.ts:1888</b>，判的是拆 fiber 之前 <c>status === 'running'</c>、拆完等驱动器收口、
/// 之后注册表里查不到代理。两者共用 <c>ownerCtx.Effect</c> 这道缝，但断言面不同：既有那条
/// 读的是 <c>agent/disposed</c> 监听器里的瞬时态，本片读的是<b>拆解前/后的状态与查询结果</b>。
/// <c>ArchiveAdmissionTests.StopsAnsweringOnceTheRegisteringFiberIsDisposed</c> 只判监听器寿命。
/// </para>
/// <para>
/// <b>上游盲区／形状差异，逐格写明：</b> ① 上游 <c>ctx.plugin(AgentLoop, { agents: [] })</c>
/// 之后走 <c>ctx.agentLoop.create(...)</c>；本仓没有插件装载层（<c>C264</c>），T1/T2 与 §237 起的
/// 惯例一样直接 <c>new ReactLoopAgent(...)</c>，观察面仍是 <c>Followup</c> ＋ <c>WhenIdleAsync</c>
/// ＋ <c>SnapshotEvents</c> ＋ <c>Requests</c>。② 上游 <c>waitForIdle</c> 订阅
/// <c>agent/status</c> 的 idle 边；本仓 <c>WhenIdleAsync()</c> 是等静默，不是等一条边
/// （§254 记过：配置启动会自播初始 idle，订阅边会捕到落败边）。③ 上游
/// <c>errors[0].failure</c> 用 <c>toEqual({ message, code })</c> 深比较两个键；本仓
/// <c>LlmFailure</c> 另有四个可选格，于是除逐字判 <c>message</c>／<c>code</c> 之外，
/// 还要把四个可选格钉成空——这才是"对象只有两个键"的等价物。④ 上游
/// <c>driverDone(agent)</c> 读私有 <c>done</c>；本仓用 <c>WhenIdleAsync()</c> 等驱动器收口。
/// ⑤ 上游 <c>setTimeout(30)</c> 等回合起来；本仓用挂住适配器自己置位的 TCS 有界等，
/// 不靠固定睡眠。⑥ 上游在 <c>inner.agentLoop.create(...)</c> 里靠 cordis 的 <c>this.ctx</c>
/// 重绑把 effect 挂到 fiber 上；本仓显式收 <c>ownerCtx</c>（<c>C001</c>／<c>C037</c>／<c>C247</c>）。
/// </para>
/// <para>
/// <b>⚠️ 判据补格（上游没判的那一半）：</b> T1 上游只写 <c>adapter.requests</c> 长度与
/// <c>turn/end</c> 的 kind，却<b>没有断言那个监听器真的抛过</b>——"观察者压根没被调用"也全绿。
/// 本片补 <c>thrown == 1</c>、<c>step/end</c> 真的在日志里、<c>echo</c> 真的执行过一次三格。
/// T2 上游的 live relay 与 durable 日志只各判了 <c>kind: 'error'</c>，注释才说
/// <i>"The durable failure and live relay describe the same failed turn"</i>；本片补两者与
/// <c>agent/error</c> 载荷描述同一个 <c>LlmFailure</c>。T3 上游只判注册表查不到，
/// 本片补拆之后 <c>Status == Idle</c>，钉住"停循环"而不只是"摘条目"。
/// </para>
/// </remarks>
public sealed class TurnBoundaryFailsafeTests
{
    private static SessionId Sid(string value) => new(value);

    private static UserMessage Message(string text) =>
        Messages.CreateUserMessage([new TextBlock(text)]);

    /// <summary>T1/T2 装好的驱动器与它那一套服务。</summary>
    /// <param name="Ctx">上下文。</param>
    /// <param name="Agent">驱动器。</param>
    /// <param name="Session">它驱动的会话。</param>
    /// <param name="Adapter">脚本化适配器（挂在 <c>mock</c> 路由上）。</param>
    /// <param name="Tools">工具运行时。</param>
    private sealed record DriverStack(
        Context Ctx,
        ReactLoopAgent Agent,
        Session Session,
        ScriptedAdapter Adapter,
        ToolRuntime Tools);

    /// <summary>T3 装好的工厂与它那一套服务。</summary>
    /// <param name="Ctx">根上下文。</param>
    /// <param name="Loop">代理工厂。</param>
    /// <param name="Agents">注册表。</param>
    private sealed record FactoryStack(Context Ctx, AgentLoop Loop, AgentRegistry Agents);

    /// <summary>装一整套驱动服务；空脚本即模拟上游 <c>new MockAdapter([])</c>。</summary>
    /// <param name="script">逐次消费的模型脚本。</param>
    /// <returns>装好的一套。</returns>
    private static async Task<DriverStack> StartDriverAsync(
        params Func<GenerateOptions, IAsyncEnumerable<StreamChunk>>[] script)
    {
        var ctx = new Context();
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
        await ctx.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();
        var store = Assert.IsType<SessionStore>(ctx.Get<SessionStore>(SessionStore.ServiceName));
        var projections = Assert.IsType<SessionProjectionRegistry>(
            ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName));
        _ = projections.Register(InboxProjectionUnit.Instance);
        _ = projections.Register(TurnBoundaryProjectionUnit.Instance);

        var prompt = new SystemPrompt(ctx, new SystemPromptConfig());
        await ctx.Plugin(ToolRuntime.Plugin).AwaitAsync();
        var tools = Assert.IsType<ToolRuntime>(ctx.Get<ToolRuntime>(ToolRuntime.ServiceName));

        var adapter = new ScriptedAdapter(script);
        var llm = new LlmRuntime(ctx);
        _ = llm.RegisterAdapter(["mock"], adapter);

        // ⚠️ 显式传 caller：SessionStore.Enter 只给"已发布"的会话挂 publication，
        // 而 session/event 观察者只在 publication 非空时才被解析与调用。不传的话
        // 事件分发仍然成立，但归属落到插件自己的 ctx 上，T1 的监听器就不是"根上那个观察者"。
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

        return new DriverStack(ctx, agent, session, adapter, tools);
    }

    /// <summary>装工厂侧的一套服务（T3 需要真 <c>AgentLoop</c> 与真注册表）。</summary>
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
                "turn-boundary-failsafe.owner"));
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

    /// <summary>注册上游那个 <c>echo</c> 工具；每次真的执行就通知一次。</summary>
    /// <param name="stack">那一套。</param>
    /// <param name="onExecute">执行时的回调。</param>
    private static void RegisterEcho(DriverStack stack, Action onExecute) =>
        _ = stack.Tools.Register(
            DefineTool.Create(new DefineToolOptions
            {
                Name = "echo",
                Description = string.Empty,
                Parameters = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["text"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" },
                },
                Output = new ToolOutputSpec(
                    new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" },
                    (_, value) => [new TextBlock(value as string ?? string.Empty)]),
                Execute = (_, _) =>
                {
                    onExecute();
                    return Task.FromResult<object?>("x");
                },
            }),
            stack.Ctx);

    /// <summary>上游 <c>loop.spec.ts:1729</c>：post-commit 的 <c>step/end</c> 观察者抛错不改续跑。</summary>
    /// <remarks>
    /// <b>五格一起判，因为四格都能单独错。</b> ① 两次模型请求（上游 <c>toHaveLength(2)</c>）；
    /// ② <c>turn/end</c> 的 <c>kind</c> 是 <c>completed</c>；③ 监听器真的抛过一次（补格）；
    /// ④ <c>step/end</c> 真的进了日志（补格：观察者挂在正确的事件上）；⑤ <c>echo</c> 真的
    /// 执行过一次（补格：第二次请求是工具调用驱动的续跑，不是别的路径凑出来的两趟）。
    /// 少了 ③，"监听器压根没被调用"会绿得有理——而那正是这条判据唯一要防的事。
    /// </remarks>
    [Fact]
    public async Task ContainsAStepEndObserverFailureWithoutChangingContinuation()
    {
        var stack = await StartDriverAsync(
            Chunks(
                new BlockStartChunk(0, "tool-call"),
                new ToolCallDeltaChunk(0, new ToolCallId("c1"), "echo", """{"text":"x"}"""),
                new BlockEndChunk(0, new ToolCallBlock(new ToolCallId("c1"), "echo", """{"text":"x"}""")),
                new UsageChunk(new TokenUsage(10, 5)),
                new FinishChunk(ToolCallsFinish.Instance)),
            Chunks(
                new BlockStartChunk(0, "text"),
                new TextDeltaChunk(0, "continued after tool call"),
                new BlockEndChunk(0, new TextBlock("continued after tool call")),
                new FinishChunk(StopFinish.Instance)));

        var executions = 0;
        RegisterEcho(stack, () => Interlocked.Increment(ref executions));

        var thrown = 0;
        _ = stack.Ctx.On(SessionStore.EventEvent, args =>
        {
            if (args[1] is StepEndEvent && Interlocked.Exchange(ref thrown, 1) == 0)
            {
                throw new InvalidOperationException("bad step/end listener");
            }

            return null;
        });

        await SendAsync(stack, "go");

        // 上游 `expect(adapter.requests).toHaveLength(2)`：观察者失败没有把循环带走。
        Assert.Equal(2, stack.Adapter.Requests.Count);

        // 上游 `turnEnd?.type === 'turn/end' && turnEnd.data.reason.kind` → 'completed'。
        var turnEnd = Assert.Single(stack.Session.SnapshotEvents().OfType<TurnEndEvent>());
        Assert.IsType<CompletedTurnEnd>(turnEnd.Reason);
        Assert.Equal("completed", turnEnd.Reason.Kind);

        // 判据补格（上游从没断言过 `threw === true`）。
        Assert.Equal(1, Volatile.Read(ref thrown));
        Assert.Equal(1, Volatile.Read(ref executions));
        Assert.Contains(SessionEventTypes.StepEnd, Types(stack.Session));
    }

    /// <summary>上游 <c>loop.spec.ts:1861</c>：模型错误归一化后落在回合边界上。</summary>
    /// <remarks>
    /// <b>三个观察面缺一不可。</b> ① <c>agent/error</c> 载荷是 <c>LlmError</c>，
    /// 且 <c>failure</c> 逐字等于 <c>{ message: 'MockAdapter: script exhausted', code: 'UNKNOWN' }</c>；
    /// ② live relay 的 <c>turn/end</c> 原因是 <c>error</c>；③ 耐久日志里那条 <c>turn/end</c>
    /// 也是 <c>error</c>。上游注释点明"耐久失败与直播转发描述的是同一个失败"，却只判了两个
    /// <c>kind</c>；本片把三处的 <c>LlmFailure</c> 逐字段对上，中间少判一处就有一整类错法全绿。
    /// </remarks>
    [Fact]
    public async Task RecordsNormalizedModelErrorsOnTheTurnBoundary()
    {
        // 上游 `new MockAdapter([])`：脚本耗尽 → 普通 Error('MockAdapter: script exhausted')。
        var stack = await StartDriverAsync();

        var errors = new List<Exception>();
        _ = stack.Ctx.On(AgentEventNames.Error, args =>
        {
            var payload = (AgentErrorPayload)args![0]!;
            if (payload.Agent == stack.Agent)
            {
                lock (errors)
                {
                    errors.Add(payload.Error);
                }
            }

            return null;
        });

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

        await SendAsync(stack, "hi");

        // 上游 `expect(errors).toHaveLength(1)` / `toBeInstanceOf(LlmError)` / `failure` 的 toEqual。
        var llmError = Assert.IsType<LlmError>(Assert.Single(errors));
        var failure = llmError.Failure;
        Assert.Equal("MockAdapter: script exhausted", failure.Message);
        Assert.Equal("UNKNOWN", failure.Code);
        // 上游那个对象只有两个键：本仓 LlmFailure 的四个可选格必须是空的。
        Assert.Null(failure.Status);
        Assert.Null(failure.ProviderRetryAfterMs);
        Assert.Null(failure.RequestId);
        Assert.Null(failure.OffloadImages);

        // 上游 `expect(reasons[0]).toMatchObject({ kind: 'error' })`（live relay）。
        var live = Assert.IsType<ErrorTurnEnd>(Assert.Single(reasons));
        Assert.Equal("error", live.Kind);

        // 上游 `agent.session.snapshotEvents().find(e => e.type === 'turn/end')`（耐久日志）。
        var durable = Assert.IsType<ErrorTurnEnd>(
            Assert.Single(stack.Session.SnapshotEvents().OfType<TurnEndEvent>()).Reason);
        Assert.Equal("error", durable.Kind);

        // 判据补格：同一条失败，三处描述一致。
        Assert.Equal(live.Error, durable.Error);
        Assert.Equal(failure, durable.Error);
    }

    /// <summary>上游 <c>loop.spec.ts:1888</c>：回合中拆掉 loop fiber 会停循环并从注册表摘掉代理。</summary>
    /// <remarks>
    /// <b>拆前后四格缺一不可。</b> 拆之前：注册表里就是那个代理、状态是 <c>running</c>
    /// （上游 <c>expect(agent.status).toBe('running')</c>）；拆之后：等驱动器收口
    /// （上游 <c>await driverDone(agent)</c>）、注册表里查不到（上游 <c>toBeUndefined()</c>）。
    /// 少了"拆之前 running"，回合可能早跑完了，这条就退化成一次普通的生命周期拆除；
    /// 少了"拆之后 Idle"（补格），只摘注册表而让驱动继续跑也全绿。
    /// </remarks>
    [Fact]
    public async Task DisposingTheLoopFiberMidTurnStopsTheLoop()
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

        // 上游 `expect(ctx.agents.get(SessionId('scoped'))).toBe(agent)`。
        Assert.Same(agent, stack.Agents.Get(Sid("scoped")));

        agent.Followup(Message("go"));
        // 上游 `await new Promise(r => setTimeout(r, 30))` 的等价物：等模型真的被叫起来。
        await Promptly(adapter.Entered.Task);
        Assert.Equal(AgentStatus.Running, agent.Status);

        await Promptly(fiber.DisposeAsync());
        await Promptly(agent.WhenIdleAsync());

        // 上游 `expect(ctx.agents.get(SessionId('scoped'))).toBeUndefined()`。
        Assert.Null(stack.Agents.Get(Sid("scoped")));

        // 判据补格：不只是摘了条目，驱动器真的停了。
        Assert.Equal(AgentStatus.Idle, agent.Status);
        await stack.Loop.DisposeAsync();
    }

    /// <summary>给定一批 chunk，逐字照上游 <c>MockAdapter</c> 的流式脚本。</summary>
    /// <param name="chunks">这一趟要交付的 chunk。</param>
    /// <returns>适配器脚本的一趟。</returns>
    private static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> Chunks(
        params StreamChunk[] chunks) =>
        _ => ScriptedAdapter.Yield(chunks);

    /// <summary>逐次消费脚本的适配器；空脚本逐字抛上游那句 <c>MockAdapter: script exhausted</c>。</summary>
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

            // 上游 MockAdapter.stream 的 `if (!entry) throw new Error('MockAdapter: script exhausted')`。
            if (script.Count == 0)
            {
                throw new InvalidOperationException("MockAdapter: script exhausted");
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
    /// <b>挂在请求信号上，不是挂在 <c>Task.Yield</c> 上。</b> 后者的续体会被排到线程池，
    /// 另一个线程可能抢在拆解之前把它跑完 ⇒ 那个窗口根本不存在（§237 的同形坑）。
    /// <see cref="Entered"/> 是"模型真的被叫起来了"的同步点，替代上游的 30ms 睡眠。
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
