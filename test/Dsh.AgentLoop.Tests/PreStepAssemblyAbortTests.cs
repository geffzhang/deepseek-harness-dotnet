namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;

/// <summary>
/// 前步装配窗口被挂住期间从外面进来的拆解／取消，放行后由
/// <c>post-listener</c> 检查收成 no-step 回合
/// （上游 <c>packages/core/agent-loop/tests/contract-regressions.spec.ts</c> 的
/// <c>describe('disposal and cancellation during pre-step assembly')</c>
/// <c>:1284</c>／<c>:1336</c>／<c>:1385</c>／<c>:1431</c>／<c>:1477</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：第七次「旧判断被证伪后回头重判它压住的其它族」。</b>
/// §262 把这五条判成「<c>C246</c> 本仓 <c>SystemPrompt.Assemble</c> 是同步瀑布、
/// 监听器里同步阻塞会占住驱动器线程 ⇒ 死锁，挂不住」；§285／§288 又加判
/// 「凑不成三条独立观察点」。事实部分没错，结论下错了：
/// <c>ReactLoopAgent.DecideStepAsync</c> 的装配阶段里，
/// <c>SystemPrompt.Assemble</c> 之后紧跟着
/// <c>await _dispatch.PreStepAsync(...)</c>，而
/// <c>AgentEvents.SettleAsync</c> 的第一支是
/// <c>case Task&lt;T&gt; typed: return await typed</c> ⇒
/// 监听器交回一个未完成的 <c>Task&lt;PreStepDecision&gt;</c> 就能把**整条前步瀑布**
/// 异步挂住（§276 已在 <c>StagedPreStepInputTests</c> 实测过，不占线程、不死锁）。
/// 放行之后那一行 <c>signal.ThrowIfCancellationRequested()</c> 正是上游注释里的
/// 「post-listener cancellation check」。被证伪的不是「Assemble 同步」这个产品事实，
/// 而是「后来那片已经把工具铺好了」——与 §289 回头重判 §285 自己写下的「夹具重」同形。
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复，逐一点名：</b>
/// ① <c>FailedPathBoundaryRecoveryTests.APreStepThrowDuringDisposalClosesABalancedNoStepTurn</c>
/// 是监听器内<b>同步 Cancel ＋ 抛错</b>，决策根本没交回；本片放行的是**正常的
/// <c>EnterPreStep</c> 决策**，拦住它的是决策之后那次信号检查。
/// ② <c>ReactLoopAgentTests.ACancelDuringThePreStepWaterfallBeatsTheRejection</c>
/// 放行的是 <c>RejectPreStep</c>（否决分支），只判回合原因，不判 no-step 序列、
/// 不判挂住期间的中间态、不判放行后加料消息零落盘。
/// ③ <c>TurnBoundaryDecisionsTests.ADisposalDuringStreamingProducesTheDisposedTurnReason</c>
/// 的 dispose 落在 <b>streaming</b> 阶段（<c>HangingAdapter</c>），不是装配阶段。
/// ④ <c>StagedPreStepInputTests</c> 三条的闸门放行后**继续走完一个完整回合**，
/// 本片放行后被取消拦住，一步都不许开。
/// ⇒ <b>「抛错路径判过 ≠ 决策成功路径判过」</b>、
/// <b>「否决分支判过 ≠ enter 分支判过」</b>。
/// </para>
/// <para>
/// <b>⚠️ 形状差（写明等价物、改钉等价后果、不新增号）：</b>
/// 上游把闸门挂在 <c>system-prompt/assemble</c> 的 async 监听器里
/// （<c>await blocked; return next()</c>）；本仓 <c>Assemble</c> 同步，
/// 但同一 <c>DecideStepAsync</c> 阶段的 <c>agent/pre-step</c> 是异步瀑布 ⇒
/// 闸门挂到 <c>AgentEventNames.PreStep</c>，用
/// <c>TaskCompletionSource&lt;PreStepDecision&gt;</c> 给出同一后果
/// 「窗口开着的时候外面把信号取消了，放行之后一步都不许开」。
/// 上游 <c>fiber.dispose()</c> ⇒ 本仓 <c>Cancel(new DisposedAgentCancel())</c>
/// （§258 头注已确认它是「拆解把 disposed 原因注入代理」的等价物）；
/// <c>driverDone(agent)</c>／<c>waitForIdle</c> ⇒ <c>WhenIdleAsync()</c> ＋有界等待。
/// 上游 <c>expect(() =&gt; send(...)).toThrow()</c> 那种同步抛不在这一格里，不取。
/// </para>
/// </remarks>
public sealed class PreStepAssemblyAbortTests
{
    private static SessionId Sid(string value) => new(value);

    private static UserMessage Message(string text) =>
        Messages.CreateUserMessage([new TextBlock(text)]);

    /// <summary>装好的驱动器与它那一套服务（与 §276／§278／§288 同形）。</summary>
    private sealed record DriverStack(
        Context Ctx,
        ReactLoopAgent Agent,
        Session Session,
        ScriptedAdapter Adapter);

    /// <summary>一个被挂住的前步装配窗口。</summary>
    private sealed class AbortWindow
    {
        public required DriverStack Stack { get; init; }

        public required TaskCompletionSource Entered { get; init; }

        public required TaskCompletionSource<PreStepDecision> Decision { get; init; }

        public required TaskCompletionSource<AgentPreStepPayload> Payload { get; init; }

        public int Calls;
    }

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

        var adapter = new ScriptedAdapter([TextScript("should never appear")]);
        var llm = new LlmRuntime(ctx);
        _ = llm.RegisterAdapter(["mock"], adapter);

        var session = store.Create(ctx, Sid("assembly-abort"));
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

    /// <summary>把第一次前步提议挂住，并返回它的窗口与载荷。</summary>
    private static async Task<AbortWindow> StartWindowAsync()
    {
        var stack = await StartDriverAsync();
        var window = new AbortWindow
        {
            Stack = stack,
            Entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
            Decision = new TaskCompletionSource<PreStepDecision>(
                TaskCreationOptions.RunContinuationsAsynchronously),
            Payload = new TaskCompletionSource<AgentPreStepPayload>(
                TaskCreationOptions.RunContinuationsAsynchronously),
        };

        _ = stack.Ctx.On(AgentEventNames.PreStep, args =>
        {
            var payload = Assert.IsType<AgentPreStepPayload>(args[0]);
            if (Interlocked.Increment(ref window.Calls) != 1)
            {
                return ((Func<object?>)args[^1]!)();
            }

            window.Payload.TrySetResult(payload);
            window.Entered.TrySetResult();
            return (object?)window.Decision.Task;
        });

        stack.Agent.Followup(Message("go"));
        await WaitBoundedAsync(window.Entered.Task, "entered");
        return window;
    }

    /// <summary>日志里的回合边界序列（上游 <c>map(x =&gt; x.type)</c> 的等价物）。</summary>
    private static List<string> BoundaryTypes(DriverStack stack) =>
        [.. stack.Session.SnapshotEvents()
            .Where(entry => entry is TurnStartEvent or TurnEndEvent)
            .Select(entry => entry.Type)];

    /// <summary>有界等待：赢家必须是被测任务，否则判据会挂住、连汇总行都没有。</summary>
    private static async Task WaitBoundedAsync(Task pending, string what)
    {
        var winner = await Task.WhenAny(pending, Task.Delay(TimeSpan.FromSeconds(10)))
            .ConfigureAwait(false);
        Assert.True(ReferenceEquals(pending, winner), $"[{what}] 有界等待超时");
        await pending.ConfigureAwait(false);
    }

    /// <summary>有界等待并取值。</summary>
    private static async Task<T> WaitBoundedAsync<T>(Task<T> pending, string what)
    {
        var winner = await Task.WhenAny(pending, Task.Delay(TimeSpan.FromSeconds(10)))
            .ConfigureAwait(false);
        Assert.True(ReferenceEquals(pending, winner), $"[{what}] 有界等待超时");
        return await pending.ConfigureAwait(false);
    }

    private static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> TextScript(string text) =>
        _ => ScriptedAdapter.Yield(
        [
            new BlockStartChunk(0, "text"),
            new TextDeltaChunk(0, text),
            new BlockEndChunk(0, new TextBlock(text)),
            new FinishChunk(StopFinish.Instance),
        ]);

    /// <summary>
    /// 上游 <c>:1284</c>／<c>:1385</c>：拆解发生在挂住的装配窗口里，
    /// 放行后仍收成 <c>['turn/start','turn/end']</c> 的 no-step 回合。
    /// </summary>
    /// <remarks>
    /// <b>补格：</b>挂住那一刻先证明窗口真的开着（Running、<c>turn/start</c> 已落盘、
    /// idle 未完成、零请求、零助手结算），否则「什么都没跑」也能让 no-step 绿。
    /// </remarks>
    [Fact]
    public async Task ADisposalDuringTheHeldPreStepWindowClosesANoStepTurn()
    {
        var window = await StartWindowAsync();
        var stack = window.Stack;
        var payload = await WaitBoundedAsync(window.Payload.Task, "payload");

        Assert.Equal(AgentStatus.Running, stack.Agent.Status);
        Assert.Contains(stack.Session.SnapshotEvents(), entry => entry is TurnStartEvent);
        var idle = stack.Agent.WhenIdleAsync();
        Assert.False(idle.IsCompleted, "前步闸门未放行时活动不该已经收敛");
        Assert.Empty(stack.Adapter.Requests);
        Assert.Empty(stack.Session.SnapshotEvents().OfType<AssistantMessageEvent>());

        stack.Agent.Cancel(new DisposedAgentCancel());
        window.Decision.SetResult(new EnterPreStep(payload.Messages));
        await WaitBoundedAsync(idle, "idle");

        var log = stack.Session.SnapshotEvents().ToList();
        Assert.Equal(
            new List<string> { SessionEventTypes.TurnStart, SessionEventTypes.TurnEnd },
            BoundaryTypes(stack));
        Assert.Empty(log.OfType<StepStartEvent>());
        Assert.Empty(log.OfType<StepEndEvent>());
        Assert.Empty(log.OfType<AssistantAttemptEvent>());
        Assert.Empty(log.OfType<AssistantMessageEvent>());
        Assert.Equal(
            new AbortedTurnEnd(new DisposedAgentCancel()),
            Assert.Single(log.OfType<TurnEndEvent>()).Reason);
        Assert.Empty(stack.Adapter.Requests);
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>
    /// 上游 <c>:1336</c>／<c>:1431</c>：窗口开着的时候用户取消，
    /// 同一个 <c>AgentPreStepPayload.Signal</c> 观察到翻转；
    /// 放行的是**正常的 enter 决策**，仍被决策之后的信号检查拦住。
    /// </summary>
    /// <remarks>
    /// <b>判重：</b>既有 <c>ACancelDuringThePreStepWaterfallBeatsTheRejection</c>
    /// 放行的是 <c>RejectPreStep</c> 且只判原因；本片放行 enter，并钉信号身份与 no-step 序列。
    /// </remarks>
    [Fact]
    public async Task ACancelDuringTheHeldPreStepWindowBeatsAReleasedEnterDecision()
    {
        var window = await StartWindowAsync();
        var stack = window.Stack;
        var payload = await WaitBoundedAsync(window.Payload.Task, "payload");

        Assert.False(payload.Signal.IsCancellationRequested);
        var idle = stack.Agent.WhenIdleAsync();
        Assert.False(idle.IsCompleted, "前步闸门未放行时活动不该已经收敛");

        stack.Agent.Cancel(new UserAgentCancel());
        Assert.True(payload.Signal.IsCancellationRequested);

        window.Decision.SetResult(new EnterPreStep(payload.Messages));
        await WaitBoundedAsync(idle, "idle");

        var log = stack.Session.SnapshotEvents().ToList();
        Assert.Equal(
            new List<string> { SessionEventTypes.TurnStart, SessionEventTypes.TurnEnd },
            BoundaryTypes(stack));
        Assert.Empty(log.OfType<StepStartEvent>());
        Assert.Empty(log.OfType<AssistantMessageEvent>());
        Assert.Equal(
            new AbortedTurnEnd(new UserAgentCancel()),
            Assert.Single(log.OfType<TurnEndEvent>()).Reason);
        Assert.Empty(stack.Adapter.Requests);
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>
    /// 上游 <c>:1477</c>：放行一个**带加料消息**的 enter 决策也不许泄漏任何模型交互——
    /// 零 <c>llm</c> 请求、零 <c>user/message</c>、零助手结算、零步边界。
    /// </summary>
    /// <remarks>
    /// <b>正对照：</b>前步监听器恰好被调用一次、enter 决策真的交回去了；
    /// 否则「什么都不做」也能让这几条空集合断言绿得有理。
    /// </remarks>
    [Fact]
    public async Task ReleasingTheHeldDecisionLeaksNeitherAnLlmCallNorAnAssistantSettlement()
    {
        var window = await StartWindowAsync();
        var stack = window.Stack;
        var payload = await WaitBoundedAsync(window.Payload.Task, "payload");
        var idle = stack.Agent.WhenIdleAsync();

        stack.Agent.Cancel(new DisposedAgentCancel());
        window.Decision.SetResult(
            new EnterPreStep([.. payload.Messages, Message("should never be appended")]));
        await WaitBoundedAsync(idle, "idle");

        Assert.Equal(1, Volatile.Read(ref window.Calls));
        var log = stack.Session.SnapshotEvents().ToList();
        Assert.Empty(log.OfType<UserMessageEvent>());
        Assert.Empty(log.OfType<StepStartEvent>());
        Assert.Empty(log.OfType<AssistantAttemptEvent>());
        Assert.Empty(log.OfType<AssistantMessageEvent>());
        Assert.Empty(stack.Adapter.Requests);
        Assert.Equal(
            new List<string> { SessionEventTypes.TurnStart, SessionEventTypes.TurnEnd },
            BoundaryTypes(stack));
        Assert.Equal(
            new AbortedTurnEnd(new DisposedAgentCancel()),
            Assert.Single(log.OfType<TurnEndEvent>()).Reason);
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>上游 <c>MockAdapter</c> 的等价物：脚本用完后重复最后一趟。</summary>
    private sealed class ScriptedAdapter(
        IReadOnlyList<Func<GenerateOptions, IAsyncEnumerable<StreamChunk>>> script) : LlmAdapter
    {
        private int _calls;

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
