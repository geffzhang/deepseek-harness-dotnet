namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;

/// <summary>
/// 一次 post-commit 的 <c>step/end</c> 观察者抛错之后，成功回合的边界平衡、
/// <c>step/end</c> 在 <c>turn/end</c> 之前的顺序契约、以及第二个独立回合照常跑完
/// （上游 <c>packages/core/agent-loop/tests/contract-regressions.spec.ts</c>
/// 的 <c>:1137</c>，一条 <c>it</c> 按观察点拆成三条）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：§198 第二十四次「旧判断被证伪后回头重判它压住的其它族」。</b>
/// §306 推翻 <c>:979</c> fork 档的「真·落差」并改记 <c>C363</c> 之后，
/// 把余账 6 条全数过完，发现账本从 §263／§283／§301／§304／§305 连写多次的
/// 「<c>:1137</c> 与 §255 的 step/end 观察点同族」是<b>跨文件串格</b>：
/// §255 的 <c>ContainsAStepEndObserverFailureWithoutChangingContinuation</c>
/// 对应的是 <c>loop.spec.ts:1729</c>，夹具是<b>同一个回合内的两步工具续跑</b>
/// （只发一次 <c>send</c>，两趟模型请求都落在 turn 1），判的是「两次请求／
/// <c>completed</c>／监听器抛过一次／echo 执行过一次／<c>step/end</c> 在日志里」，
/// <b>从不判</b>五格 <c>boundaryCounts</c>、<c>agent/error</c> 零、
/// <c>stepEndIdx &lt; turnEndIdx</c> 的顺序契约，也不发第二个独立回合。
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复，逐一点名：</b>
/// ① <c>BoundaryObserverContainmentTests.AStepStartObserverFailureCannotChangeASuccessfulTurn</c>
/// （<c>:884</c>）挂的是 <b><c>step/start</c></b> 观察者，且只发<b>一趟</b> <c>go</c>；
/// <c>step/end</c> 是在 <c>finally</c> 里、<c>turnEnds</c> 已结算之后追加的，
/// 与 <c>step/start</c>（请求构建之前）是<b>不同的时序窗口</b>。
/// ② 同文件 <c>ATurnStartObserverFailureCannotStarveTheLoopOrLaterTurns</c>（<c>:1104</c>）
/// 与 <c>ATurnEndObserverFailureIsContainedAndTheLoopSurvives</c>（<c>:1210</c>）
/// 虽然发第二回合，但挂的是 <c>turn/start</c>／<c>turn/end</c>，且<b>从不判</b>
/// <c>c2.stepStart === c2.stepEnd</c> 这一格。
/// ③ <c>FailedPathBoundaryRecoveryTests.AThrowingStepEndObserverCannotInterruptErrorFinalization</c>
/// （<c>:1176</c>）挂的是 <c>step/end</c>，但第一回合是 <b><c>ErrorTurnEnd</c></b>
/// 的错误定稿路径、<c>agent/error</c> 恰好一条 <c>LlmError</c>；本片第一回合是
/// <c>CompletedTurnEnd</c> 且 <c>agent/error</c> 为<b>零</b> —— 方向相反正是独立观察点（§302）。
/// ④ <c>ThrownValueSettlementTests.AFinishErrorAfterTheStepClosedLeavesExactlyOneStepBoundary</c>
/// 判过 <c>stepEndIdx &lt; turnEndIdx</c>，但那是 <b>finish-error 收口</b>、
/// 没有观察者抛错、只有一个回合。
/// ⇒ 全仓没有「成功回合 ＋ <c>step/end</c> 观察者抛错 ＋ 两个独立回合
/// ＋ 五格边界平衡 ＋ 跨回合顺序契约 ＋ 第二回合步边界配对」这一条链。
/// </para>
/// <para>
/// <b>形状差（写明等价物、改钉等价后果、不新增号）：</b>
/// 上游 <c>ctx.on('session/event', ...)</c> 抛 <c>Error('boom step-end')</c>
/// ⇒ <c>Context.On(SessionStore.EventEvent, ...)</c> 抛
/// <c>InvalidOperationException</c>；<c>MockAdapter([textResponse('all good'),
/// textResponse('turn 2 ok')])</c> ⇒ <c>ScriptedAdapter</c> 两趟文本流；
/// <c>boundaryCounts(agent)</c> ⇒ 逐事件类型 <c>Assert.Single</c>／<c>Assert.Equal(2, ...)</c>；
/// <c>waitForIdle</c> ⇒ 有界 <c>WhenIdleAsync()</c>；<c>send(agent, 'again')</c>
/// ⇒ 第二次 <c>Followup</c>。<c>toEqual({kind:'completed'})</c> ⇒
/// <c>Assert.IsType&lt;CompletedTurnEnd&gt;</c> ＋ <c>Kind</c> 逐字。
/// </para>
/// <para>
/// <b>⚠️ 补格（上游没断过的那半）：</b> 每条都配「观察者真的抛过一次」的正对照
/// （否则「监听器压根没被调用」会绿得有理）、模型真的跑过并落了助手文本、
/// 请求恰好两趟且两趟文本逐字、两个回合的终局都是 <c>completed</c>、
/// <c>errors</c> 在两回合之后仍为空、Idle。<b>否定断言必配成功路径正对照</b>
/// （§297／§302／§304／§305）：只判「抛错没改结局」时「把整条循环废掉」
/// 也可能凑出形状 ⇒ 第二回合必须真的把 <c>turn 2 ok</c> 送进请求并收敛。
/// ⚠️ <c>c2.stepStart === c2.stepEnd</c> 不能只判两个计数相等（都变成 3 也相等，
/// §198「<c>Assert.Equal(a.Count,b.Count)</c> 假绿」）⇒ 各自钉死绝对值 2。
/// </para>
/// </remarks>
public sealed class StepEndObserverBothTurnsTests
{
    private const string FirstText = "all good";
    private const string SecondText = "turn 2 ok";

    private static SessionId Sid(string value) => new(value);

    private static UserMessage Message(string text) =>
        Messages.CreateUserMessage([new TextBlock(text)]);

    /// <summary>装好的一套：驱动器、会话、脚本适配器、错误收集器、抛错闸门。</summary>
    /// <param name="Ctx">上下文。</param>
    /// <param name="Agent">驱动器。</param>
    /// <param name="Session">它驱动的会话。</param>
    /// <param name="Adapter">脚本化适配器。</param>
    /// <param name="Errors">收集到的 <c>agent/error</c>。</param>
    /// <param name="Thrown">观察者抛错次数的闸门。</param>
    private sealed record Stack(
        Context Ctx,
        ReactLoopAgent Agent,
        Session Session,
        ScriptedAdapter Adapter,
        List<Exception> Errors,
        Gate Thrown);

    /// <summary>一次性抛错闸门（跨闭包按引用计数）。</summary>
    private sealed class Gate
    {
        /// <summary>累计抛错次数。</summary>
        public int Count;
    }

    /// <summary>
    /// 第一趟：<c>step/end</c> 观察者抛错不改一个成功回合的五格边界平衡，
    /// <c>agent/error</c> 为零、终局 <c>completed</c>（上游前半段三格）。
    /// </summary>
    [Fact]
    public async Task AStepEndObserverFailureKeepsTheFirstTurnBalancedAndCompleted()
    {
        var stack = await StartAsync();

        await SendAsync(stack, "go");

        // 正对照：那个观察者真的被调用过、真的抛了，而且只抛一次。
        Assert.Equal(1, Volatile.Read(ref stack.Thrown.Count));
        Assert.Empty(stack.Errors);

        var log = stack.Session.SnapshotEvents().ToList();
        Assert.Single(log.OfType<TurnStartEvent>());
        Assert.Single(log.OfType<TurnEndEvent>());
        Assert.Single(log.OfType<StepStartEvent>());
        Assert.Single(log.OfType<StepEndEvent>());

        var end = Assert.IsType<TurnEndEvent>(log[^1]);
        Assert.Equal(1, end.Turn);
        var completed = Assert.IsType<CompletedTurnEnd>(end.Reason);
        Assert.Equal("completed", completed.Kind);

        // 补格：模型真的跑过一趟、助手文本逐字落盘、请求恰好一趟。
        Assert.Single(stack.Adapter.Requests);
        Assert.Equal([FirstText], AssistantTexts(log));
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>
    /// 顺序契约：<c>step/end</c> 在 <c>turn/end</c> 之前，且末条是 <c>turn/end</c>；
    /// 补格把这一条钉到<b>两个回合各自</b>（上游 <c>findIndex</c> 只看第一条）。
    /// </summary>
    [Fact]
    public async Task TheStepEndPrecedesItsTurnEndInBothIndependentTurns()
    {
        var stack = await StartAsync();

        await SendAsync(stack, "go");
        await SendAsync(stack, "again");

        Assert.Equal(1, Volatile.Read(ref stack.Thrown.Count));
        Assert.Empty(stack.Errors);
        var log = stack.Session.SnapshotEvents().ToList();

        foreach (var turn in new long[] { 1, 2 })
        {
            var stepEndIdx = log.FindIndex(entry => entry is StepEndEvent { Turn: var t } && t == turn);
            var turnEndIdx = log.FindIndex(entry => entry is TurnEndEvent { Turn: var t } && t == turn);
            Assert.True(stepEndIdx >= 0, $"turn {turn} has no step/end");
            Assert.True(turnEndIdx >= 0, $"turn {turn} has no turn/end");
            Assert.True(stepEndIdx < turnEndIdx, $"turn {turn}: step/end must precede turn/end");
        }

        // 位置也是判据：末条是第二回合的 turn/end，两个回合的边界各恰好一条。
        var last = Assert.IsType<TurnEndEvent>(log[^1]);
        Assert.Equal(2, last.Turn);
        Assert.Equal(new List<long> { 1, 2 }, log.OfType<StepEndEvent>().Select(entry => entry.Turn).ToList());
        Assert.Equal(new List<long> { 1, 2 }, log.OfType<TurnEndEvent>().Select(entry => entry.Turn).ToList());
        Assert.Equal(2, stack.Adapter.Requests.Count);
        Assert.Equal([FirstText, SecondText], AssistantTexts(log));
    }

    /// <summary>
    /// 第二趟：循环存活，<c>c2.turnStart = 2</c>／<c>c2.turnEnd = 2</c>／
    /// <c>c2.stepStart === c2.stepEnd</c>，两条终局都 <c>completed</c>（上游后半段）。
    /// </summary>
    [Fact]
    public async Task ASecondTurnCompletesWithPairedStepBoundariesAfterTheObserverThrows()
    {
        var stack = await StartAsync();

        await SendAsync(stack, "go");
        await SendAsync(stack, "again");

        Assert.Equal(1, Volatile.Read(ref stack.Thrown.Count));
        Assert.Empty(stack.Errors);
        var log = stack.Session.SnapshotEvents().ToList();

        Assert.Equal(new List<long> { 1, 2 }, log.OfType<TurnStartEvent>().Select(entry => entry.Turn).ToList());
        Assert.Equal(new List<long> { 1, 2 }, log.OfType<TurnEndEvent>().Select(entry => entry.Turn).ToList());

        // ⚠️ 各自钉死绝对值 2，不写 Assert.Equal(stepStarts.Count, stepEnds.Count)（§198 假绿）。
        Assert.Equal(2, log.OfType<StepStartEvent>().Count());
        Assert.Equal(2, log.OfType<StepEndEvent>().Count());
        Assert.All(log.OfType<TurnEndEvent>(), entry => Assert.IsType<CompletedTurnEnd>(entry.Reason));

        // 成功路径正对照：第二趟真的把 "again" 送进请求、模型回了 turn 2 ok。
        Assert.Equal(2, stack.Adapter.Requests.Count);
        Assert.Equal([FirstText, SecondText], AssistantTexts(log));
        Assert.Equal("again", UserTexts(log)[1]);
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    // ── 夹具 ────────────────────────────────────────────────────────────────

    /// <summary>装一整套驱动服务，并把 <c>session/event</c> 的 <c>step/end</c> 观察者换成一次性抛错。</summary>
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
        await ctx.Plugin(ToolRuntime.Plugin).AwaitAsync();

        var adapter = new ScriptedAdapter([TextScript(FirstText), TextScript(SecondText)]);
        var llm = new LlmRuntime(ctx);
        _ = llm.RegisterAdapter(["mock"], adapter);

        // ⚠️ 显式传 caller：SessionStore.Enter 只给"已发布"的会话挂 publication，
        // 没有它 session/event 观察者根本不会被调用（§255）。
        var session = store.Create(ctx, Sid("a-stepend-both-turns"));
        var agent = new ReactLoopAgent(
            ctx,
            session.Id,
            new AgentOptions { Provider = "mock", Model = "mock" },
            session,
            projections,
            new AgentLoopConfig(),
            llm,
            prompt);

        var errors = new List<Exception>();
        _ = ctx.On(AgentEventNames.Error, args =>
        {
            var payload = (AgentErrorPayload)args![0]!;
            if (payload.Agent == agent)
            {
                lock (errors)
                {
                    errors.Add(payload.Error);
                }
            }

            return null;
        });

        var gate = new Gate();
        _ = ctx.On(SessionStore.EventEvent, args =>
        {
            if (args[1] is StepEndEvent && Interlocked.Exchange(ref gate.Count, 1) == 0)
            {
                throw new InvalidOperationException("boom step/end observer");
            }

            return null;
        });

        return new Stack(ctx, agent, session, adapter, errors, gate);
    }

    /// <summary>唤醒一次，并<b>有界</b>等它收敛。</summary>
    /// <param name="stack">那一套。</param>
    /// <param name="text">这一趟说的话。</param>
    /// <returns>可等待的任务。</returns>
    private static async Task SendAsync(Stack stack, string text)
    {
        stack.Agent.Followup(Message(text));
        await WaitBoundedAsync(stack.Agent.WhenIdleAsync());
    }

    /// <summary>超时就红，别把「挂住」当成「慢」。</summary>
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

    /// <summary>上游 <c>textResponse(text)</c> 的等价物。</summary>
    /// <param name="text">文本。</param>
    /// <returns>适配器脚本的一趟。</returns>
    private static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> TextScript(string text) =>
        _ => ScriptedAdapter.Yield(
            new BlockStartChunk(0, "text"),
            new TextDeltaChunk(0, text),
            new BlockEndChunk(0, new TextBlock(text)),
            new FinishChunk(StopFinish.Instance));

    /// <summary>按模型顺序取落盘的助手文本。</summary>
    /// <param name="log">会话日志。</param>
    /// <returns>文本序列。</returns>
    private static List<string> AssistantTexts(IReadOnlyList<SessionEvent> log) =>
        log.OfType<AssistantMessageEvent>()
            .SelectMany(entry => entry.Message.Content.OfType<TextBlock>().Select(block => block.Text))
            .ToList();

    /// <summary>按模型顺序取落盘的用户文本。</summary>
    /// <param name="log">会话日志。</param>
    /// <returns>文本序列。</returns>
    private static List<string> UserTexts(IReadOnlyList<SessionEvent> log) =>
        log.OfType<UserMessageEvent>()
            .SelectMany(entry => entry.Message.Content.OfType<TextBlock>().Select(block => block.Text))
            .ToList();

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

        /// <summary>把一批 chunk 交出去，不引入额外的调度点。</summary>
        /// <param name="chunks">这批 chunk。</param>
        /// <returns>异步流。</returns>
        internal static async IAsyncEnumerable<StreamChunk> Yield(params StreamChunk[] chunks)
        {
            foreach (var chunk in chunks)
            {
                yield return chunk;
            }

            await Task.CompletedTask;
        }
    }
}
