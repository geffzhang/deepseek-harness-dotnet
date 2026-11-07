namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;

/// <summary>
/// 提交前否决落在三个边界上时，循环分别留下什么（上游
/// <c>packages/core/agent-loop/tests/contract-regressions.spec.ts</c> 的
/// <c>describe('turn and step boundary recovery')</c> <c>:914</c>／<c>:942</c>／<c>:971</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：按 §198 证伪 §263 的「C# 侧没有等价物」。</b> §263 起连续五片把
/// 这三条写成「<c>internal/dispatch</c> 只是诊断 Emit、不参与 append、不回滚，
/// pre-commit validation failure 在 C# 侧没有等价物」（roadmap <c>:28307</c>／
/// <c>:28479</c>／<c>:28504</c>／<c>:28680</c>／<c>:29084</c>）。逐格读生产接缝：
/// <c>Session.Commit</c> 的顺序是 <c>_surfaceManager.ValidateNext(evt)</c> →
/// <c>publication.ResolveEventCallbacks(evt)</c> → <c>_log.Add(evt)</c> →
/// <c>InvokeEventObservers</c>；而 <c>ResolveEventCallbacks</c> 走
/// <c>Dispatch("session/event", Emit, resolveArgs)</c>，<c>EventService.Dispatch</c>
/// 的第一件事就是 <c>Emit(null, "internal/dispatch", mode, name, args, ...)</c>，
/// <b><c>Emit</c> 逐个调用 callback 且没有 try/catch</b> ⇒ 诊断监听器抛错会原样穿出
/// <c>ResolveEventCallbacks</c>、在 <c>_log.Add</c> 之前离开 <c>Commit</c>。
/// <c>SessionStoreTests.Append_VetoesTheCandidateWhenInternalDispatchThrows</c>
/// 与 <c>Append_ResolvesTheEventDispatchBeforeCommit</c> 已把这个**原语**判过；
/// <c>test/</c> 里却没有任何一条判过「否决落在整循环的三个边界上时，
/// 边界事件、请求次数、<c>agent/error</c>、终局理由各是什么」。
/// <b>「原语判过 ≠ 整循环判过」</b>（§253／§262）。
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复，逐一点名：</b>
/// ① §257 <c>FailedTurnSettlementTests.WhenIdleResolvesForAWaiterWhoseAwaitedRunFails</c>
/// 用的是 <c>RegisterMessageProjection</c> 的 <c>ValidateNext</c> 闸门，判的是
/// <c>turn/start</c> 被拒后 <c>whenIdle</c> 收敛，**不挂 <c>internal/dispatch</c>、不判
/// inbox 保留、不判整份日志为空、不判否决钩子恰好命中一次**；
/// ② §263 <c>BoundaryObserverContainmentTests</c> 的三条是**提交之后**的
/// <c>session/event</c> 观察者抛错，事件已经落盘，本片三条是**提交之前**的否决；
/// ③ §265 <c>FailedPathBoundaryRecoveryTests</c> 的 pre-step 抛错／拆解是
/// <c>agent/pre-step</c> 通道，落的是 <c>AbortedTurnEnd</c>／no-step 平衡回合，
/// 本片三条落的是 <c>ErrorTurnEnd</c>；
/// ④ §259 <c>FinishErrorTurnEndTests</c> 是适配器交付的 <c>finish</c> 块自带结构化失败，
/// 与本片的「会话提交被拒」是两条不同的失败来源；
/// ⑤ §277 <c>RejectedStepQueuedWorkTests</c> 判的是前步否决之后相邻工作的分栏，
/// 一次 <c>internal/dispatch</c> 都没挂。
/// </para>
/// <para>
/// <b>形状差（均为夹具写法等价物，不新增差异号）：</b>
/// ① 上游 <c>ctx.on('internal/dispatch', (_mode, name, args) =&gt; ...)</c> ⇒ 本仓
/// <c>ctx.On("internal/dispatch", args =&gt; ...)</c>，<c>args[1]</c> 是事件名、
/// <c>args[2]</c> 是被分发的 <c>object?[]</c>（<c>[Session, SessionEvent]</c>）；
/// ② <c>waitForIdle</c> ⇒ <c>WhenIdleAsync()</c>（§254）＋有界等待；
/// <c>agent.status</c> ⇒ <c>AgentStatus.Idle</c>；
/// ③ <c>boundaryCounts</c> 的四个计数 ⇒ 直接读 <c>Session.SnapshotEvents()</c>
/// 里四条边界类型的有序列表；<c>errors: 1</c> ⇒ <c>Assert.IsType&lt;ErrorTurnEnd&gt;</c>
/// 先判类型再逐字段（§257 条件包住的断言教训）；
/// ④ <c>expect(errors).toEqual([...])</c> ⇒ <c>AgentErrorPayload.Error.Message</c>；
/// ⑤ 无插件装载层（<c>C264</c>）⇒ 直接 <c>new ReactLoopAgent(...)</c>；
/// <c>session/event</c> 观察者要显式 <c>store.Create(ctx, id)</c> 传 caller（§255）。
/// </para>
/// <para>
/// <b>⚠️ <c>:914</c> 的一处真形状差，改钉等价后果：</b> 上游判
/// <c>errors.map(e =&gt; e.message) === ['reject turn-start before commit']</c>，
/// 即 <c>agent/error</c> 恰好一条。本仓 <c>Session.Append(new TurnStartEvent(turn))</c>
/// 在 <c>TurnAsync</c> 的 <c>try</c> **之外**（<c>ReactLoopAgent.cs:406</c>），
/// 否决直接穿到 <c>KickAsync</c> 的 <c>catch (Exception)</c> 被收住 ⇒
/// <c>ThrowError</c> 不走、<c>agent/error</c> 不发。改钉等价后果：
/// **四条回合／步骤边界与 <c>user/message</c> 一条不留（<c>agent/inbox/spliced</c>
/// 是 <c>Followup</c> 自己落的，正好作正对照）、消息仍在 <c>NextTurn</c>、
/// 模型零请求、驱动器收敛 Idle**，
/// 并用「否决钩子恰好命中 <c>turn/start</c> 一次」作正对照
/// （不是「什么都没跑」的假绿）。<c>agent/error</c> 的正对照由 T2／T3 给出：
/// 同一个监听器在 <c>step/start</c>／<c>step/end</c> 否决时各恰好收到一条。
/// </para>
/// <para>
/// <b>⚠️ 判据补格（上游没断过的那一半）：</b>三条都补否决钩子命中次数与命中类型
/// （防「钩子没跑到」）、有界等待、<c>AssertIdle</c>；T1 补整份日志为空与
/// <c>NextTurn</c> 逐字；T2／T3 补 <c>LlmFailure.Code</c> 逐字、
/// <c>agent/error</c> 恰好一条、四条边界类型的有序轨迹。
/// </para>
/// </remarks>
public sealed class PreCommitBoundaryVetoTests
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

    private static async Task<DriverStack> StartDriverAsync(string reply = "ok")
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

        var session = store.Create(ctx, Sid("pre-commit-veto"));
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

    /// <summary>
    /// 上游 <c>ctx.on('internal/dispatch', ...)</c> 的 pre-commit veto 等价物。
    /// 只在 <c>session/event</c> 解析阶段、且候选事件类型匹配时抛；
    /// <paramref name="observed"/> 记录每一次命中，供外层断言作正对照。
    /// </summary>
    private static void InstallVeto(
        Context ctx,
        string eventType,
        string message,
        List<string> observed,
        bool onlyFirst = true)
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

            if (onlyFirst && call > 1)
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

    /// <summary>
    /// <c>:914</c>：<c>turn/start</c> 在提交前被拒 ⇒ 一份耐久回合状态都不留，
    /// 那条 prompt 仍在 <c>NextTurn</c>，模型零请求，驱动器仍收敛 Idle。
    /// </summary>
    [Fact]
    public async Task APreCommitTurnStartRejectionLeavesNoDurableTurnState()
    {
        var stack = await StartDriverAsync();
        var vetoed = new List<string>();
        var errors = Errors(stack.Ctx);

        InstallVeto(
            stack.Ctx,
            SessionEventTypes.TurnStart,
            "reject turn-start before commit",
            vetoed);

        stack.Agent.Followup(Message("rejected"));
        await WaitBoundedAsync(stack.Agent.WhenIdleAsync(), "turn-start-veto-idle");

        // 上游：零 turn/start、零 user/message、nextTurn 一条、零请求。
        Assert.Empty(Boundaries(stack));
        Assert.Empty(stack.Session.SnapshotEvents().OfType<UserMessageEvent>());
        Assert.Equal(["rejected"], NextTurnTexts(stack));
        Assert.Empty(stack.Adapter.Requests);
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);

        // 补格：否决钩子真的在 turn/start 上命中过恰好一次（不是「什么都没跑」）。
        // ⚠️ 别写「整份日志为空」：Followup 自己会先落一条 agent/inbox/spliced，
        // 上游 :914 只判 turn/start 与 user/message 两种类型缺席。
        // 那条 splice 正好是正对照：这条 prompt 真的进了驱动器、否决发生在它之后。
        Assert.Single(stack.Session.SnapshotEvents().OfType<AgentInboxSplicedEvent>());
        Assert.Equal([SessionEventTypes.TurnStart], vetoed);
        // 形状差：上游这里 agent/error 恰好一条；本仓 turn/start 在 try 外，
        // 失败由 KickAsync 收住 ⇒ 不发 agent/error（T2／T3 是同一监听器的正对照）。
        Assert.Empty(errors);
    }

    /// <summary>
    /// <c>:942</c>：<c>step/start</c> 在提交前被拒 ⇒ 不许凭空造出一步边界，
    /// 回合以该异常的 <c>UNKNOWN</c> 结构化失败收口，模型一次都没被调用。
    /// </summary>
    [Fact]
    public async Task APreCommitStepStartFailureDoesNotInventAStepBoundary()
    {
        var stack = await StartDriverAsync("never reached");
        var vetoed = new List<string>();
        var errors = Errors(stack.Ctx);

        InstallVeto(
            stack.Ctx,
            SessionEventTypes.StepStart,
            "reject step-start before commit",
            vetoed);

        stack.Agent.Followup(Message("go"));
        await WaitBoundedAsync(stack.Agent.WhenIdleAsync(), "step-start-veto-idle");

        // 上游：零请求、turnStart 1 / turnEnd 1 / stepStart 0 / stepEnd 0 / errors 1。
        Assert.Empty(stack.Adapter.Requests);
        Assert.Equal([SessionEventTypes.TurnStart, SessionEventTypes.TurnEnd], Boundaries(stack));
        var failure = Assert.IsType<ErrorTurnEnd>(
            Assert.Single(stack.Session.SnapshotEvents().OfType<TurnEndEvent>()).Reason).Error;
        Assert.Equal("reject step-start before commit", failure.Message);
        Assert.Equal(LlmErrorCodes.Unknown, failure.Code);

        // 补格：agent/error 恰好一条、否决钩子恰好命中一次、终局 Idle。
        Assert.Equal(["reject step-start before commit"], errors);
        Assert.Equal([SessionEventTypes.StepStart], vetoed);
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>
    /// <c>:971</c>：<c>step/end</c> 在提交前被拒 ⇒ 那一步在耐久日志里保持敞开，
    /// 回合仍以该异常收口，模型请求恰好一趟、<c>agent/error</c> 恰好一条。
    /// </summary>
    [Fact]
    public async Task AStepEndValidationFailureEndsTheTurnWithThatError()
    {
        var stack = await StartDriverAsync("completed before close validation");
        var vetoed = new List<string>();
        var errors = Errors(stack.Ctx);

        InstallVeto(
            stack.Ctx,
            SessionEventTypes.StepEnd,
            "reject first step-end",
            vetoed);

        stack.Agent.Followup(Message("go"));
        await WaitBoundedAsync(stack.Agent.WhenIdleAsync(), "step-end-veto-idle");

        // 上游：一趟请求、errors 恰好一条、turnStart 1 / turnEnd 1 / stepStart 1 / stepEnd 0。
        Assert.Single(stack.Adapter.Requests);
        Assert.Equal(["reject first step-end"], errors);
        Assert.Equal(
            [SessionEventTypes.TurnStart, SessionEventTypes.StepStart, SessionEventTypes.TurnEnd],
            Boundaries(stack));
        var failure = Assert.IsType<ErrorTurnEnd>(
            Assert.Single(stack.Session.SnapshotEvents().OfType<TurnEndEvent>()).Reason).Error;
        Assert.Equal("reject first step-end", failure.Message);
        Assert.Equal(LlmErrorCodes.Unknown, failure.Code);

        // 补格：被拒的 step/end 不重试、否决钩子恰好命中一次、终局 Idle。
        Assert.Equal([SessionEventTypes.StepEnd], vetoed);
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
