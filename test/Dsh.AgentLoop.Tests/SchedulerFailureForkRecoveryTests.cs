namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;

/// <summary>
/// 一次活的工具调度失败之后，fork 出来的会话仍按模型顺序补齐两条工具结果并接着跑
/// （上游 <c>packages/core/agent-loop/tests/resume.spec.ts</c> 的
/// <c>it.each(['resume','fork'])</c> <c>:979</c> 的 fork 档）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：按 §198 第二十三次「旧判断被证伪后回头重判它压住的其它族」。</b>
/// 账本 26567／26749／26928／27409／32930／33351／35652／35888 与 §303 都把
/// <c>:979</c> 记成「依赖调度失败补偿结果 ＋ <c>turn/end</c> 原因，而步主
/// <c>agent.ts</c> 的活、<c>agent.ts</c> 余 510 行未移植 ⇒ 端到端暂不可落」。
/// 前半句<b>早已过时</b>（B3 之后本仓有 <c>ToolCallScheduler</c>／
/// <c>IToolSchedulerSeam.PrepareAsync</c>／<c>SessionRepair</c> 的两个补偿码），
/// 但 §303 复核后改成「补偿只在 resume／fork 边界、调度当场不补 <c>tool/result</c>
/// ⇒ <c>stored</c> 那两格是真·落差」⇒ 维持余账。
/// </para>
/// <para>
/// <b>⚠️ 这次被推翻的正是「真·落差」这四个字。</b> 逐格核到生产：
/// <c>ToolCallRecovery.Observe</c> 从 <c>AssistantMessageEvent</c> 的每个
/// <c>ToolCallBlock</c> 建一条 pending（<c>CallSeq = null</c>），只有后来落过
/// <c>ToolCallEvent</c> 的那条才被标成 started；<c>Results()</c> 于是按模型顺序补
/// <c>[TOOL_OUTCOME_UNKNOWN, TOOL_NOT_STARTED]</c> —— 与上游 <c>stored</c> 那两格
/// <b>逐字相同</b>。唯一条件是前缀里不能出现 <c>StepEndEvent</c>／<c>TurnEndEvent</c>
/// （<c>Observe</c> 在这三条边界上会 <c>Clear()</c>）⇒ 按 §292／§293
/// <c>ForkedToolHistoryRequestTests</c> 的切口惯例，把 boundary 切在
/// <b>失败的 <c>turn/end</c> 之前</b>，就得到上游用「步主当场补」得到的同一份日志。
/// ⇒ <b>「补偿落点不同」≠「补偿结果不可观察」</b>，旧账把落点差当成了行为差。
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复，逐一点名：</b>
/// ① <c>ForkedToolHistoryRequestTests</c>（§292／§293）五档切口全是
/// <b>正常工具结果</b>的 fork 补给，不注入调度失败、不判两个补偿码；
/// ② <c>Dsh.Session.Tests/SessionRepairTests.OpenTurnClosers_*</c> 是
/// <b>补偿算法单元</b>，不经过 <c>ReactLoopAgent</c>／<c>IToolSchedulerSeam</c>／
/// 下一趟模型请求；③ <c>AbortedToolBatchContextsTests</c>（§261）／
/// <c>InjectionDeferralAcrossTurnsTests</c>（§299）判的是取消路径，
/// 不是 prepare 抛错；④ <c>ToolCallSchedulerTests</c> 是调度器假接缝单元。
/// ⇒ <b>单元判据 ≠ 入口判据</b>，全仓没有「调度 prepare 失败 → fork 切口补两条结果
/// → 下一趟请求按模型顺序配对」这一条链。
/// </para>
/// <para>
/// <b>形状差（写明等价物、改钉等价后果、不新增号）：</b>
/// 上游 <c>first.tools[TOOL_RUNTIME_SCHEDULER].prepare = () =&gt; { throw ... }</c>
/// ⇒ 本仓直接在 <b>root ctx</b> 上 <c>new ToolRuntime(ctx, ...)</c>（不走
/// <c>ToolRuntime.Plugin</c>），让 <c>tools:scheduler</c> 与 root 同 fiber，再
/// <c>ctx.SetService(ToolRuntime.SchedulerServiceName, new FailingPrepareSeam())</c>
/// 把 prepare 换成一次性抛错的替身，异常原样穿过
/// <c>IToolSchedulerSeam.PrepareAsync</c>。⚠️ 两条实测错路：① 走 Plugin 时服务在
/// 插件作用域提供，root ctx 跨 fiber 设置会被拒
/// （<c>cannot set property "tools:scheduler" in multiple fibers</c>）；
/// ② 改用 <c>ToolEvents.PreExecute</c> 抛时 <c>ToolRuntime.PrepareExecutionAsync</c>
/// 会把异常折成 <c>FinalResult</c>，回合反而 <c>completed</c>；
/// <c>MockAdapter</c> 的两个工具调用块 ⇒ <c>ToolCallBlock</c> ＋
/// <c>ToolCallsFinish</c>；<c>readStoredEvents</c> ⇒ <c>Session.SnapshotEvents()</c>；
/// <c>ctx.agents.create({seed})</c> ⇒ <c>SessionForkSeed.Build</c> ＋
/// <c>SessionStore.Create(seed)</c> ＋ 同一 <c>LlmRuntime</c> 上的第二个
/// <c>ReactLoopAgent</c>；<c>JSON.stringify(...).toContain</c> ⇒
/// 逐消息压成 <c>user:</c>／<c>call:</c>／<c>result:</c> 序列再逐位比。
/// ⚠️ 上游的 <c>resume</c> 档不在本片：本仓 <c>ResumeAsync</c> 的
/// <c>InterruptedTurnClosers</c> 只在末回合未闭合时补，而调度失败已落下
/// <c>turn/end</c> ⇒ 那一档是真落差（§303 已具名），本片只收 fork 档，
/// 不冒充两档全落。
/// </para>
/// <para>
/// <b>⚠️ 补格（上游没断过的那半）：</b> 每条都补
/// 「两个调用确实声明过、只有一条真的开始过」的正对照、零 <c>tool/result</c> 落盘、
/// <c>ErrorTurnEnd</c> 的 <c>UNKNOWN</c> 码、Idle、seed 前缀逐位一致、
/// 请求恰好一趟、两个回合号连续。<b>否定断言必配成功路径正对照</b>
/// （§297／§302／§304／§305）：只判「失败后补齐」时「把整条工具链废掉」
/// 也可能凑出形状 ⇒ 下一趟必须真的把 six 项历史送进请求并收敛。
/// </para>
/// </remarks>
public sealed class SchedulerFailureForkRecoveryTests
{
    private const string FailureText = "scheduler prepare failed";

    private static readonly ToolCallId Started = new("started");
    private static readonly ToolCallId Pending = new("pending");

    private static SessionId Sid(string value) => new(value);

    private static UserMessage Message(string text) =>
        Messages.CreateUserMessage([new TextBlock(text)]);

    /// <summary>装好的一套：失败代理与 fork 出来的 child 共用同一个上下文与适配器。</summary>
    /// <param name="Ctx">上下文。</param>
    /// <param name="Store">会话存储。</param>
    /// <param name="Projections">投影注册表。</param>
    /// <param name="Prompt">提示词服务。</param>
    /// <param name="Llm">模型运行时。</param>
    /// <param name="Requests">派发那一刻记下的请求。</param>
    /// <param name="Parent">调度失败那一趟的代理。</param>
    private sealed record Stack(
        Context Ctx,
        SessionStore Store,
        SessionProjectionRegistry Projections,
        SystemPrompt Prompt,
        LlmRuntime Llm,
        List<GenerateOptions> Requests,
        ReactLoopAgent Parent);

    /// <summary>
    /// prepare 抛错把回合收成 <c>UNKNOWN</c> 的耐久失败，助手声明的两个调用
    /// 只有第一条真的开始过，且一条结果都不落盘（上游 <c>stored.at(-1)</c> 那格）。
    /// </summary>
    [Fact]
    public async Task ALiveSchedulerFailureEndsTheTurnWithTheVerbatimUnknownError()
    {
        var stack = await StartAsync();
        await RunFailedTurnAsync(stack);

        var log = stack.Parent.Session.SnapshotEvents().ToList();
        var ending = Assert.Single(log.OfType<TurnEndEvent>());
        var failure = Assert.IsType<ErrorTurnEnd>(ending.Reason).Error;
        Assert.Equal(FailureText, failure.Message);
        Assert.Equal(LlmErrorCodes.Unknown, failure.Code);

        // 正对照：模型确实声明了两个调用，只有第一条落过 tool/call。
        var assistant = Assert.Single(log.OfType<AssistantMessageEvent>());
        Assert.Equal(
            [Started.Value, Pending.Value],
            assistant.Message.Content.OfType<ToolCallBlock>().Select(call => call.Id.Value).ToList());
        var calls = log.OfType<ToolCallEvent>().ToList();
        Assert.Single(calls);
        Assert.Equal(Started.Value, calls[0].CallId.Value);
        Assert.Empty(log.OfType<ToolResultEvent>());
        Assert.Single(stack.Requests);
        Assert.Equal(AgentStatus.Idle, stack.Parent.Status);
    }

    /// <summary>
    /// 切在失败的 <c>turn/end</c> 之前 fork，合成结果的两个码与模型顺序逐位对齐
    /// （上游 <c>stored.filter(...).map(...).toEqual([[...],[...]])</c> 那格）。
    /// </summary>
    [Fact]
    public void AForkBeforeTheFailedTurnEndSynthesizesBothPendingResults()
    {
        var stack = StartWithFailedLog(out var log);
        var boundary = CutBeforeFailedEnd(log);
        var seed = SessionForkSeed.Build(log, boundary);

        Assert.Equal(
            log.Take((int)boundary.Value + 1).Select(entry => entry.Type),
            seed.Take((int)boundary.Value + 1).Select(entry => entry.Type));

        var closers = seed.Skip((int)boundary.Value + 1).ToList();
        var results = closers.OfType<ToolResultEvent>().ToList();
        Assert.Equal(2, results.Count);
        Assert.Equal<IEnumerable<string>>(
            [$"{Started.Value}|{SessionRecoveryCodes.ToolOutcomeUnknown}",
             $"{Pending.Value}|{SessionRecoveryCodes.ToolNotStarted}"],
            results.Select(entry => $"{entry.Message.ToolCallId.Value}|{entry.Error?.Code}"));
        Assert.Contains(closers, entry => entry is TurnEndEvent { Reason: ForkedTurnEnd });
        Assert.Single(stack.Requests);
    }

    /// <summary>
    /// fork 出来的活代理接着那份历史跑下一趟：请求里的六项逐位、重开日志前缀逐位一致、
    /// 末条是 <c>turn 2 / completed</c>（上游后半段三格）。
    /// </summary>
    [Fact]
    public async Task TheForkedRequestContinuesTheFailedHistoryAndClosesTurnTwo()
    {
        var stack = StartWithFailedLog(out var log);
        var seed = SessionForkSeed.Build(log, CutBeforeFailedEnd(log));
        var child = Replay(stack, seed);

        child.Followup(Message("continue"));
        await WaitBoundedAsync(child.WhenIdleAsync());

        Assert.Equal(2, stack.Requests.Count);
        Assert.Equal<IEnumerable<string>>(
            ["user:try tools", "call:started", "call:pending", "result:started",
             "result:pending", "user:continue"],
            History(stack.Requests[1]));

        var reopened = child.Session.SnapshotEvents().ToList();
        Assert.Equal(
            seed.Select(entry => entry.Type),
            reopened.Take(seed.Count).Select(entry => entry.Type));
        Assert.Equal(2, reopened.OfType<ToolResultEvent>().Count());
        var last = Assert.IsType<TurnEndEvent>(reopened[^1]);
        Assert.Equal(2, last.Turn);
        Assert.IsType<CompletedTurnEnd>(last.Reason);
        Assert.Equal(AgentStatus.Idle, child.Status);
    }

    // ── 夹具 ────────────────────────────────────────────────────────────────

    /// <summary>装一整套驱动服务，并把调度器的 prepare 换成一次性抛错的替身。</summary>
    /// <returns>装好的一套。</returns>
    private static async Task<Stack> StartAsync()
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
        // ⚠️ 直接在 root ctx 上构造（不走 Plugin）：`tools:scheduler` 于是与 root
        // 同一个 fiber，`SetService` 才能覆盖。插件作用域提供的版本会被跨 fiber 拒绝
        // （首跑实测 `cannot set property "tools:scheduler" in multiple fibers`）。
        var tools = new ToolRuntime(ctx, new ToolRuntimeConfig());
        _ = tools.Register(DefineTool.Create(new DefineToolOptions
        {
            Name = "probe",
            Description = "probe",
            Parameters = new Dictionary<string, object?>(StringComparer.Ordinal),
            Output = new ToolOutputSpec(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" },
                (_, value) => [new TextBlock(value as string ?? string.Empty)]),
            Execute = (_, _) => Task.FromResult<object?>("unexpected execution"),
        }), ctx);

        // 上游 `first.tools[TOOL_RUNTIME_SCHEDULER].prepare = () => { throw … }` 的等价物：
        // 把同一格的服务值换成只在第 1 步抛的假接缝（C364「替换点封死 ⇒ 用替身」同款）。
        // ⚠️ 不能改用 `tools/pre-execute` 闸门抛：`ToolRuntime.PrepareExecutionAsync`
        // 会把那种异常折成 FinalResult，回合反而 completed（首跑实测）。
        ctx.SetService(ToolRuntime.SchedulerServiceName, new FailingPrepareSeam());

        var requests = new List<GenerateOptions>();
        var llm = new LlmRuntime(ctx);
        _ = llm.RegisterAdapter(["mock"], new ScriptedAdapter());
        _ = ctx.On(LlmRuntime.StreamEvent, args =>
        {
            requests.Add((GenerateOptions)args[0]!);
            return ((Func<object?>)args[^1]!)();
        });

        var session = store.Create(ctx, Sid("failed-tool-history"));
        var agent = new ReactLoopAgent(
            ctx,
            session.Id,
            new AgentOptions { Provider = "mock", Model = "mock" },
            session,
            projections,
            new AgentLoopConfig(),
            llm,
            prompt);
        return new Stack(ctx, store, projections, prompt, llm, requests, agent);
    }

    /// <summary>跑完调度失败那一趟。</summary>
    /// <param name="stack">那一套。</param>
    /// <returns>可等待的任务。</returns>
    private static async Task RunFailedTurnAsync(Stack stack)
    {
        stack.Parent.Followup(Message("try tools"));
        await WaitBoundedAsync(stack.Parent.WhenIdleAsync()).ConfigureAwait(false);
    }

    /// <summary>装好并跑完失败回合，交出日志（同步入口给纯 seed 判据用）。</summary>
    /// <param name="log">失败回合的完整日志。</param>
    /// <returns>装好的一套。</returns>
    private static Stack StartWithFailedLog(out List<SessionEvent> log)
    {
        var stack = StartAsync().GetAwaiter().GetResult();
        RunFailedTurnAsync(stack).GetAwaiter().GetResult();
        log = stack.Parent.Session.SnapshotEvents().ToList();
        return stack;
    }

    /// <summary>切在**第一个**闭合边界之前（§292 的 <c>(StepEnd,0)</c> 切口档）。</summary>
    /// <remarks>
    /// ⚠️ 不能按「最后一个」切：调度失败之后 <c>step/end</c> 仍会落盘，而
    /// <c>ToolCallRecovery.Observe</c> 在 <c>StepEndEvent</c>／<c>TurnEndEvent</c> 上
    /// 会 <c>_pendingCalls.Clear()</c> ⇒ 前缀里只要带了 <c>step/end</c>，
    /// 一条补偿结果都补不出来（探针实测）。
    /// </remarks>
    /// <param name="log">完整日志。</param>
    /// <returns>切点序号。</returns>
    private static SessionSeq CutBeforeFailedEnd(List<SessionEvent> log)
    {
        for (var index = 0; index < log.Count; index++)
        {
            if (log[index] is StepEndEvent or TurnEndEvent)
            {
                return new SessionSeq(log[index - 1].Seq.Value);
            }
        }

        return new SessionSeq(log[^1].Seq.Value);
    }

    /// <summary>从 fork seed 起第二个活代理。</summary>
    /// <param name="stack">那一套。</param>
    /// <param name="seed">fork seed。</param>
    /// <returns>重放出来的代理。</returns>
    private static ReactLoopAgent Replay(Stack stack, IReadOnlyList<SessionEvent> seed)
    {
        var child = stack.Store.Create(
            stack.Ctx,
            Sid("failed-tool-history-fork"),
            new CreateSessionOptions { Seed = seed });
        return new ReactLoopAgent(
            stack.Ctx,
            child.Id,
            new AgentOptions { Provider = "mock", Model = "mock" },
            child,
            stack.Projections,
            new AgentLoopConfig(),
            stack.Llm,
            stack.Prompt);
    }

    /// <summary>有界等待：超时就红，别把「挂住」当成「慢」。</summary>
    /// <param name="pending">要等的任务。</param>
    /// <returns>可等待的任务。</returns>
    private static async Task WaitBoundedAsync(Task pending)
    {
        var won = await Task.WhenAny(pending, Task.Delay(TimeSpan.FromSeconds(20)))
            .ConfigureAwait(false);
        if (won != pending)
        {
            throw new TimeoutException("the agent never returned to idle");
        }

        await pending.ConfigureAwait(false);
    }

    /// <summary>把一整趟请求压成上游那六项历史序列。</summary>
    /// <param name="request">请求。</param>
    /// <returns>扁平序列。</returns>
    private static List<string> History(GenerateOptions request) =>
        request.Messages.SelectMany(message => message switch
        {
            ToolResultMessage tool => new[] { $"result:{tool.ToolCallId.Value}" },
            _ => message.Content.SelectMany(block => block switch
            {
                ToolCallBlock call => new[] { $"call:{call.Id.Value}" },
                TextBlock text when message.Role == "user" => new[] { $"user:{text.Text}" },
                _ => [],
            }).ToArray(),
        }).ToList();

    /// <summary>只在 prepare 抛的调度接缝替身。</summary>
    private sealed class FailingPrepareSeam : IToolSchedulerSeam
    {
        /// <inheritdoc />
        public ToolExecutionMode ExecutionMode(ToolExecutionInput input) =>
            ToolExecutionMode.Parallel;

        /// <inheritdoc />
        public ValueTask<ToolSchedulerStep> PrepareAsync(ToolExecutionInput input) =>
            throw new InvalidOperationException(FailureText);

        /// <inheritdoc />
        public ValueTask<ToolSchedulerStep> DispatchAsync(ToolRunContext run) =>
            throw new InvalidOperationException("unreachable: prepare failed");

        /// <inheritdoc />
        public ToolExecutionResult Finish(ToolRunContext run, ToolExecutionResult result) => result;

        /// <inheritdoc />
        public ValueTask<ToolExecutionResult> FinalizeAsync(
            ToolRunContext run,
            ToolExecutionResult result) => new(result);
    }

    /// <summary>上游 <c>MockAdapter([两工具调用, textResponse('continued after failure')])</c> 的等价物。</summary>
    private sealed class ScriptedAdapter : LlmAdapter
    {
        private int _calls;

        /// <inheritdoc />
        public override IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options) =>
            Interlocked.Increment(ref _calls) == 1 ? TwoCalls() : Text();

        /// <summary>两个工具调用块 ＋ <c>tool-calls</c> 结束原因。</summary>
        /// <returns>异步流。</returns>
        private static IAsyncEnumerable<StreamChunk> TwoCalls() =>
            Yield(
                new BlockStartChunk(0, "tool-call"),
                new ToolCallDeltaChunk(0, Started, "probe", "{}"),
                new BlockEndChunk(0, new ToolCallBlock(Started, "probe", "{}")),
                new BlockStartChunk(1, "tool-call"),
                new ToolCallDeltaChunk(1, Pending, "probe", "{}"),
                new BlockEndChunk(1, new ToolCallBlock(Pending, "probe", "{}")),
                new FinishChunk(ToolCallsFinish.Instance));

        /// <summary>fork 之后那一趟的普通文本回复。</summary>
        /// <returns>异步流。</returns>
        private static IAsyncEnumerable<StreamChunk> Text() =>
            Yield(
                new BlockStartChunk(0, "text"),
                new TextDeltaChunk(0, "continued after failure"),
                new BlockEndChunk(0, new TextBlock("continued after failure")),
                new FinishChunk(StopFinish.Instance));

        /// <summary>把一批 chunk 交出去，不引入额外的调度点。</summary>
        /// <param name="chunks">这批 chunk。</param>
        /// <returns>异步流。</returns>
        private static async IAsyncEnumerable<StreamChunk> Yield(params StreamChunk[] chunks)
        {
            foreach (var chunk in chunks)
            {
                yield return chunk;
            }

            await Task.CompletedTask;
        }
    }
}
