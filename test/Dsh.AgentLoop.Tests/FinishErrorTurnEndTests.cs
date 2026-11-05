namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;

/// <summary>
/// 流终态 <c>finish</c> 块自带失败时，回合必须以 <c>error</c> 收口的三条
/// （上游 <c>packages/core/agent-loop/tests/contract-regressions.spec.ts</c>
/// 的 <c>:768</c>／<c>:807</c>／<c>:825</c>，三条一比一）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：按 §198 盘点全部上游 spec 换族。</b> §258 之后三条主线全部封口
/// （<c>resume.spec.ts</c> 余 3 条结构性、<c>loop.spec.ts</c> 余 4 条 A 组微任务时序、
/// <c>coverage-edges.spec.ts</c> 余 9 条结构性／同族）。按 §198「读 spec 夹具、别按包名/行数猜」
/// 把上游 <b>68</b> 个 <c>*.spec.ts</c>／<b>1,317</b> 条判据逐文件量过一遍，取
/// <c>contract-regressions.spec.ts</c>（<b>40</b> 条，分 15 个 <c>describe</c>）里
/// <c>describe('a finish-error stream chunk ends the turn as error, not completed')</c>
/// 的 <b>3 条</b>：它们同属一族 —— <b>适配器交付的终态 <c>finish</c> 块本身带着结构化失败，
/// 循环不能把它当成一次正常完成</b>。夹具 <c>harness(adapter)</c> ＋ <c>send</c> ＋
/// <c>waitForIdle</c> 与 §255 起的 <c>StartDriverAsync</c> 完全同形；生产接缝集中在
/// <c>src/Dsh.AgentLoop/ReactLoopAgent.cs</c> 的 <c>FinishFailureOf</c> →
/// <c>SettleAttempt</c> → <c>RequestErrorAsync</c> → <c>throw new LlmError(...)</c> →
/// <c>StepAsync</c> 的 <c>catch</c>（<c>ErrorTurnEnd</c> ＋ <c>ThrowError</c>）→
/// <c>finally</c> 的 <c>turn/end</c> append。
/// </para>
/// <para>
/// <b>⚠️ 本仓测试注释里 <c>contract-regressions</c> 零引用，不等于这 40 条一条没落</b>
/// （§253／§256 的教训）：<c>:440</c> 已在 <c>RequestReconstructionTests</c> 第 11 条落成
/// <c>AnAgentWithoutProviderOrModelFailsWithAClearError</c>，头注只写行号不写 spec 名。
/// 逐 <c>describe</c> 量过之后，<b>本片这一族确实没落</b>。
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复，逐一点名：</b>
/// ① §255 <c>TurnBoundaryFailsafeTests.RecordsNormalizedModelErrorsOnTheTurnBoundary</c>
/// 是<b>适配器脚本耗尽</b>（普通 <c>InvalidOperationException</c> →
/// <c>AdapterFailures.Normalize</c> → <c>UNKNOWN</c>），走 <c>StepAsync</c> <c>catch</c> 的
/// <b>右半</b>；② §257 <c>FailedTurnSettlementTests.RendersACodedErrorThrownFromAPlugin</c>
/// 是<b>插件在 <c>agent/request</c> 瀑布里抛 <c>LlmError</c></b>，模型一次都没被调用；
/// ③ §257 <c>ACompletedRecoveryWithoutAnActionLeavesTheFailedTurnTerminal</c> 是
/// <b>恢复监听器不给动作</b>，两键 <c>LlmFailure</c>；
/// ④ <c>StepStreamingTests.SettlesTheFailedAttemptBeforeRetryingWithANewDenseAttempt</c>
/// 虽也喂 <c>FinishChunk(new ErrorFinish(...))</c>，但挂了 <c>RequestErrorAction.Retry</c>，
/// 判的是<b>重试成功</b>后的帧序列；<c>DoesNotFinalizeTheFailedStreamWhenCancelledDuringRecovery</c>
/// 是<b>取消赢过重试</b>；两者都不判「不重试时以 error 收口」。
/// <b>上游没断过的那一半正是这里</b>：<c>finish</c> 块自带的 <b>五格</b>结构化失败
/// （<c>status</c>／<c>providerRetryAfterMs</c>／<c>requestId</c>）要逐格穿过
/// <c>FinishFailureOf</c> → <c>LlmError</c> → <c>agent/error</c> →
/// live <c>session/event</c> → 耐久 <c>turn/end</c> 五道，
/// 且 <c>AbortedFinish</c> 也要归 <c>ErrorTurnEnd</c> 而不是 <c>AbortedTurnEnd</c>。
/// </para>
/// <para>
/// <b>上游盲区／形状差异，逐格写明：</b>
/// ① 三条上游都只判 <c>reasons</c>（<c>session/event</c> 观察者），<c>:807</c>／<c>:825</c>
/// 连耐久 <c>turn/end</c> 都没判 ⇒ 本片三条都补耐久一条、<c>agent/error</c> 载荷、
/// 请求恰好一次、状态 Idle；② <c>:768</c> 把
/// <c>expect({ turn, step }).toEqual({ turn: 1, step: 1 })</c> 写在
/// <b><c>agent/error</c> 监听器内部</b> —— 监听器没被调用时整条不执行、全绿（§255 同款死断言），
/// 本片无条件先判载荷恰好一条再逐字段对坐标；③ 三条都判
/// <c>assistant/message</c> 缺席，但「什么都不结算」也全绿 ⇒ 补
/// <c>assistant/attempt</c> 恰好一条且坐标是 <c>(1, 1)</c>（<c>SettleAttempt</c> 的直接后果）；
/// ④ 上游 <c>toEqual</c> 只列两键或五键 ⇒ 本仓 <c>LlmFailure</c> 六格逐字段判，
/// 第六格 <c>OffloadImages</c> 钉 <c>null</c>；⑤ <c>toMatchObject</c> 是部分匹配 ⇒
/// 本片逐字段全等（更严，等价物）；⑥ 上游 <c>:825</c> 注释写 "code key omitted"，
/// <b>字面量里却写了 <c>code: 'UNKNOWN'</c></b> ⇒ 按纪律只抄字面量
/// （<c>LlmFailure.Code</c> 是必填，本仓也构造不出「缺省 code」），不新增差异号；
/// ⑦ 上游 <c>ProviderRequestId('finish-request-1')</c> 是 branded string ⇒ 本仓
/// <c>new ProviderRequestId("finish-request-1")</c> 值对象；<c>2_000</c> 是 number ⇒
/// <c>double</c>；⑧ 上游 <c>harness(adapter)</c> 的插件装载层（<c>C264</c>）⇒
/// 与 §237 起惯例一样直接 <c>new ReactLoopAgent(...)</c>；<c>waitForIdle</c> 订阅 idle 边
/// ⇒ 本仓 <c>WhenIdleAsync()</c>（§254）；<c>session/event</c> ⇒
/// <c>SessionStore.EventEvent</c> ＋ 显式 <c>store.Create(ctx, id)</c> 传 caller（§255）。
/// </para>
/// </remarks>
public sealed class FinishErrorTurnEndTests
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

    /// <summary>装一整套驱动服务（与 §257／§258 同形）。</summary>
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

    /// <summary>日志里所有事件的类型（按落盘顺序）。</summary>
    /// <param name="session">会话。</param>
    /// <returns>类型序列。</returns>
    private static List<string> Types(Session session) =>
        session.SnapshotEvents().Select(entry => entry.Type).ToList();

    /// <summary>给定一批 chunk，逐字照上游 <c>MockAdapter</c> 的流式脚本。</summary>
    /// <param name="chunks">这一趟要交付的 chunk。</param>
    /// <returns>适配器脚本的一趟。</returns>
    private static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> Chunks(
        params StreamChunk[] chunks) =>
        _ => ScriptedAdapter.Yield(chunks);

    /// <summary>订阅 <c>agent/error</c>，只收这个代理的那一条。</summary>
    /// <param name="stack">那一套。</param>
    /// <param name="payloads">收集到的载荷。</param>
    private static void ObserveErrors(DriverStack stack, List<AgentErrorPayload> payloads) =>
        _ = stack.Ctx.On(AgentEventNames.Error, args =>
        {
            var payload = (AgentErrorPayload)args![0]!;
            if (payload.Agent == stack.Agent)
            {
                lock (payloads)
                {
                    payloads.Add(payload);
                }
            }

            return null;
        });

    /// <summary>订阅 live <c>session/event</c>，收 <c>turn/end</c> 的 reason。</summary>
    /// <param name="stack">那一套。</param>
    /// <returns>按发布顺序收下的终局理由。</returns>
    private static List<TurnEndReason> ObserveReasons(DriverStack stack)
    {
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
        return reasons;
    }

    /// <summary>逐字判 <c>:768</c> 的五格 <c>toEqual(failure)</c>；本仓多出的第六格钉空。</summary>
    /// <param name="failure">任一道观察面上读到的失败。</param>
    private static void AssertFullFailure(LlmFailure failure)
    {
        Assert.Equal("provider 401", failure.Message);
        Assert.Equal("AUTH", failure.Code);
        Assert.NotNull(failure.Status);
        Assert.Equal(401, failure.Status.Value);
        Assert.NotNull(failure.ProviderRetryAfterMs);
        Assert.Equal(2_000d, failure.ProviderRetryAfterMs.Value);
        Assert.NotNull(failure.RequestId);
        Assert.Equal(new ProviderRequestId("finish-request-1"), failure.RequestId.Value);
        Assert.Null(failure.OffloadImages);
    }

    /// <summary>逐字判 <c>:807</c>／<c>:825</c> 的两键 <c>toEqual</c>；其余四格钉空。</summary>
    /// <param name="failure">任一道观察面上读到的失败。</param>
    /// <param name="message">上游字面量的消息。</param>
    /// <param name="code">上游字面量的码。</param>
    private static void AssertTwoKeyFailure(LlmFailure failure, string message, string code)
    {
        Assert.Equal(message, failure.Message);
        Assert.Equal(code, failure.Code);
        Assert.Null(failure.Status);
        Assert.Null(failure.ProviderRetryAfterMs);
        Assert.Null(failure.RequestId);
        Assert.Null(failure.OffloadImages);
    }

    /// <summary>三处观察面（live 终局／live 异常／耐久终局）必须是同一份失败。</summary>
    /// <param name="stack">那一套。</param>
    /// <param name="reasons">live <c>session/event</c> 收下的理由。</param>
    /// <param name="payloads">live <c>agent/error</c> 收下的载荷。</param>
    /// <param name="message">上游字面量的消息。</param>
    /// <param name="code">上游字面量的码。</param>
    private static void AssertSharedFailure(
        DriverStack stack,
        List<TurnEndReason> reasons,
        List<AgentErrorPayload> payloads,
        string message,
        string code)
    {
        var live = Assert.IsType<ErrorTurnEnd>(Assert.Single(reasons));
        AssertTwoKeyFailure(live.Error, message, code);

        var payload = Assert.Single(payloads);
        Assert.Equal(1L, payload.Turn);
        Assert.Equal(1L, payload.Step);
        var error = Assert.IsType<LlmError>(payload.Error);
        AssertTwoKeyFailure(error.Failure, message, code);
        Assert.Equal(live.Error, error.Failure);

        var durable = Assert.Single(stack.Session.SnapshotEvents().OfType<TurnEndEvent>());
        var reason = Assert.IsType<ErrorTurnEnd>(durable.Reason);
        AssertTwoKeyFailure(reason.Error, message, code);
        Assert.Equal(live.Error, reason.Error);
    }

    /// <summary>失败步不合成 <c>assistant/message</c>，但必须结算成一条 <c>assistant/attempt</c>。</summary>
    /// <param name="stack">那一套。</param>
    private static void AssertFailedStepSettlement(DriverStack stack)
    {
        Assert.DoesNotContain(SessionEventTypes.AssistantMessage, Types(stack.Session));
        var attempt = Assert.Single(stack.Session.SnapshotEvents().OfType<AssistantAttemptEvent>());
        Assert.Equal(1L, attempt.Turn);
        Assert.Equal(1L, attempt.Step);
    }

    /// <summary>
    /// 上游 <c>:768</c>：<c>finish { kind: 'error', failure }</c> 必须落成
    /// <c>{ kind: 'error', error: failure }</c> 的回合终局，并记一条 <c>agent/error</c>。
    /// </summary>
    /// <remarks>
    /// 上游六格：<c>reasons</c> 全等、<c>errors</c> 恰好一条、<c>instanceof LlmError</c>、
    /// <c>.failure</c> 全等、<c>turnEnd</c> 部分匹配、<c>assistant/message</c> 缺席。
    /// 本片无条件先判 <c>ErrorTurnEnd</c> 类型，补三处观察面同一个失败、请求恰好一次、
    /// <c>assistant/attempt</c> 一条且坐标 <c>(1, 1)</c>、状态 Idle。
    /// </remarks>
    [Fact]
    public async Task AFullFinishErrorReachesEveryObserverWithItsFiveFields()
    {
        var failure = new LlmFailure(
            "provider 401",
            "AUTH",
            Status: 401,
            ProviderRetryAfterMs: 2_000d,
            RequestId: new ProviderRequestId("finish-request-1"));
        var stack = await StartDriverAsync(Chunks(new FinishChunk(new ErrorFinish(failure))));
        var reasons = ObserveReasons(stack);
        var payloads = new List<AgentErrorPayload>();
        ObserveErrors(stack, payloads);

        await SendAsync(stack, "go");

        // 上游 `expect(reasons).toEqual([{ kind: 'error', error: failure }])`。
        var live = Assert.IsType<ErrorTurnEnd>(Assert.Single(reasons));
        AssertFullFailure(live.Error);

        // 上游 `errors` 恰好一条、`toBeInstanceOf(LlmError)`、`.failure` toEqual(failure)；
        // 坐标断言本写在监听器内部 ⇒ 无条件先判载荷存在再逐字段对。
        var payload = Assert.Single(payloads);
        Assert.Equal(1L, payload.Turn);
        Assert.Equal(1L, payload.Step);
        var error = Assert.IsType<LlmError>(payload.Error);
        AssertFullFailure(error.Failure);
        Assert.Equal(live.Error, error.Failure);
        Assert.Equal(failure, error.Failure);

        // 上游 `expect(turnEnd).toMatchObject({ data: { reason: { kind: 'error', error: failure } } })`。
        var durable = Assert.Single(stack.Session.SnapshotEvents().OfType<TurnEndEvent>());
        var reason = Assert.IsType<ErrorTurnEnd>(durable.Reason);
        AssertFullFailure(reason.Error);
        Assert.Equal(live.Error, reason.Error);
        Assert.Equal(failure, reason.Error);

        // 上游 `expect(events.some(event => event.type === 'assistant/message')).toBe(false)`。
        AssertFailedStepSettlement(stack);

        // 判据补格：模型真被调用过一次、回合真的收敛。
        Assert.Single(stack.Adapter.Requests);
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>
    /// 上游 <c>:807</c>：<c>finish { kind: 'aborted' }</c> 仍要以 <c>error</c> 收口，
    /// 码是 <c>ABORTED</c>，不合成助手消息。
    /// </summary>
    /// <remarks>
    /// <b>「finish 叫 aborted」不等于「回合终局叫 aborted」</b>：<c>FinishFailureOf</c> 把
    /// <c>AbortedFinish</c> 的事实交给 <c>LlmError</c>，<c>StepAsync</c> 的 <c>catch</c> 只产
    /// <c>ErrorTurnEnd</c>。若误走 <c>AbortedTurnEnd</c> 或把失败丢掉落成 <c>CompletedTurnEnd</c>，
    /// 这条都会红。补格同 T1：三处观察面、请求一次、失败结算、状态 Idle。
    /// </remarks>
    [Fact]
    public async Task AnAbortedFinishStillEndsTheTurnAsAnErrorCodedAborted()
    {
        var failure = new LlmFailure("model stream aborted", LlmErrorCodes.Aborted);
        var stack = await StartDriverAsync(Chunks(new FinishChunk(new AbortedFinish(failure))));
        var reasons = ObserveReasons(stack);
        var payloads = new List<AgentErrorPayload>();
        ObserveErrors(stack, payloads);

        await SendAsync(stack, "go");

        // 上游 `expect(reasons).toEqual([{ kind: 'error', error: { message: 'model stream aborted', code: 'ABORTED' } }])`。
        AssertSharedFailure(stack, reasons, payloads, "model stream aborted", "ABORTED");

        // 上游 `expect(snapshotEvents().some(event => event.type === 'assistant/message')).toBe(false)`。
        AssertFailedStepSettlement(stack);

        Assert.Single(stack.Adapter.Requests);
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>
    /// 上游 <c>:825</c>：<c>finish</c> 的失败没带码时终局码是 <c>UNKNOWN</c>。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 上游标题写 "code key omitted"，字面量却给了 <c>code: 'UNKNOWN'</c></b> ⇒
    /// 按纪律照抄字面量；本仓 <c>LlmFailure.Code</c> 是必填，也构造不出「缺省码」，
    /// 这一处只是上游注释与字面量不一致，<b>不是产品差异，不新增差异号</b>。
    /// 补格同 T2：三处观察面、请求一次、失败结算、状态 Idle —— 上游这条只判一个
    /// <c>reasons</c>，是最容易「裸夹具也绿」的一条。
    /// </remarks>
    [Fact]
    public async Task AFinishErrorWithoutACodeEndsTheTurnAsUnknown()
    {
        var failure = new LlmFailure("codeless failure", LlmErrorCodes.Unknown);
        var stack = await StartDriverAsync(Chunks(new FinishChunk(new ErrorFinish(failure))));
        var reasons = ObserveReasons(stack);
        var payloads = new List<AgentErrorPayload>();
        ObserveErrors(stack, payloads);

        await SendAsync(stack, "go");

        // 上游 `expect(reasons).toEqual([{ kind: 'error', error: { message: 'codeless failure', code: 'UNKNOWN' } }])`。
        AssertSharedFailure(stack, reasons, payloads, "codeless failure", "UNKNOWN");

        AssertFailedStepSettlement(stack);

        Assert.Single(stack.Adapter.Requests);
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

            await Task.CompletedTask.ConfigureAwait(false);
        }
    }
}
