namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;

/// <summary>
/// 前步决策被挂住期间塞进 inbox 的输入，在放行／否决之后去哪儿
/// （上游 <c>packages/core/agent-loop/tests/interception.spec.ts</c> 的
/// <c>:273</c>／<c>:335</c>／<c>:440</c>，同属 <c>describe('agent/pre-step')</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：推翻 §260／§261 把这六条判成「JS 微任务时序结构性挡住」的旧结论。</b>
/// §260 头注写「六条都靠在两个 suspension 点之间 <c>inject()</c>／<c>steer()</c>
/// 卡 <c>await Promise.resolve()</c> 的先后，.NET 上照抄只会得到假缝」。按 §273
/// 的教训连「结构性挡住／重量太大」也要按生产接缝重算：本仓
/// <c>AgentEvents.PreStepAsync</c> 返回
/// <c>SettleAsync&lt;PreStepDecision&gt;(_filtered.Waterfall(...))</c>，而
/// <c>SettleAsync</c> 的第一支就是
/// <c>case Task&lt;T&gt; typed: return await typed</c> —— 监听器只要返回一个
/// <b>未完成的 <c>Task&lt;PreStepDecision&gt;</c></b>，整条前步瀑布就真的挂在那里。
/// 于是上游 <c>Promise.withResolvers()</c> 的 <c>decision.promise</c> 在本仓有
/// 一对一的等价物 <c>TaskCompletionSource&lt;PreStepDecision&gt;</c>（§270／§274 同款），
/// 「结构性挡住」不成立。<c>entered</c> 闸门、<c>disposeBlock()</c> 分别对应
/// 非泛型 <c>TaskCompletionSource</c> 与 <c>IEffectHandle.DisposeAsync()</c>。
/// 同一族里取三条真缺口：<c>:273</c>（enter 放行）、<c>:335</c>（reject ＋ 拆监听器恢复）、
/// <c>:440</c>（只 <c>inject</c>、不带 wakeup 的 context-only 恢复）。
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复，逐一点名：</b>
/// ① <c>PreStepPayloadTests</c>（§260）三条的监听器都<b>同步</b>返回 <c>next()</c>，
/// 从没在决策挂住期间往 inbox 里塞过东西，也不判 <c>NextStep</c> 的保留；
/// ② <c>AbortedToolBatchContextsTests</c>（§262）的 <c>Inject</c> 在
/// <b>取消</b>路径上，判的是 <c>Inbox.Clear()</c> 抹掉当前列表，与本片
/// 「reject 之后 <c>NextStep</c> 必须留下」正好相反；
/// ③ <c>CommittedEventObservationTests.RecordsEachAdmittedNextStepBatchBeforeTheFollowingClaim</c>
/// 判的是 <c>AgentInboxSplicedEvent</c> 的落盘位置与 target，
/// 不判「被否决的那趟请求里不许出现 staged 文本」，也不判恢复后的请求顺序；
/// ④ <c>TurnBoundaryDecisionsTests.ClosesAnEnteredTurnAsBlockedWhenItsNextStepIsRejected</c>
/// 判 blocked 回合收口，不挂闸门、不注入、不恢复；
/// ⑤ <c>FailedPathBoundaryRecoveryTests.APreStepThrowDuringDisposalClosesABalancedNoStepTurn</c>
/// 是前步<b>抛错</b>＋拆解，不是决策被挂住后放行／否决。
/// <b>「前步载荷判过 ≠ 决策挂住期间的 inbox 归属判过」</b>。
/// </para>
/// <para>
/// <b>三条共同的不变量：</b>被认领的那一批 prompt 与前步闸门期间 staged 的输入
/// 属于不同的请求；staged 输入留在 <c>NextStep</c>，按 <c>inject</c>／<c>steer</c>
/// 的顺序排好，在下一趟（或恢复后的首趟）请求里送达，绝不串进被否决的那趟请求。
/// <c>:440</c> 与 <c>:335</c> 的区别不是「少一条消息」这么简单：
/// <c>ReactLoopAgent.Inject</c> 是
/// <c>Send(NextStep, wakeup: false)</c>（<b>不唤醒</b>），
/// <c>Steer</c> 是 <c>wakeup: true</c> ⇒ <c>:440</c> 钉的是
/// 「没有 wakeup 的那条，也能在下一次外部 send 时被认领」这一格。
/// </para>
/// <para>
/// <b>形状差（均为夹具写法等价物，不新增差异号）：</b>
/// ① <c>Promise.withResolvers()</c> ⇒
/// <c>TaskCompletionSource&lt;PreStepDecision&gt;</c>＋非泛型
/// <c>TaskCompletionSource</c>（<c>RunContinuationsAsynchronously</c>）；
/// ② <c>waitForIdle</c> ⇒ <c>WhenIdleAsync()</c>（§254），且因本仓在 idle 上
/// <c>WhenIdleAsync()</c> 立即完成，改在 <c>Followup</c> 之后、活动已起时取；
/// ③ <c>disposeBlock()</c> ⇒ <c>await handle.DisposeAsync()</c>；
/// ④ <c>agent.inbox.nextStep</c>／<c>nextTurn</c> ⇒
/// <c>Agent.Inbox.NextStep</c>／<c>NextTurn</c>；
/// ⑤ <c>events(agent)</c> ⇒ <c>Session.SnapshotEvents()</c>；
/// ⑥ <c>JSON.stringify(adapter.requests[i].messages).toContain</c> ⇒
/// <c>RequestText</c>（<c>C295</c>，逐条文本块拼串）；
/// ⑦ 无插件装载层（<c>C264</c>）⇒ 与 §237 起惯例一样直接
/// <c>new ReactLoopAgent(...)</c>；<c>ctx.on('agent/pre-step', ..., next)</c> ⇒
/// <c>Context.Waterfall</c> 把 <c>next</c> 追加成末参的
/// <c>((Func&lt;object?&gt;)args[^1]!)()</c>（§260 同款）；
/// ⑧ 上游 <c>MockAdapter([textResponse('ok')])</c> 只给一趟脚本、之后重复 ⇒
/// 本仓 <c>ScriptedAdapter</c> 的 <c>Math.Min(index, script.Count - 1)</c> 同形。
/// </para>
/// <para>
/// <b>⚠️ 判据补格（上游没断过的那一半）：</b>
/// 三条都补「监听器恰好被调用 N 次」的置位计数（§260 同款死断言）、
/// 「闸门未放行时 <c>WhenIdleAsync()</c> 不许完成」（§274 同款，证明闸门真挂住了）、
/// 有界等待（<c>Task.WhenAny</c> 判赢家，避免挂住无汇总行）、
/// 终局与 Idle；T1 另补请求恰好两次与 <c>CompletedTurnEnd</c>；
/// T2／T3 另补 <c>turn/end</c> 是 <c>BlockedTurnEnd</c>
/// （上游只判类型序列，没判 reason），以及恢复后日志里
/// <c>user/message</c> 的条数／顺序。
/// </para>
/// </remarks>
public sealed class StagedPreStepInputTests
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

    /// <summary>装一整套驱动服务（与 §255／§260／§273／§274 同形）。</summary>
    /// <returns>装好的一套。</returns>
    private static async Task<DriverStack> StartDriverAsync()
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

        var adapter = new ScriptedAdapter([TextScript("ok")]);
        var llm = new LlmRuntime(ctx);
        _ = llm.RegisterAdapter(["mock"], adapter);

        // 显式传 caller：SessionStore.Enter 只给"已发布"的会话挂 publication（§255）。
        var session = store.Create(ctx, Sid("staged"));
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

    /// <summary>上游 <c>textResponse(text)</c> 的等价物。</summary>
    /// <param name="text">文本。</param>
    /// <returns>适配器脚本的一趟。</returns>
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

    /// <summary><c>JSON.stringify(...).toContain</c> 的等价物（<c>C295</c>）。</summary>
    /// <param name="request">这次请求。</param>
    /// <returns>按消息顺序拼起来的文本。</returns>
    private static string RequestText(GenerateOptions request) =>
        string.Join(
            "|",
            request.Messages
                .SelectMany(message => message.Content.OfType<TextBlock>())
                .Select(block => block.Text));

    private static List<string> NextStepTexts(DriverStack stack) =>
        [.. stack.Agent.Inbox.NextStep.Select(Text)];

    private static List<string> BoundaryTypes(DriverStack stack) =>
        [.. stack.Session.SnapshotEvents()
            .Where(entry => entry is TurnStartEvent or TurnEndEvent)
            .Select(entry => entry is TurnStartEvent ? "turn/start" : "turn/end")];

    private static List<string> UserMessageTexts(DriverStack stack) =>
        [.. stack.Session.SnapshotEvents().OfType<UserMessageEvent>()
            .Select(entry => string.Concat(
                entry.Message.Content.OfType<TextBlock>().Select(block => block.Text)))];

    /// <summary>有界等待：赢家必须是被测任务，否则判据会挂住、连汇总行都没有。</summary>
    /// <param name="pending">被测任务。</param>
    /// <param name="what">出错时点名的前缀。</param>
    /// <returns>完成信号。</returns>
    private static async Task WaitBoundedAsync(Task pending, string what)
    {
        var winner = await Task.WhenAny(pending, Task.Delay(TimeSpan.FromSeconds(10)))
            .ConfigureAwait(false);
        Assert.True(ReferenceEquals(pending, winner), $"[{what}] 有界等待超时");
        await pending.ConfigureAwait(false);
    }

    private static void AssertIdle(DriverStack stack) =>
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);

    /// <summary>
    /// <c>:273</c>：前步决策挂住期间 <c>inject</c>＋<c>steer</c> 的两条按序停在
    /// <c>NextStep</c>；放行后它们按序进<b>下一趟</b>请求，首趟请求里一条都不出现。
    /// </summary>
    [Fact]
    public async Task StagedInjectAndSteerReachTheNextRequestAfterTheEnterDecision()
    {
        var stack = await StartDriverAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var decision = new TaskCompletionSource<PreStepDecision>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var firstProposal = true;
        IReadOnlyList<UserMessage> claimed = [];

        _ = stack.Ctx.On(AgentEventNames.PreStep, args =>
        {
            var payload = (AgentPreStepPayload)args[0]!;
            Interlocked.Increment(ref calls);
            if (!firstProposal)
            {
                // 上游 `return { kind: 'enter', messages }`：本仓默认 next() 就是它。
                return ((Func<object?>)args[^1]!)();
            }

            firstProposal = false;
            claimed = payload.Messages;
            entered.TrySetResult();
            return decision.Task;
        });

        stack.Agent.Followup(Message("entered prompt"));
        await WaitBoundedAsync(entered.Task, "entered");

        // 上游 `expect(agent.status).toBe('running')` 与 `turn/start` 已落盘。
        Assert.Equal(AgentStatus.Running, stack.Agent.Status);
        Assert.Contains(stack.Session.SnapshotEvents(), entry => entry is TurnStartEvent);

        var idle = stack.Agent.WhenIdleAsync();
        Assert.False(idle.IsCompleted, "前步闸门未放行时活动不该已经收敛");

        stack.Agent.Inject(Message("attached context"));
        stack.Agent.Steer(Message("pre-step steering"));

        // 上游 `expect(agent.inbox.nextStep.map(...)).toEqual([...])`。
        Assert.Equal(["attached context", "pre-step steering"], NextStepTexts(stack));
        Assert.Empty(stack.Session.SnapshotEvents().OfType<UserMessageEvent>());

        decision.SetResult(new EnterPreStep(claimed));
        await WaitBoundedAsync(idle, "idle");

        Assert.Empty(stack.Agent.Inbox.NextTurn);
        Assert.Empty(stack.Agent.Inbox.NextStep);

        // 上游 `staged.map(event => event.type)` 与三条 user/message 的逐字内容。
        Assert.Equal(
            ["turn/start", "user/message", "user/message", "user/message"],
            [.. stack.Session.SnapshotEvents()
                .Where(entry => entry is TurnStartEvent or UserMessageEvent)
                .Select(entry => entry is TurnStartEvent ? "turn/start" : "user/message")]);
        Assert.Equal(
            ["entered prompt", "attached context", "pre-step steering"],
            UserMessageTexts(stack));

        // 上游首趟／次趟请求的四格字面量。
        Assert.Equal(2, stack.Adapter.Requests.Count);
        var first = RequestText(stack.Adapter.Requests[0]);
        Assert.Contains("entered prompt", first, StringComparison.Ordinal);
        Assert.DoesNotContain("attached context", first, StringComparison.Ordinal);
        Assert.DoesNotContain("pre-step steering", first, StringComparison.Ordinal);
        var next = RequestText(stack.Adapter.Requests[1]);
        Assert.Contains("attached context", next, StringComparison.Ordinal);
        Assert.Contains("pre-step steering", next, StringComparison.Ordinal);

        // 补格：监听器真被调用过（上游一次都没断过）、终局 completed、Idle。
        Assert.True(Volatile.Read(ref calls) >= 2, "第二次 pre-step 该走过默认 next()");
        Assert.IsType<CompletedTurnEnd>(
            Assert.Single(stack.Session.SnapshotEvents().OfType<TurnEndEvent>()).Reason);
        AssertIdle(stack);
    }

    /// <summary>
    /// <c>:335</c>：被否决的那一批之后，闸门期间 staged 的两条仍按序留在
    /// <c>NextStep</c>；拆掉监听器再唤醒，恢复后的首趟请求带它们、不带被否决的 prompt。
    /// </summary>
    [Fact]
    public async Task RejectedBatchKeepsStagedInputForTheResumedRequest()
    {
        var stack = await StartDriverAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var decision = new TaskCompletionSource<PreStepDecision>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;

        var handle = stack.Ctx.On(AgentEventNames.PreStep, args =>
        {
            Interlocked.Increment(ref calls);
            entered.TrySetResult();
            return decision.Task;
        });

        stack.Agent.Followup(Message("blocked prompt"));
        await WaitBoundedAsync(entered.Task, "entered");

        var blockedIdle = stack.Agent.WhenIdleAsync();
        Assert.False(blockedIdle.IsCompleted, "前步闸门未放行时活动不该已经收敛");

        stack.Agent.Inject(Message("staged context"));
        stack.Agent.Steer(Message("staged steering"));

        decision.SetResult(new RejectPreStep());
        await WaitBoundedAsync(blockedIdle, "blocked-idle");

        // 上游 `expect(agent.inbox.nextStep.map(...)).toEqual([...])`。
        Assert.Equal(["staged context", "staged steering"], NextStepTexts(stack));
        Assert.Equal(["turn/start", "turn/end"], BoundaryTypes(stack));
        Assert.Empty(stack.Adapter.Requests);
        Assert.Equal(1, Volatile.Read(ref calls));

        // 上游 `disposeBlock()`：只拆这一个监听器，不拆整棵 fiber。
        await handle.DisposeAsync();

        stack.Agent.Followup(Message("resume"));
        await WaitBoundedAsync(stack.Agent.WhenIdleAsync(), "resumed-idle");

        Assert.Equal(
            ["staged context", "staged steering", "resume"],
            UserMessageTexts(stack));
        Assert.Single(stack.Adapter.Requests);
        var resumed = RequestText(stack.Adapter.Requests[0]);
        Assert.DoesNotContain("blocked prompt", resumed, StringComparison.Ordinal);
        Assert.Contains("staged context", resumed, StringComparison.Ordinal);
        Assert.Contains("staged steering", resumed, StringComparison.Ordinal);

        // 补格：被否决那一趟的终局是 blocked、恢复后 Idle、监听器没再被调用。
        Assert.Contains(
            stack.Session.SnapshotEvents().OfType<TurnEndEvent>(),
            end => end.Reason is BlockedTurnEnd);
        Assert.Equal(1, Volatile.Read(ref calls));
        AssertIdle(stack);
    }

    /// <summary>
    /// <c>:440</c>：只 <c>inject</c>（<b>不唤醒</b>）的 context-only 输入，
    /// 在 reject 后仍停在 <c>NextStep</c>，并在下一次外部唤醒时送达首趟请求。
    /// </summary>
    [Fact]
    public async Task ContextOnlyInjectionStagedDuringPreStepReachesTheResumedRequest()
    {
        var stack = await StartDriverAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var decision = new TaskCompletionSource<PreStepDecision>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;

        var handle = stack.Ctx.On(AgentEventNames.PreStep, args =>
        {
            Interlocked.Increment(ref calls);
            entered.TrySetResult();
            return decision.Task;
        });

        stack.Agent.Followup(Message("blocked prompt"));
        await WaitBoundedAsync(entered.Task, "entered");

        var blockedIdle = stack.Agent.WhenIdleAsync();
        Assert.False(blockedIdle.IsCompleted, "前步闸门未放行时活动不该已经收敛");

        // ⚠️ 本条只有 Inject（wakeup: false），没有 Steer 的 wakeup。
        stack.Agent.Inject(Message("independent context"));

        decision.SetResult(new RejectPreStep());
        await WaitBoundedAsync(blockedIdle, "blocked-idle");

        // 上游 `log.some(user/message) === false`、`nextStep` 恰好一条、零请求。
        Assert.Empty(stack.Session.SnapshotEvents().OfType<UserMessageEvent>());
        Assert.Equal(["independent context"], NextStepTexts(stack));
        Assert.Empty(stack.Adapter.Requests);
        Assert.Equal(1, Volatile.Read(ref calls));
        Assert.Contains(
            stack.Session.SnapshotEvents().OfType<TurnEndEvent>(),
            end => end.Reason is BlockedTurnEnd);

        await handle.DisposeAsync();

        stack.Agent.Followup(Message("wake"));
        await WaitBoundedAsync(stack.Agent.WhenIdleAsync(), "resumed-idle");

        Assert.Single(stack.Adapter.Requests);
        var resumed = RequestText(stack.Adapter.Requests[0]);
        Assert.Contains("independent context", resumed, StringComparison.Ordinal);
        Assert.DoesNotContain("blocked prompt", resumed, StringComparison.Ordinal);

        // 补格：恢复后 Idle、监听器没再被调用、被否决的 prompt 始终没落盘。
        Assert.DoesNotContain("blocked prompt", string.Join("|", UserMessageTexts(stack)), StringComparison.Ordinal);
        Assert.Equal(1, Volatile.Read(ref calls));
        AssertIdle(stack);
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
