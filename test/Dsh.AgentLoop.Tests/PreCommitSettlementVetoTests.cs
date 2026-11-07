namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;

/// <summary>
/// 提交前否决落在耐久结算／持久步关闭／回合关闭三处时的收容
/// （上游 <c>packages/core/agent-loop/tests/coverage-edges.spec.ts</c> 的
/// <c>:300</c>／<c>:350</c>／<c>:404</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：按 §198 证伪 §258 的「这一支到此为止」。</b> §258 把
/// `coverage-edges.spec.ts` 余 9 条全判成结构性挡住／既有同族，其中这三条的理由
/// 与 §263 判 `:914`／`:942`／`:971` 用的是**同一条**：
/// 「`internal/dispatch` 只是诊断 Emit、不参与 append、不回滚」。
/// §278 已按 `Session.Commit` → `ResolveEventCallbacks` → `EventService.Emit`
/// 不吞错证伪它，并铺好 `ctx.On("internal/dispatch", ...)` 夹具。本片沿用那套闸门，
/// 把否决移到 **§278 没碰过的三处**：`assistant/message`（耐久结算）、
/// **持久**的 `step/end`、`turn/end`（回合关闭）。
/// 三条分属三个 `describe`，但同写一条规则：**提交前拒绝不是适配器边界失败，
/// 也不许把状态机卡在 running、不许重试、不许凭空造出被拒的那条事件**。
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复，逐一点名：</b>
/// ① §278 `PreCommitBoundaryVetoTests` 的三条否决落在
/// `turn/start`／`step/start`／**只拒第一次**的 `step/end`，
/// 主判据是「四条边界轨迹 + `agent/error` 恰好一条」；本片 T2 用**持久**闸门，
/// 主判据是 `agent/status` 轨迹且钉「持久钩子在本仓只被命中一次」
/// （上游 catch 里还有第二次 close attempt、本仓只有一个 `StepEndEvent` 落盘点），
/// T1／T3 则是两个**新边界**（`assistant/message`／`turn/end`），
/// §278 一次都没挂过。
/// ② `StepStreamingTests.DoesNotOfferMiddlewareFailuresToRequestRecovery` 用
/// `agent/request` 瀑布抛 `LlmError` 判 `recoveries == 0` 且**零请求**，
/// 与本片 T1 的「模型已交付一趟完整文本、`assistant/message` 结算被拒」是
/// 两条不同的失败来源；`PreservesTheStreamFailureWhenItsDurableSettlementIsRejected`
/// 用 `RegisterMessageProjection` 拒 `assistant/attempt` 并判
/// `AggregateException` 两内异常，也不挂 `internal/dispatch`、不判 recovery。
/// ③ §277 `RejectedStepQueuedWorkTests` 判的是前步否决之后的相邻工作分栏；
/// §263／§264 判的是**提交之后**的观察者抛错。
/// <b>「结算被拒判过 ≠ 提交前否决落在结算点且不被递给恢复判过」</b>。
/// </para>
/// <para>
/// <b>形状差（均为夹具写法等价物／等价后果，不新增差异号）：</b>
/// ① 上游 `ctx.on('internal/dispatch', ...)` ⇒ 本仓 `ctx.On(...)`，
/// `args[1]` 是事件名、`args[2]` 是 `[Session, SessionEvent]`（§278 同款）；
/// `agent.status` 字符串 ⇒ 封闭枚举逐值映射回 `'running'`／`'idle'`
/// （**期望值仍逐字抄**）；`waitForIdle` ⇒ `WhenIdleAsync()`＋有界等待；
/// 无插件装载层（`C264`）⇒ 直接 `new ReactLoopAgent(...)`。
/// ② ⚠️ `:350` 上游「两次 step-close 都被拒」在本仓塌成**一次**：本仓
/// `Session.Append(new StepEndEvent(...))` 只有 `TurnAsync` 内层 `finally`
/// 一个落盘点（`:473`），没有上游 catch 里那次补关。改钉等价后果：
/// 持久闸门仍只被命中一次、被拒的 `step/end` 零条、回合以 error 收口、
/// 状态机照常发布终态 Idle。
/// ③ ⚠️ `:404` 上游 `errors` 含 `'reject turn end'`（`agent/error` 一条）。
/// 本仓 `turn/end` 落盘在 `TurnAsync` 的**外层 `finally`**（`:520`），
/// 否决穿出 `finally` 后被 `KickAsync` 的 `catch` 收住 ⇒ `ThrowError` 不走、
/// `agent/error` 不发。改钉等价后果：`turn/end` 零条（不重试）、
/// `step/end` 恰好一条、模型请求恰好一趟、状态轨迹 `['running','idle']`、
/// 终局 Idle；`agent/error` 那条**否定断言**的正对照由 T2 给出
/// （同一监听器在 `step/end` 否决时恰好收到一条）。
/// </para>
/// <para>
/// <b>⚠️ 判据补格（上游没断过的那一半）：</b>三条都补否决钩子的命中次数与命中类型
/// （监听器内部的 `expect` 是死断言、且「裸夹具也绿」要靠它证伪）、
/// 有界等待 `Task.WhenAny` 判赢家、终局 Idle、模型请求条数；
/// T1 补 `assistant/message` 零条与 `ErrorTurnEnd` 先判类型；
/// T2 补被拒的 `step/end` 零条、`agent/error` 恰好一条、`ErrorTurnEnd`；
/// T3 补 `turn/end` 零条（＝没有重试）与 `step/end` 恰好一条。
/// </para>
/// </remarks>
public sealed class PreCommitSettlementVetoTests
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

    private static async Task<DriverStack> StartDriverAsync(string reply)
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

        var adapter = new ScriptedAdapter([TextScript(reply)]);
        var llm = new LlmRuntime(ctx);
        _ = llm.RegisterAdapter(["mock"], adapter);

        var session = store.Create(ctx, Sid("pre-commit-settlement-veto"));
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

    private static string StatusText(AgentStatus status) => status switch
    {
        AgentStatus.Running => "running",
        AgentStatus.Idle => "idle",
        _ => throw new InvalidOperationException("unknown agent status"),
    };

    private static List<string> Statuses(Context ctx)
    {
        var statuses = new List<string>();
        _ = ctx.On(AgentEventNames.Status, args =>
        {
            statuses.Add(StatusText(((AgentStatusPayload)args[0]!).Status));
            return null;
        });
        return statuses;
    }

    private static List<string> Errors(Context ctx)
    {
        var errors = new List<string>();
        _ = ctx.On(AgentEventNames.Error, args =>
        {
            errors.Add(((AgentErrorPayload)args[0]!).Error.Message);
            return null;
        });
        return errors;
    }

    /// <summary>§278 的提交前否决闸门；<paramref name="persistent"/> 为真时每次命中都拒。</summary>
    /// <param name="ctx">上下文。</param>
    /// <param name="eventType">要否决的会话事件类型。</param>
    /// <param name="message">否决的异常文案（逐字抄上游）。</param>
    /// <param name="observed">命中记录，供外层断言作正对照。</param>
    /// <param name="persistent">是否持久否决。</param>
    private static void InstallVeto(
        Context ctx,
        string eventType,
        string message,
        List<string> observed,
        bool persistent = false)
    {
        var fired = 0;
        _ = ctx.On(DispatchEvent, args =>
        {
            if ((string)args[1]! != SessionStore.EventEvent)
            {
                return null;
            }

            var candidate = (SessionEvent)((object?[])args[2]!)[1]!;
            if (candidate.Type != eventType)
            {
                return null;
            }

            var call = Interlocked.Increment(ref fired);
            lock (observed)
            {
                observed.Add(candidate.Type);
            }

            if (!persistent && call > 1)
            {
                return null;
            }

            throw new InvalidOperationException(message);
        });
    }

    private static async Task WaitBoundedAsync(Task pending, string what)
    {
        var winner = await Task.WhenAny(pending, Task.Delay(TimeSpan.FromSeconds(10)))
            .ConfigureAwait(false);
        Assert.True(ReferenceEquals(pending, winner), $"[{what}] 有界等待超时");
        await pending.ConfigureAwait(false);
    }

    private static List<string> Boundaries(DriverStack stack) =>
        [.. stack.Session.SnapshotEvents()
            .Where(entry => entry is TurnStartEvent or TurnEndEvent or StepStartEvent or StepEndEvent)
            .Select(entry => entry.Type)];

    /// <summary>
    /// <c>:300</c>：`assistant/message` 的耐久结算在提交前被拒 ⇒ 不递给
    /// `agent/request-error` 恢复，回合仍以 error 收口，模型恰好被调过一趟。
    /// </summary>
    [Fact]
    public async Task APreCommitSettlementVetoIsNotOfferedToRequestRecovery()
    {
        var stack = await StartDriverAsync("will be vetoed");
        var vetoed = new List<string>();
        var recoveries = 0;
        _ = stack.Ctx.On(AgentEventNames.RequestError, _ =>
        {
            Interlocked.Increment(ref recoveries);
            return RequestErrorAction.NoRetry;
        });

        InstallVeto(
            stack.Ctx,
            SessionEventTypes.AssistantMessage,
            "reject the first chunk",
            vetoed);

        stack.Agent.Followup(Message("go"));
        await WaitBoundedAsync(stack.Agent.WhenIdleAsync(), "settlement-veto-idle");

        // 上游：recoveries 为 0、最后一个 turn/end 的 reason.kind === 'error'。
        Assert.Equal(0, Volatile.Read(ref recoveries));
        Assert.IsType<ErrorTurnEnd>(
            Assert.Single(stack.Session.SnapshotEvents().OfType<TurnEndEvent>()).Reason);

        // 补格：否决真的发生在 assistant/message 上、模型真跑过一趟、
        // 被拒的那条事件没落盘、终局 Idle。
        Assert.Equal([SessionEventTypes.AssistantMessage], vetoed);
        Assert.Single(stack.Adapter.Requests);
        Assert.Empty(stack.Session.SnapshotEvents().OfType<AssistantMessageEvent>());
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>
    /// <c>:350</c>：**持久**拒绝 `step/end` ⇒ 状态机不许卡在 running，
    /// 仍发布 `['running','idle']`；本仓只有一个步关闭落盘点，持久闸门只命中一次。
    /// </summary>
    [Fact]
    public async Task APersistentStepCloseVetoStillPublishesTheTerminalStatus()
    {
        var stack = await StartDriverAsync("will not close");
        var vetoed = new List<string>();
        var statuses = Statuses(stack.Ctx);
        var errors = Errors(stack.Ctx);

        InstallVeto(
            stack.Ctx,
            SessionEventTypes.StepEnd,
            "step close permanently rejected",
            vetoed,
            persistent: true);

        stack.Agent.Followup(Message("go"));
        await WaitBoundedAsync(stack.Agent.WhenIdleAsync(), "persistent-step-close-idle");

        // 上游：agent.status === 'idle'、statuses 恰好 ['running','idle']。
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
        Assert.Equal(["running", "idle"], statuses);

        // 补格：持久闸门真的命中过、且在本仓只命中一次（上游两次 close attempt 的形状差）、
        // 被拒的 step/end 零条、回合以 error 收口、agent/error 恰好一条、模型跑过一趟。
        Assert.Equal([SessionEventTypes.StepEnd], vetoed);
        Assert.Empty(stack.Session.SnapshotEvents().OfType<StepEndEvent>());
        Assert.IsType<ErrorTurnEnd>(
            Assert.Single(stack.Session.SnapshotEvents().OfType<TurnEndEvent>()).Reason);
        Assert.Equal(["step close permanently rejected"], errors);
        Assert.Single(stack.Adapter.Requests);
    }

    /// <summary>
    /// <c>:404</c>：`turn/end` 在提交前被拒 ⇒ 失败被收容、不重试，
    /// 请求恰好一趟，机器仍到 Idle；本仓不发 `agent/error`（T2 是正对照）。
    /// </summary>
    [Fact]
    public async Task ARejectedTurnEndAppendIsContainedWithoutRetry()
    {
        var stack = await StartDriverAsync("ok");
        var vetoed = new List<string>();
        var statuses = Statuses(stack.Ctx);
        var errors = Errors(stack.Ctx);

        InstallVeto(
            stack.Ctx,
            SessionEventTypes.TurnEnd,
            "reject turn end",
            vetoed);

        stack.Agent.Followup(Message("go"));
        await WaitBoundedAsync(stack.Agent.WhenIdleAsync(), "turn-end-veto-idle");

        // 上游：agent.status === 'idle'、adapter.requests 恰好一趟。
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
        Assert.Single(stack.Adapter.Requests);

        // 形状差：上游 errors 含 'reject turn end'；本仓 turn/end 在外层 finally，
        // 失败被 KickAsync 收住 ⇒ 不发 agent/error（T2 是同一监听器的正对照）。
        Assert.Empty(errors);
        // 补格：被拒的 turn/end 零条（＝没有重试）、step/end 恰好一条、
        // 否决钩子恰好命中一次、状态轨迹只有一段、终局 Idle。
        Assert.Empty(stack.Session.SnapshotEvents().OfType<TurnEndEvent>());
        Assert.Single(stack.Session.SnapshotEvents().OfType<StepEndEvent>());
        Assert.Equal([SessionEventTypes.TurnEnd], vetoed);
        Assert.Equal(["running", "idle"], statuses);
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
