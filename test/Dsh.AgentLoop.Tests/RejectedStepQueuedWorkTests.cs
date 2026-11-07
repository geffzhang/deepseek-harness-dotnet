namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;

/// <summary>
/// 前步否决／抛错那一趟之后，相邻排队的工作按归属分栏保留、恢复后按序送达
/// （上游 <c>packages/core/agent-loop/tests/interception.spec.ts</c> 的
/// <c>:382</c>／<c>:495</c>／<c>:534</c>，同属 <c>describe('agent/pre-step')</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：按 §198 收掉余账里最后一组三条同族。</b> §276 落完 `:273`／`:335`／`:440`
/// 之后，`interception.spec.ts` 余 **11** 条，逐格算得：`agent/created` 三条（已判
/// 既有覆盖）、`:123`／`:475` 两条 JS 特有形状（`Object.isFrozen`／`vi.spyOn`）、
/// `:175`／`:250` 两条既有同族，剩下正好 **`:382`／`:495`／`:534` 三条同
/// `describe`**。§260 把六条一起判成「JS 微任务时序结构性挡住」，§276 已按
/// `AgentEvents.SettleAsync&lt;T&gt;` 的 `case Task&lt;T&gt; typed` 证伪；本片沿用
/// 那套 `TaskCompletionSource` 闸门把三条收口。
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复，逐一点名：</b>
/// ① <c>ReactLoopAgentTests</c> 的 <c>Assert.Single(Inbox.NextTurn)</c> 是
/// <b>取消 + KeepInbox</b> 场景，不是前步否决，也不判恢复请求的内容；
/// ② <c>TurnBoundaryDecisionsTests.ClosesAnEnteredTurnAsBlockedWhenItsNextStepIsRejected</c>
/// 只判 blocked 回合收口，不挂 `session/event`、不判相邻 queued 工作；
/// ③ <c>FailedPathBoundaryRecoveryTests.APreStepThrowDuringDisposalClosesABalancedNoStepTurn</c>
/// 判的是「pre-step 抛错 + 拆解 ⇒ <c>AbortedTurnEnd</c> 且 <c>errors</c> 为空」，
/// 与 `:534` 的「抛错 ⇒ <c>ErrorTurnEnd</c> ＋ <c>agent/error</c> 恰好一条 ＋
/// 相邻工作保留」正好相反；
/// ④ <c>LateExtensionPointContainmentTests.AThrowingTurnStoppingListenerEndsTheTurnWithAnError</c>
/// 是 <c>agent/turn-stopping</c> 通道，不是前步瀑布；
/// ⑤ §276 <c>StagedPreStepInputTests</c> 判的是**决策被挂住期间** staged 的
/// `NextStep` 输入，本片判的是**否决／抛错之后** `NextTurn` 里相邻排队的工作。
/// <b>「终局收口判过 ≠ 相邻工作按归属分栏保留、恢复后按序送达判过」</b>。
/// </para>
/// <para>
/// <b>形状差（均为夹具写法等价物，不新增差异号）：</b>
/// ① 上游「同一个同步 tick 连发两条 <c>send</c>」⇒ 本仓给前步监听器第一次调用挂
/// 一对 TCS 闸门（<c>Entered</c>／<c>Release</c>）：第一条 <c>Followup</c> 之后先等
/// <c>Entered</c>，再发第二条，最后 <c>Release</c> —— 与 §274／§276 同款；
/// 没有它 `KickAsync` 会同步跑完首回合，两条消息变成两个回合；
/// ② <c>await next()</c> ⇒ <c>AgentEvents.SettleAsync&lt;PreStepDecision&gt;(next())</c>
/// （`SettleAsync` 是 public static，§276 已证它会 await pending <c>Task&lt;T&gt;</c>）；
/// ③ <c>agent.status</c> 字符串 ⇒ 封闭枚举逐值映射回 <c>'running'</c>／<c>'idle'</c>
/// （§274 同款，**期望值仍逐字抄**）；
/// ④ <c>expect(errors).toEqual([objectContaining({message})])</c> ⇒
/// <c>AgentErrorPayload.Error.Message</c> 逐字段；
/// ⑤ `reasons.toEqual([{kind:'blocked'}])`／`[{kind:'error',error:{...}}]` ⇒
/// <c>Assert.IsType&lt;BlockedTurnEnd&gt;</c>／<c>ErrorTurnEnd</c> 且
/// <c>LlmFailure.Message</c>／<c>Code</c> 逐字（<c>LlmErrorCodes.Unknown</c>）；
/// ⑥ <c>JSON.stringify(adapter.requests[0].messages).toContain</c> ⇒
/// <c>RequestText</c>（<c>C295</c>）；<c>events(agent)</c> ⇒
/// <c>Session.SnapshotEvents()</c>；<c>agent.inbox.nextStep</c>／<c>nextTurn</c> ⇒
/// <c>Agent.Inbox.NextStep</c>／<c>NextTurn</c>；
/// ⑦ 无插件装载层（<c>C264</c>）⇒ 直接 <c>new ReactLoopAgent(...)</c>；
/// <c>waitForIdle</c> ⇒ <c>WhenIdleAsync()</c>（§254）；
/// <c>session/event</c> 观察者收集 reasons ⇒ 本仓直接读已提交的
/// <c>TurnEndEvent</c>（同一份日志、提交后才可见，等价后果）。
/// </para>
/// <para>
/// <b>⚠️ 判据补格（上游没断过的那一半）：</b>
/// 三条都补监听器置位计数、「闸门未放行时 <c>WhenIdleAsync()</c> 不许完成」、
/// 有界等待（<c>Task.WhenAny</c> 判赢家）、终局与 Idle；
/// T1 补两个监听器各自被调用过、<c>BlockedTurnEnd</c> 与恢复后日志按序；
/// T2 补 <c>turn/start</c>／<c>turn/end</c> 恰好各一条、恢复后请求恰好一／两趟；
/// T3 补 <c>agent/error</c> 恰好一条、<c>LlmFailure.Code</c> 逐字、
/// 状态轨迹 <c>['running','idle']</c>（上游唯一一条显式状态断言）。
/// </para>
/// </remarks>
public sealed class RejectedStepQueuedWorkTests
{
    private static SessionId Sid(string value) => new(value);

    private static UserMessage Message(string text) =>
        Messages.CreateUserMessage([new TextBlock(text)]);

    /// <summary>让两条 send 落在同一个活动里的时序闸门（§274／§276 同款）。</summary>
    /// <param name="Entered">首趟前步已经进来的信号。</param>
    /// <param name="Release">放行信号。</param>
    private sealed record Gate(TaskCompletionSource Entered, TaskCompletionSource Release)
    {
        public static Gate New() => new(
            new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
            new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
    }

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

        var session = store.Create(ctx, Sid("rejected-queued"));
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

    private static string MessageTexts(IReadOnlyList<UserMessage> messages) =>
        string.Join("|", messages.Select(Text));

    private static string RequestText(GenerateOptions request) =>
        string.Join(
            "|",
            request.Messages
                .SelectMany(message => message.Content.OfType<TextBlock>())
                .Select(block => block.Text));

    private static List<string> NextStepTexts(DriverStack stack) =>
        [.. stack.Agent.Inbox.NextStep.Select(Text)];

    private static List<string> NextTurnTexts(DriverStack stack) =>
        [.. stack.Agent.Inbox.NextTurn.Select(Text)];

    private static List<string> BoundaryTypes(DriverStack stack) =>
        [.. stack.Session.SnapshotEvents()
            .Where(entry => entry is TurnStartEvent or TurnEndEvent)
            .Select(entry => entry is TurnStartEvent ? "turn/start" : "turn/end")];

    private static List<string> UserMessageTexts(DriverStack stack) =>
        [.. stack.Session.SnapshotEvents().OfType<UserMessageEvent>()
            .Select(entry => string.Concat(
                entry.Message.Content.OfType<TextBlock>().Select(block => block.Text)))];

    private static string StatusText(AgentStatus status) => status switch
    {
        AgentStatus.Running => "running",
        AgentStatus.Idle => "idle",
        _ => throw new InvalidOperationException("unknown agent status"),
    };

    /// <summary>上游「同一个 tick 连发两条」的等价物：只在第一次调用时挂住。</summary>
    /// <param name="gate">闸门。</param>
    /// <param name="continuation">放行之后才做的决定。</param>
    /// <returns>这一步的决定。</returns>
    private static async Task<PreStepDecision> GatedAsync(
        Gate gate,
        Func<Task<PreStepDecision>> continuation)
    {
        gate.Entered.TrySetResult();
        await gate.Release.Task.ConfigureAwait(false);
        return await continuation().ConfigureAwait(false);
    }

    /// <summary>上游第一个监听器 <c>await next()</c> 之后按载荷改判 reject。</summary>
    private static async Task<PreStepDecision> DecideAfterNextAsync(
        AgentPreStepPayload payload,
        object? pending)
    {
        var decision = await AgentEvents.SettleAsync<PreStepDecision>(pending).ConfigureAwait(false);
        return payload.Messages.Any(message => Text(message) == "blocked prompt")
            ? new RejectPreStep()
            : decision;
    }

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
    /// <c>:382</c>：两个前步监听器组成的瀑布否决首步之后，`NextStep` 的两条 staged
    /// 与 `NextTurn` 的 later prompt 各归各栏，恢复后的请求按序带三条、不带被否决的 prompt。
    /// </summary>
    [Fact]
    public async Task PreservesLaterQueuedWorkWhenAStepIsRejected()
    {
        var stack = await StartDriverAsync();
        var gate = Gate.New();
        var firstCalls = 0;
        var secondCalls = 0;

        _ = stack.Ctx.On(AgentEventNames.PreStep, args =>
        {
            var payload = (AgentPreStepPayload)args[0]!;
            var next = (Func<object?>)args[^1]!;
            Interlocked.Increment(ref firstCalls);
            return GatedAsync(gate, () => DecideAfterNextAsync(payload, next()));
        });

        _ = stack.Ctx.On(AgentEventNames.PreStep, args =>
        {
            var payload = (AgentPreStepPayload)args[0]!;
            Interlocked.Increment(ref secondCalls);
            if (payload.Messages.Any(message => Text(message) == "blocked prompt"))
            {
                stack.Agent.Inject(Message("earlier state change"));
                stack.Agent.Steer(Message("earlier steering"));
            }

            return ((Func<object?>)args[^1]!)();
        });

        stack.Agent.Followup(Message("blocked prompt"));
        await WaitBoundedAsync(gate.Entered.Task, "entered");
        var idle = stack.Agent.WhenIdleAsync();
        Assert.False(idle.IsCompleted, "闸门未放行时活动不该已经收敛");

        stack.Agent.Followup(Message("later prompt"));
        gate.Release.SetResult();
        await WaitBoundedAsync(idle, "idle");

        // 上游：边界类型、两栏内容、零请求。
        Assert.Equal(["turn/start", "turn/end"], BoundaryTypes(stack));
        Assert.Equal(["earlier state change", "earlier steering"], NextStepTexts(stack));
        Assert.Equal(["later prompt"], NextTurnTexts(stack));
        Assert.Empty(stack.Adapter.Requests);

        // 补格：闸门放行之后、外部恢复之前，两个前步监听器各恰好跑过一次。
        // ⚠️ 不能放到恢复之后再判「恰好一次」——恢复会再开回合、瀑布会再跑。
        Assert.Equal(1, Volatile.Read(ref firstCalls));
        Assert.Equal(1, Volatile.Read(ref secondCalls));

        stack.Agent.Followup(Message("wake"));
        await WaitBoundedAsync(stack.Agent.WhenIdleAsync(), "resumed-idle");

        Assert.True(stack.Adapter.Requests.Count > 0, "恢复后至少该有一趟请求");
        var resumed = RequestText(stack.Adapter.Requests[0]);
        Assert.Contains("earlier state change", resumed, StringComparison.Ordinal);
        Assert.Contains("earlier steering", resumed, StringComparison.Ordinal);
        Assert.Contains("later prompt", resumed, StringComparison.Ordinal);
        Assert.DoesNotContain("blocked prompt", resumed, StringComparison.Ordinal);

        // 补格：被否决的终局是 blocked、secret 始终没落盘、恢复后 Idle。
        Assert.Contains(
            stack.Session.SnapshotEvents().OfType<TurnEndEvent>(),
            end => end.Reason is BlockedTurnEnd);
        Assert.DoesNotContain("blocked prompt", string.Join("|", UserMessageTexts(stack)), StringComparison.Ordinal);
        AssertIdle(stack);
    }

    /// <summary>
    /// <c>:495</c>：被策略拦住的 secret 之后，相邻的 safe 仍按序留在 `NextTurn`，
    /// 恢复后的请求带 safe、不带 secret，且被拦住的那一趟一条 `user/message` 都不落。
    /// </summary>
    [Fact]
    public async Task ABlockedPromptPreservesAdjacentQueuedPrompts()
    {
        var stack = await StartDriverAsync();
        var gate = Gate.New();
        var calls = 0;

        _ = stack.Ctx.On(AgentEventNames.PreStep, args =>
        {
            var payload = (AgentPreStepPayload)args[0]!;
            var next = (Func<object?>)args[^1]!;
            Interlocked.Increment(ref calls);
            return GatedAsync(gate, () =>
            {
                var text = string.Concat(payload.Messages
                    .SelectMany(message => message.Content.OfType<TextBlock>())
                    .Select(block => block.Text));
                return text == "secret"
                    ? Task.FromResult<PreStepDecision>(new RejectPreStep())
                    : AgentEvents.SettleAsync<PreStepDecision>(next());
            });
        });

        stack.Agent.Followup(Message("secret"));
        await WaitBoundedAsync(gate.Entered.Task, "entered");
        var idle = stack.Agent.WhenIdleAsync();
        Assert.False(idle.IsCompleted, "闸门未放行时活动不该已经收敛");

        stack.Agent.Followup(Message("safe"));
        gate.Release.SetResult();
        await WaitBoundedAsync(idle, "idle");

        // 上游：零 user/message、零请求、各一条边界、blocked reason、NextTurn 保留 safe。
        Assert.Empty(stack.Session.SnapshotEvents().OfType<UserMessageEvent>());
        Assert.Empty(stack.Adapter.Requests);
        Assert.Equal(["turn/start", "turn/end"], BoundaryTypes(stack));
        Assert.IsType<BlockedTurnEnd>(
            Assert.Single(stack.Session.SnapshotEvents().OfType<TurnEndEvent>()).Reason);
        Assert.Equal(["safe"], NextTurnTexts(stack));
        Assert.Equal(1, Volatile.Read(ref calls));

        stack.Agent.Followup(Message("wake"));
        await WaitBoundedAsync(stack.Agent.WhenIdleAsync(), "resumed-idle");

        Assert.True(stack.Adapter.Requests.Count > 0, "恢复后至少该有一趟请求");
        var resumed = RequestText(stack.Adapter.Requests[0]);
        Assert.Contains("safe", resumed, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", resumed, StringComparison.Ordinal);

        // 补格：secret 始终没落盘、恢复后 Idle。
        Assert.DoesNotContain("secret", string.Join("|", UserMessageTexts(stack)), StringComparison.Ordinal);
        AssertIdle(stack);
    }

    /// <summary>
    /// <c>:534</c>：第一次前步监听器抛错之后，失败以 error 终局收口、
    /// `agent/error` 恰好一条、状态轨迹只有一段，相邻的 second 留在 `NextTurn`。
    /// </summary>
    [Fact]
    public async Task AThrowingPreStepListenerReportsTheDriverErrorAndRetainsAdjacentWork()
    {
        var stack = await StartDriverAsync();
        var gate = Gate.New();
        var calls = 0;
        var errors = new List<string>();
        var statuses = new List<string>();

        _ = stack.Ctx.On(AgentEventNames.Error, args =>
        {
            errors.Add(((AgentErrorPayload)args[0]!).Error.Message);
            return null;
        });

        _ = stack.Ctx.On(AgentEventNames.Status, args =>
        {
            statuses.Add(StatusText(((AgentStatusPayload)args[0]!).Status));
            return null;
        });

        _ = stack.Ctx.On(AgentEventNames.PreStep, args =>
        {
            var payload = (AgentPreStepPayload)args[0]!;
            var call = Interlocked.Increment(ref calls);
            return GatedAsync(gate, () =>
            {
                if (call == 1)
                {
                    throw new InvalidOperationException("prompt hook broke");
                }

                return Task.FromResult<PreStepDecision>(new EnterPreStep(payload.Messages));
            });
        });

        stack.Agent.Followup(Message("first"));
        await WaitBoundedAsync(gate.Entered.Task, "entered");
        var idle = stack.Agent.WhenIdleAsync();
        Assert.False(idle.IsCompleted, "闸门未放行时活动不该已经收敛");

        stack.Agent.Followup(Message("second"));
        gate.Release.SetResult();
        await WaitBoundedAsync(idle, "idle");

        // 上游：errors 恰好一条、边界各一条、error 终局逐字、状态轨迹、零请求、NextTurn。
        Assert.Equal(["prompt hook broke"], errors);
        Assert.Equal(["turn/start", "turn/end"], BoundaryTypes(stack));
        var failure = Assert.IsType<ErrorTurnEnd>(
            Assert.Single(stack.Session.SnapshotEvents().OfType<TurnEndEvent>()).Reason).Error;
        Assert.Equal("prompt hook broke", failure.Message);
        Assert.Equal(LlmErrorCodes.Unknown, failure.Code);
        Assert.Equal(["running", "idle"], statuses);
        Assert.Empty(stack.Adapter.Requests);
        Assert.Equal(["second"], NextTurnTexts(stack));

        // 补格：监听器只被调用过一次、闸门之后 Idle、失败没把首条 prompt 落盘。
        Assert.Equal(1, Volatile.Read(ref calls));
        Assert.Empty(stack.Session.SnapshotEvents().OfType<UserMessageEvent>());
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
