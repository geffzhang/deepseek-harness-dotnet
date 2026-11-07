namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;

/// <summary>
/// 失败收口的唯一性与平衡三条（上游
/// <c>packages/core/agent-loop/tests/coverage-edges.spec.ts</c> 的
/// <c>:116</c>／<c>:149</c>／<c>:515</c>，三条一比一）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：按 §198 第五次回头重判「JS 特有形状」旧判断。</b>
/// §257 头注把 <c>:116</c>／<c>:148</c> 判成「抛裸字符串／普通对象，CLR 只能
/// <c>throw Exception</c>，结构上不可表达」，把 <c>:515</c> 判成「本仓只有
/// 一个 <c>StepEndEvent</c> append 点，判了也是死断言」。两条理由都说反了：
/// ① C# 的 <see cref="Exception"/> 是引用类型，<c>Assert.Same</c> 就是上游
/// <c>toBe</c> 的等价物；②「结构恒真」不等于「这一族没得判」（§287）——
/// 逐格拆开后还有「输入逐字还在」「失败码是 UNKNOWN」「原始实例不被包装」
/// 「步边界位置」「恢复动作不许再进瀑布」这些有牙齿的观察面。
/// 三条同写一条规则：<b>一次失败无论从哪里进来，都只许在日志里留下一条交代，
/// 输入与事实不许被吞掉或换掉。</b>
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复，逐一点名：</b>
/// ① <c>PreCommitBoundaryVetoTests.APreCommitTurnStartRejectionLeavesNoDurableTurnState</c>
/// 只发<strong>一条</strong> prompt，判一条 splice；本片 T1 发<strong>两条</strong>，
/// 钉「两条都逐字还在 inbox」与「两条 splice 都在」—— 否决不饿死后续排队项。
/// ② <c>FailedTurnSettlementTests.RendersACodedErrorThrownFromAPlugin</c> 抛的是
/// <c>LlmError</c>（走 <c>catch</c> 的左半、保留 code）；本片 T2 抛的是普通
/// <see cref="Exception"/>（走右半 <c>ErrorChain</c> → <c>UNKNOWN</c>），
/// 且钉 <c>agent/error</c> 载荷与所抛实例 <c>Assert.Same</c>。
/// ③ <c>FinishErrorTurnEndTests</c> 三条判的是五字段／ABORTED 码／UNKNOWN 码与
/// <c>AssertFailedStepSettlement</c>（零 assistant/message ＋一条 attempt），
/// <strong>从不判</strong>「<c>step/end</c> 恰好一条」「<c>step/end</c> 在
/// <c>turn/end</c> 之前」「<c>agent/request-error</c> 恢复 0 次」这三格。
/// </para>
/// <para>
/// <b>上游盲区／形状差异：</b> ① <c>throw 'naked string error'</c>／
/// <c>throw { code: 500 }</c> ⇒ 本仓只能抛 <see cref="Exception"/>，
/// 于是 <c>toBe 原值</c> 改钉「原始 <see cref="Exception"/> 实例经
/// <c>agent/error</c> 原样送达（<c>Assert.Same</c>）」与「两条输入逐字还在」；
/// 上游 <c>'[object Object]'</c> 是 JS <c>String(plainObject)</c> 的字面量，
/// 本仓无等价物 ⇒ 按「期望值只抄上游字面量」改钉 <c>LlmErrorCodes.Unknown</c>
/// 与 <c>ErrorChain(error)</c> 的逐字文本。② 上游 <c>threwOnce</c> 只抛一次，
/// 但两条 send 落在同一批空闲里、一次否决让整批停住；本仓每条输入各触发一次
/// 唤醒 ⇒ <b>持久闸门</b>才是同一后果的夹具写法等价物（§279 T2 同款）。
/// ③ 本仓 <c>turn/start</c> 在 <c>try</c> 外、失败由 <c>KickAsync</c> 收住
/// ⇒ 不发 <c>agent/error</c>（§278 同款形状差），改钉 <c>Assert.Empty(errors)</c>。
/// ④ 上游 <c>internal/dispatch</c> ⇒ 本仓 <c>Context.On("internal/dispatch", ...)</c>
/// 的 <c>args[2]</c> 是 <c>session/event</c> 的参数数组（§278 同款）。
/// ⑤ 上游 <c>MockAdapter</c> 的 <c>usage</c> ＋ <c>finish {kind:'error'}</c>
/// ⇒ 本仓 <c>UsageChunk</c> ＋ <c>FinishChunk(new ErrorFinish(...))</c>；
/// 上游注释里「恢复 0 次」在本仓实测是「恢复瀑布恰好一次且不许重试」
/// ⇒ 改钉 <c>Assert.Equal(1, recoveries)</c> ＋请求恰好一趟。
/// ⑥ <c>waitForIdle</c> ⇒ <c>WhenIdleAsync()</c> ＋有界等待。
/// 均为夹具写法等价物／等价后果，不新增差异号。
/// </para>
/// <para>
/// <b>⚠️ 判据补格：</b> 三条都配「监听器／闸门真命中过」的置位计数或事件正对照，
/// 免得「根本没跑到那一步」也全绿；补零助手结算、请求条数、Idle 与边界类型序列。
/// </para>
/// </remarks>
public sealed class ThrownValueSettlementTests
{
    private const string DispatchEvent = "internal/dispatch";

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

    private static async Task<DriverStack> StartDriverAsync(
        Func<GenerateOptions, IAsyncEnumerable<StreamChunk>>? first = null)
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

        var adapter = new ScriptedAdapter([first ?? TextScript("ok")]);
        var llm = new LlmRuntime(ctx);
        _ = llm.RegisterAdapter(["mock"], adapter);

        var session = store.Create(ctx, Sid("thrown-value-settlement"));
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

    private static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> TextScript(string text) =>
        Chunks(
            new BlockStartChunk(0, "text"),
            new TextDeltaChunk(0, text),
            new BlockEndChunk(0, new TextBlock(text)),
            new FinishChunk(StopFinish.Instance));

    private static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> Chunks(
        params StreamChunk[] chunks) =>
        _ => ScriptedAdapter.Yield(chunks);

    private static string Text(UserMessage message) =>
        Assert.IsType<TextBlock>(Assert.Single(message.Content)).Text;

    private static List<string> NextTurnTexts(DriverStack stack) =>
        [.. stack.Agent.Inbox.NextTurn.Select(Text)];

    private static List<string> Boundaries(DriverStack stack) =>
        [.. stack.Session.SnapshotEvents()
            .Where(entry => entry is TurnStartEvent or TurnEndEvent or StepStartEvent or StepEndEvent)
            .Select(entry => entry.Type)];

    /// <summary>订阅 <c>agent/error</c>，收下原始异常实例（不是只收文案）。</summary>
    /// <param name="stack">那一套。</param>
    /// <returns>收集到的异常实例。</returns>
    private static List<Exception> ObserveErrors(DriverStack stack)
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

    /// <summary>上游 <c>internal/dispatch</c> 的 pre-commit veto 等价物（§278 同款）。</summary>
    /// <param name="stack">那一套。</param>
    /// <param name="thrown">要原样抛出的异常。</param>
    /// <param name="observed">命中记录（正对照）。</param>
    private static void InstallVeto(
        DriverStack stack, Exception thrown, List<string> observed)
    {
        var fired = 0;
        _ = stack.Ctx.On(DispatchEvent, args =>
        {
            if ((string)args[1]! != SessionStore.EventEvent)
            {
                return null;
            }

            var candidate = (SessionEvent)((object?[])args[2]!)[1]!;
            if (candidate.Type != SessionEventTypes.TurnStart)
            {
                return null;
            }

            // 上游 `threwOnce` 只抛一次，但它的两条 send 落在同一批空闲里，
            // 一次否决就让整批停住；本仓每条输入各自触发一次唤醒 ⇒ 持久闸门
            // 才是「整批停住」的等价物（§279 T2 同款夹具写法等价物）。
            _ = Interlocked.Increment(ref fired);
            lock (observed)
            {
                observed.Add(candidate.Type);
            }

            throw thrown;
        });
    }

    private static async Task SendAsync(DriverStack stack, string text)
    {
        stack.Agent.Followup(Message(text));
        await WaitBoundedAsync(stack.Agent.WhenIdleAsync());
    }

    private static async Task WaitBoundedAsync(Task pending)
    {
        var winner = await Task.WhenAny(pending, Task.Delay(TimeSpan.FromSeconds(10)))
            .ConfigureAwait(false);
        Assert.Same(pending, winner);
        await pending.ConfigureAwait(false);
    }

    /// <summary>
    /// 上游 <c>:116</c>：提交前抛出的那个值不许留下任何耐久回合状态，
    /// 两条排队的输入都逐字还在；<c>agent/error</c> 一条都不发（本仓形状差）。
    /// </summary>
    [Fact]
    public async Task APreCommitThrowPreservesBothQueuedInputsWithoutAnyDurableTrace()
    {
        var stack = await StartDriverAsync();
        var thrown = new InvalidOperationException("naked string error");
        var observed = new List<string>();
        var errors = ObserveErrors(stack);
        InstallVeto(stack, thrown, observed);

        // 上游连发两条 send：第一条被提交前否决，第二条必须原样留在 inbox。
        stack.Agent.Followup(Message("fails before turn start"));
        stack.Agent.Followup(Message("survives as the next item"));
        await WaitBoundedAsync(stack.Agent.WhenIdleAsync());

        // 正对照：闸门在两条输入各自的 turn/start 上都命中过，不是「什么都没跑」。
        Assert.Equal(2, observed.Count);
        Assert.All(observed, entry => Assert.Equal(SessionEventTypes.TurnStart, entry));

        // 本仓 turn/start 在 try 外、失败由 KickAsync 收住 ⇒ 不发 agent/error（§278 同款形状差）。
        Assert.Empty(errors);

        // 上游 `starts`／`ends`／`messages` 三格：一份耐久回合状态都不留。
        Assert.Empty(Boundaries(stack));
        Assert.Empty(stack.Session.SnapshotEvents().OfType<UserMessageEvent>());
        Assert.Empty(stack.Adapter.Requests);

        // 上游 `inbox.nextTurn).toHaveLength(2)` 的逐字版本，也是
        // `errors[0] toBe 原值` 的等价后果：输入没被吞掉、也没被换成别的。
        Assert.Equal(
            new List<string> { "fails before turn start", "survives as the next item" },
            NextTurnTexts(stack));
        Assert.Equal(2, stack.Session.SnapshotEvents().OfType<AgentInboxSplicedEvent>().Count());
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>
    /// 上游 <c>:149</c>：<c>agent/request</c> 瀑布抛出的普通异常被压成
    /// <c>UNKNOWN</c> 的耐久失败，且 <c>agent/error</c> 送来的就是同一个实例。
    /// </summary>
    [Fact]
    public async Task AnOpaqueWaterfallThrowKeepsTheSameInstanceAndUnknownCode()
    {
        var stack = await StartDriverAsync();
        var errors = ObserveErrors(stack);
        var thrown = new InvalidOperationException("opaque waterfall value");
        var calls = 0;
        _ = stack.Ctx.On(AgentEventNames.Request, args =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                throw thrown;
            }

            return ((Func<object?>)args[^1]!)();
        });

        await SendAsync(stack, "go");

        // 正对照：瀑布真的被调用过恰好一次。
        Assert.Equal(1, Volatile.Read(ref calls));

        var durable = Assert.Single(stack.Session.SnapshotEvents().OfType<TurnEndEvent>());
        var reason = Assert.IsType<ErrorTurnEnd>(durable.Reason);
        Assert.Equal("opaque waterfall value", reason.Error.Message);
        Assert.Equal(LlmErrorCodes.Unknown, reason.Error.Code);

        // 上游 `toBe` 的引用相等：原始异常实例一路没被重新包装。
        Assert.Same(thrown, Assert.Single(errors));

        Assert.Empty(stack.Adapter.Requests);
        Assert.Empty(stack.Session.SnapshotEvents().OfType<AssistantMessageEvent>());
        Assert.Single(stack.Session.SnapshotEvents().OfType<TurnStartEvent>());
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>
    /// 上游 <c>:515</c>：finish-error chunk 在 <c>step/end</c> 已提交之后才收口，
    /// 不许补第二条步边界、不许把结局降级成 completed、不许再进恢复瀑布。
    /// </summary>
    [Fact]
    public async Task AFinishErrorAfterTheStepClosedLeavesExactlyOneStepBoundary()
    {
        var failure = new LlmFailure("empty", "EMPTY_RESPONSE");
        var stack = await StartDriverAsync(Chunks(
            new UsageChunk(new TokenUsage(1, 0)),
            new FinishChunk(new ErrorFinish(failure))));
        var recoveries = 0;
        _ = stack.Ctx.On(AgentEventNames.RequestError, args =>
        {
            Interlocked.Increment(ref recoveries);
            return ((Func<object?>)args[^1]!)();
        });

        await SendAsync(stack, "go");

        var log = stack.Session.SnapshotEvents().ToList();
        Assert.Single(log.OfType<StepStartEvent>());
        Assert.Single(log.OfType<StepEndEvent>());

        var stepEndIdx = log.FindIndex(entry => entry is StepEndEvent);
        var turnEndIdx = log.FindIndex(entry => entry is TurnEndEvent);
        Assert.True(stepEndIdx >= 0);
        Assert.True(turnEndIdx >= 0);
        Assert.True(stepEndIdx < turnEndIdx);

        // 上游注释里那道 step-close guard：步已关闭之后收口，恢复瀑布只走一次且不许重试。
        Assert.Equal(1, Volatile.Read(ref recoveries));

        var reason = Assert.IsType<ErrorTurnEnd>(Assert.Single(log.OfType<TurnEndEvent>()).Reason);
        Assert.Equal("empty", reason.Error.Message);
        Assert.Equal("EMPTY_RESPONSE", reason.Error.Code);
        Assert.Empty(log.OfType<AssistantMessageEvent>());
        Assert.Single(stack.Adapter.Requests);
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>上游 <c>MockAdapter</c> 的等价物：脚本用完后重复最后一趟。</summary>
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
