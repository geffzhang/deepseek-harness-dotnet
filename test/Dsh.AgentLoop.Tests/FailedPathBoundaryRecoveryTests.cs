namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;

/// <summary>
/// 错误与拆解路径上的回合边界收口三个独立观察面
/// （上游 <c>packages/core/agent-loop/tests/contract-regressions.spec.ts</c> 的
/// <c>:1010</c>／<c>:1072</c>／<c>:1176</c>，三条一比一）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：§264 余账里 `turn and step boundary recovery` 一族剩下的真空区。</b>
/// 该 <c>describe</c> 共 <b>11</b> 条：<c>:884</c>／<c>:1104</c>／<c>:1210</c> 已由 §263 落成
/// post-commit containment 三观察点；<c>:914</c>／<c>:942</c>／<c>:971</c> 结构性挡住
/// （本仓 <c>Session.Commit</c> 先 <c>_log.Add</c> 再 post-commit 观察者，
/// <c>internal/dispatch</c> 只是诊断 Emit、不参与 append、不回滚）；<c>:1137</c> 与 §255
/// 的 step/end 观察点同族。剩下 <c>:1010</c>／<c>:1043</c>／<c>:1072</c>／<c>:1176</c> 四条里，
/// <b><c>:1043</c> 本片判为既有同族</b>：<c>TurnBoundaryDecisionsTests.
/// ADisposalDuringStreamingProducesTheDisposedTurnReason</c>（§258，上游
/// <c>coverage-edges.spec.ts:202</c>）已用同一套 <c>HangingAdapter</c> ＋
/// <c>fiber.DisposeAsync()</c> 夹具判过 <c>aborted/disposed</c> reason、
/// <c>session/event</c> 里 <c>turn/end</c> 恰好一条与状态 Idle，只剩两格，凑不成有牙齿的一族。
/// 取其余三条 —— <b>监听器抛错／拆解不许改写回合边界</b>，但分别挂在三个不同接缝上：
/// <c>agent/error</c> 的 <c>Emit</c> 通道（<c>:1010</c>）、<c>agent/pre-step</c> 瀑布内部
/// （<c>:1072</c>）、<c>step/end</c> 的 post-commit 观察者（<c>:1176</c>）。
/// 与 §263 的「成功路径 ＋ 三个成功边界事件」互补：本片是<b>错误／拆解路径</b>。
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复，逐一点名：</b>
/// ① §263 <c>BoundaryObserverContainmentTests</c> 三条全在<b>成功路径</b>、全挂
/// <c>SessionStore.EventEvent</c>（step/start／turn/start／turn/end），判边界计数与
/// 「不发 <c>agent/error</c>」；本片 T1 挂的是 <b><c>agent/error</c> 自己</b>
/// （<c>AgentEvents.Emit</c> 的逐监听器 containment，另一条通道），T3 是
/// <b>error finalization 中</b>的 <c>step/end</c> 且要求 <c>agent/error</c> <b>恰好一条</b>，
/// T2 根本不挂 <c>session/event</c>。
/// ② §255 <c>TurnBoundaryFailsafeTests.ContainsAStepEndObserverFailureWithoutChangingContinuation</c>
/// 是 <b>step/end ＋ 成功续跑</b>，判两次请求与 <c>CompletedTurnEnd</c>；
/// <c>RecordsNormalizedModelErrorsOnTheTurnBoundary</c> 是<b>脚本耗尽</b>的普通异常、
/// 一个监听器都不抛；<c>DisposingTheLoopFiberMidTurnStopsTheLoop</c> 判注册表与状态，
/// 不判 <c>turn/start</c>＋<c>turn/end</c> 序列、不判 <c>step/start</c> 缺席、不判
/// <c>agent/error</c> 零条。
/// ③ §259 <c>FinishErrorTurnEndTests</c> 三条判 <c>finish</c> 块的结构化失败穿过五道，
/// <b>没有任何抛错监听器</b>，也不跑第二回合。
/// ④ <c>ReactLoopAgentTests.ADisposalNeverLatchesAWake</c> 直接
/// <c>Cancel(new DisposedAgentCancel())</c> 判「不闩 wake」，不进 <c>agent/pre-step</c> 瀑布、
/// 不判 no-step 边界、不判 <c>agent/error</c> 零条。
/// ⑤ 全目录搜 <c>boom error-listener</c>／<c>boom pre-step during disposal</c>／
/// <c>boom step/end listener</c> <b>零命中</b>。
/// <b>「同一个 containment 规则」按观察面数判重，不按规则数</b>（§263／§264）。
/// </para>
/// <para>
/// <b>上游盲区／形状差，逐格写明：</b>
/// ① 无插件装载层（<c>C264</c>）⇒ 直接 <c>new ReactLoopAgent(...)</c>；
/// <c>harness(adapter)</c>／<c>waitForIdle</c> ⇒ <c>StartDriverAsync</c>／
/// <c>WhenIdleAsync()</c>（§254）；显式 <c>store.Create(ctx, id)</c> 传 caller（§255）。
/// ② <c>:1072</c> 的 <c>void fiber.dispose()</c> ⇒ 本仓
/// <c>Cancel(new DisposedAgentCancel())</c>：<b>fiber 拆解注入到代理上的直接后果就是这个
/// 取消原因</b>（§258 头注已证），而本片不判注册表／生命周期，只判回合边界
/// ⇒ 夹具写法等价物，<b>不新增差异号</b>。
/// ③ 上游 <c>{ type:'finish', reason:{ kind:'error', failure:{ message:'provider 500',
/// code:'SERVER' } } }</c> ⇒ <c>new FinishChunk(new ErrorFinish(new LlmFailure("provider 500",
/// "SERVER")))</c>（§259 同款）；<c>toEqual</c> 的两键 ⇒ 本仓 <c>LlmFailure</c> 六格，
/// 另四格补 <c>null</c>。
/// ④ <c>toMatchObject</c> 是部分匹配 ⇒ 逐字段全等；
/// <c>e.filter(...).map(x =&gt; x.type)</c> ⇒ <c>List&lt;string&gt;</c> 逐位比；
/// <c>toHaveLength</c> ⇒ <c>Assert.Single</c>／<c>Assert.Empty</c>。
/// ⑤ ⚠️ <c>:1176</c> 末行 <c>expect(e.filter(...).length).toBeGreaterThanOrEqual(1)</c>
/// 里的 <c>e</c> 是<b>第二回合之前</b>取的旧快照 ⇒ 那是一句恒真的死断言；按「只抄字面量」
/// 保留数值，同时补「第二回合真跑完」的等价后果（<c>turn/end</c> 两条、坐标递增、
/// 第二条 <c>CompletedTurnEnd</c>），不新增差异号。
/// ⑥ <c>errorEmits</c> ⇒ <c>WatchErrors</c> 收 <c>AgentErrorPayload.Error</c>。
/// </para>
/// <para>
/// <b>⚠️ 判据补格（上游没断过的那一半）：</b> 三条都补
/// 「抛错监听器恰好抛过 1 次」置位（监听器压根没被调用也全绿，§255 同款死断言）、
/// 请求次数、状态 Idle；T1／T3 另补 <c>agent/error</c> 载荷恰好一条且是
/// <c>LlmError</c>（<b>被吞掉 ≠ 没发过</b>）、<c>assistant/attempt</c> 恰好一条且
/// 坐标 <c>(1, 1)</c>、第二回合的坐标与 <c>CompletedTurnEnd</c>；
/// T2 另补 <b>模型零请求</b>（no-step 的直接后果，上游只判没有 <c>step/start</c>）。
/// <b>断言写在动作的后果上；否定断言配正对照。</b>
/// </para>
/// </remarks>
public sealed class FailedPathBoundaryRecoveryTests
{
    private static SessionId Sid(string value) => new(value);

    private static UserMessage Message(string text) =>
        Messages.CreateUserMessage([new TextBlock(text)]);

    /// <summary>装好的驱动器与它那一套服务。</summary>
    /// <param name="Ctx">上下文。</param>
    /// <param name="Agent">驱动器。</param>
    /// <param name="Session">它驱动的会话。</param>
    /// <param name="Adapter">脚本化适配器。</param>
    private sealed record DriverStack(
        Context Ctx,
        ReactLoopAgent Agent,
        Session Session,
        ScriptedAdapter Adapter);

    /// <summary>装一整套驱动服务（与 §255／§263 同形）。</summary>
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

    /// <summary>唤醒一次，并等它收敛。</summary>
    /// <param name="stack">那一套。</param>
    /// <param name="text">这一趟说的话。</param>
    private static async Task SendAsync(DriverStack stack, string text)
    {
        stack.Agent.Followup(Message(text));
        await stack.Agent.WhenIdleAsync();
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

    /// <summary>上游 <c>[{ type:'finish', reason:{ kind:'error', failure:{...} } }]</c> 的等价物。</summary>
    /// <returns>适配器脚本的一趟。</returns>
    private static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> ErrorScript() =>
        Chunks(new FinishChunk(new ErrorFinish(new LlmFailure("provider 500", "SERVER"))));

    /// <summary>给定一批 chunk，逐字照上游 <c>MockAdapter</c> 的流式脚本。</summary>
    /// <param name="chunks">这一趟要交付的 chunk。</param>
    /// <returns>适配器脚本的一趟。</returns>
    private static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> Chunks(
        params StreamChunk[] chunks) =>
        _ => ScriptedAdapter.Yield(chunks);

    /// <summary>挂一个 <c>agent/error</c> 收集器。</summary>
    /// <param name="stack">那一套。</param>
    /// <returns>收集到的失败。</returns>
    private static List<Exception> WatchErrors(DriverStack stack)
    {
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
        return errors;
    }

    /// <summary>上游两键 <c>failure</c> 的等价后果：六格逐字段全等，另四格必须为空。</summary>
    /// <param name="failure">待判的失败。</param>
    private static void AssertProviderFailure(LlmFailure failure)
    {
        Assert.Equal("provider 500", failure.Message);
        Assert.Equal("SERVER", failure.Code);
        Assert.Null(failure.Status);
        Assert.Null(failure.ProviderRetryAfterMs);
        Assert.Null(failure.RequestId);
        Assert.Null(failure.OffloadImages);
    }

    /// <summary>
    /// 上游 <c>:1010</c>：<c>agent/error</c> 监听器抛错不许中断错误定稿，
    /// 第一回合边界平衡、<c>turn/end</c> 是 <c>error</c>，第二回合照常跑完。
    /// </summary>
    [Fact]
    public async Task AThrowingAgentErrorListenerDoesNotUnbalanceTheFailedTurn()
    {
        var stack = await StartDriverAsync(ErrorScript(), TextScript("turn 2 ok"));
        var errors = WatchErrors(stack);

        var threw = 0;
        _ = stack.Ctx.On(AgentEventNames.Error, args =>
        {
            if (Interlocked.Exchange(ref threw, 1) == 0)
            {
                throw new InvalidOperationException("boom error-listener");
            }

            return null;
        });

        await SendAsync(stack, "go");

        // 正对照：那个监听器真的被调用过、真的抛了。
        Assert.Equal(1, Volatile.Read(ref threw));
        var first = stack.Session.SnapshotEvents().ToList();

        // 上游 boundaryCounts 的四格（c.stepStart === c.stepEnd 也是等式，不是常数）。
        Assert.Single(first.OfType<TurnStartEvent>());
        Assert.Single(first.OfType<TurnEndEvent>());
        Assert.Equal(first.OfType<StepStartEvent>().Count(), first.OfType<StepEndEvent>().Count());

        // 上游 lastTurnEnd.reason toMatchObject({ kind:'error', error:{ message, code } })。
        var end = Assert.Single(first.OfType<TurnEndEvent>());
        var failed = Assert.IsType<ErrorTurnEnd>(end.Reason);
        Assert.Equal("error", failed.Kind);
        AssertProviderFailure(failed.Error);

        // 补格：错误定稿真的发过 agent/error，且它是结构化的 LlmError；
        // 「监听器抛错被吞掉」不等于「事件没发过」。
        var emitted = Assert.IsType<LlmError>(Assert.Single(errors));
        AssertProviderFailure(emitted.Failure);
        Assert.Equal(failed.Error, emitted.Failure);

        // 补格：失败结算走过、模型只被叫了一次、状态收敛。
        Assert.Single(first, entry => entry.Type == SessionEventTypes.AssistantAttempt);
        Assert.Single(stack.Adapter.Requests);
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);

        // 上游「loop survives: a second turn runs to completion」。
        await SendAsync(stack, "again");
        Assert.Equal(2, stack.Adapter.Requests.Count);
        var all = stack.Session.SnapshotEvents().ToList();
        Assert.Equal(new List<long> { 1, 2 }, all.OfType<TurnStartEvent>().Select(entry => entry.Turn).ToList());
        Assert.Equal(new List<long> { 1, 2 }, all.OfType<TurnEndEvent>().Select(entry => entry.Turn).ToList());
        Assert.Equal(all.OfType<StepStartEvent>().Count(), all.OfType<StepEndEvent>().Count());

        // 补格：第二回合不是空跑 —— 它是 completed，且助手文本真的落盘。
        Assert.IsType<CompletedTurnEnd>(all.OfType<TurnEndEvent>().Last().Reason);
        Assert.Single(all, entry => entry.Type == SessionEventTypes.AssistantMessage);
        Assert.Single(errors);
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>
    /// 上游 <c>:1072</c>：<c>agent/pre-step</c> 里抛错并拆解，收成一个平衡的
    /// no-step 回合，<c>turn/end</c> 是 <c>aborted/disposed</c>，不发 <c>agent/error</c>。
    /// </summary>
    [Fact]
    public async Task APreStepThrowDuringDisposalClosesABalancedNoStepTurn()
    {
        var stack = await StartDriverAsync(TextScript("never reached"));
        var errors = WatchErrors(stack);

        var threw = 0;
        _ = stack.Ctx.On(AgentEventNames.PreStep, args =>
        {
            if (Interlocked.Exchange(ref threw, 1) == 0)
            {
                // 上游 `void fiber.dispose()` 的直接后果（§258 头注）：拆解把
                // DisposedAgentCancel 注入代理。本片只判回合边界，故为等价物。
                stack.Agent.Cancel(new DisposedAgentCancel());
                throw new InvalidOperationException("boom pre-step during disposal");
            }

            return ((Func<object?>)args[^1]!)();
        });

        await SendAsync(stack, "go");

        // 正对照：瀑布真的走到监听器、它真的抛了。
        Assert.Equal(1, Volatile.Read(ref threw));
        var log = stack.Session.SnapshotEvents().ToList();

        // 上游 `e.filter(turn/start | turn/end).map(x => x.type)` 的 toEqual。
        Assert.Equal(
            new List<string> { SessionEventTypes.TurnStart, SessionEventTypes.TurnEnd },
            log.Where(entry => entry is TurnStartEvent or TurnEndEvent)
                .Select(entry => entry.Type)
                .ToList());

        // 上游 `expect(e.some(x => x.type === 'step/start')).toBe(false)`。
        Assert.Empty(log.OfType<StepStartEvent>());

        // 上游 `turn/end.data.reason` 的 toEqual ⇒ record 相等。
        var end = Assert.Single(log.OfType<TurnEndEvent>());
        Assert.Equal(new AbortedTurnEnd(new DisposedAgentCancel()), end.Reason);

        // 上游 `expect(errorEmits).toHaveLength(0)`：信号已中止 ⇒ 走 abort 分支，
        // 不把这次抛错当成一次失败通知。
        Assert.Empty(errors);

        // 补格：no-step 的直接后果是模型一次都没被调用；回合真的收敛。
        Assert.Empty(stack.Adapter.Requests);
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>
    /// 上游 <c>:1176</c>：<c>step/end</c> 观察者抛错不许中断 error finalization，
    /// <c>step/end</c> 与 <c>turn/end</c> 都在日志里、末条是 <c>turn/end</c>，
    /// <c>agent/error</c> 恰好一条 <c>LlmError</c>，循环仍然能跑下一回合。
    /// </summary>
    [Fact]
    public async Task AThrowingStepEndObserverCannotInterruptErrorFinalization()
    {
        var stack = await StartDriverAsync(ErrorScript(), TextScript("turn 2 ok"));
        var errors = WatchErrors(stack);

        var threw = 0;
        _ = stack.Ctx.On(SessionStore.EventEvent, args =>
        {
            if (args[1] is StepEndEvent && Interlocked.Exchange(ref threw, 1) == 0)
            {
                throw new InvalidOperationException("boom step/end listener");
            }

            return null;
        });

        await SendAsync(stack, "go");

        // 正对照：那个观察者真的被调用过、真的抛了。
        Assert.Equal(1, Volatile.Read(ref threw));
        var first = stack.Session.SnapshotEvents().ToList();

        // 上游三条：`step/end` 在、`turn/end` 在、末条是 `turn/end`。
        Assert.Single(first.OfType<StepEndEvent>());
        Assert.Single(first.OfType<TurnEndEvent>());
        Assert.Equal(SessionEventTypes.TurnEnd, first[^1].Type);

        // 上游 errors 恰好一条、是 LlmError、failure 的 toEqual。
        var emitted = Assert.IsType<LlmError>(Assert.Single(errors));
        AssertProviderFailure(emitted.Failure);

        // 补格：错误定稿的耐久 turn/end 也是 error，且与 agent/error 同一个失败。
        var failed = Assert.IsType<ErrorTurnEnd>(Assert.Single(first.OfType<TurnEndEvent>()).Reason);
        AssertProviderFailure(failed.Error);
        Assert.Equal(failed.Error, emitted.Failure);
        Assert.Single(stack.Adapter.Requests);
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);

        // 上游 `send(agent, 'again'); await idle` 之后的旧快照断言是恒真的；
        // 补它的等价后果：第二回合真的跑完且是 completed。
        await SendAsync(stack, "again");
        Assert.Equal(2, stack.Adapter.Requests.Count);
        var all = stack.Session.SnapshotEvents().ToList();
        Assert.Equal(new List<long> { 1, 2 }, all.OfType<TurnStartEvent>().Select(entry => entry.Turn).ToList());
        Assert.Equal(new List<long> { 1, 2 }, all.OfType<TurnEndEvent>().Select(entry => entry.Turn).ToList());
        Assert.IsType<CompletedTurnEnd>(all.OfType<TurnEndEvent>().Last().Reason);
        Assert.Single(all, entry => entry.Type == SessionEventTypes.AssistantMessage);
        Assert.Single(errors);
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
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
}
