namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;

/// <summary>
/// 提交点之后 <c>session/event</c> 观察者抛错被 containment 包住的三个观察点
/// （上游 <c>packages/core/agent-loop/tests/contract-regressions.spec.ts</c> 的
/// <c>:884</c>／<c>:1104</c>／<c>:1210</c>，三条一比一）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：§262 余账里 `turn and step boundary recovery` 一族的三个不同观察点。</b>
/// <c>contract-regressions.spec.ts</c> 共 <b>40</b> 条、<b>15</b> 个 <c>describe</c>
/// （1＋5＋1＋1＋2＋5＋2＋1＋1＋3＋1＋11＋1＋5＋1＝40）；累计落 <b>7</b>、余 <b>33</b>。
/// 该 <c>describe</c> 有 11 条，先排掉两族：<c>:914</c>（pre-commit turn/start 否决）
/// 已由 §257 T3 落过收敛且本仓结构上不成立；<c>:942</c>／<c>:971</c> 靠
/// <c>ctx.on('internal/dispatch', ...)</c> 在 <c>session/event</c> <b>提交之前</b>抛错，
/// 而本仓 <c>Session.Commit</c> 是「先 <c>_log.Add(evt)</c>、再由
/// <c>InvokeEventObservers</c> 调用 post-commit 观察者」，<c>internal/dispatch</c>
/// 只是 <c>EventService</c> 的诊断 <c>Emit</c>（不参与 append、不会回滚）⇒
/// 「pre-commit validation failure」这一格在 C# 侧没有等价物，结构性挡住。
/// 剩下的 <c>:1010</c>／<c>:1043</c>／<c>:1072</c>／<c>:1137</c>／<c>:1176</c>
/// 里 <c>:1137</c> 与 §255 的 step/end 观察点同族。
/// </para>
/// <para>
/// 于是取 <b>post-commit containment 的三个尚未落过的观察点</b>：<c>step/start</c>
/// （<c>:884</c>）、<c>turn/start</c>（<c>:1104</c>）、<c>turn/end</c>（<c>:1210</c>）。
/// 三条同属一族 —— <b>事件已经进了日志之后，观察者抛的错不许把整条循环带走</b>：
/// 边界仍然平衡、不发 <c>agent/error</c>、下一回合照常跑完。
/// 本仓 <c>SessionStore.InvokeEventObservers</c> 的 <c>try/catch</c> 逐监听器吞错
/// （注释明写「提交点之后的观察者失败一律吞掉：事件已经进了日志，把它变回失败
/// 只会让调用方以为没记上」），正是这三条要钉的那一行。
/// 与 §255 的 <c>step/end</c> 观察点合起来，四个边界事件各有一次覆盖。
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复，逐一点名：</b>
/// ① <c>TurnBoundaryFailsafeTests.ContainsAStepEndObserverFailureWithoutChangingContinuation</c>
/// （§255，上游 <c>loop.spec.ts:1729</c>）只挂 <b>step/end</b> 一个观察点，判两次请求
/// ＋ <c>CompletedTurnEnd</c> ＋ 置位；本片三个观察点分别挂在
/// <c>StepStartEvent</c>／<c>TurnStartEvent</c>／<c>TurnEndEvent</c> 上，且判的是
/// <b>边界计数平衡</b>、<b>不发 <c>agent/error</c></b>、<b>日志最后一条是 turn/end</b>
/// 与 <b>第二回合的坐标</b>，不是「续跑有没有发生」这一格。
/// ② <c>AgentLoopFactoryTests</c> 的两处 <c>SessionStore.EventEvent</c> 监听器
/// （<c>:929</c>／<c>:946</c>）与 <c>StepStreamingTests.KeepsTheBoundaryNestingForASimpleTurn</c>
/// （<c>:243</c>）都只<b>记录事件顺序</b>，一次都不抛错 ⇒ 碰不到 containment。
/// ③ <c>AgentLoopStartupTests.AThrowingListenerIsContainedAndDoesNotStarveLaterListeners</c>
/// 挂的是 <c>AgentLoopEventNames.ConfigStartFailed</c>（<b>装配启动层</b>），
/// 不是 <c>session/event</c> 的提交后观察者。
/// ④ 全目录搜 <c>boom turn/start</c>／<c>boom turn/end listener</c>／
/// <c>bad step/start</c> <b>零命中</b>。
/// <b>「装配器判过／别处 contained 过」≠「这条接缝判过」</b>（§253／§262）。
/// </para>
/// <para>
/// <b>上游盲区／形状差异：</b> ① 无插件装载层（<c>C264</c>）⇒ 照 §256 起惯例
/// 直接 <c>new ReactLoopAgent(...)</c>；<c>harness(adapter)</c>／<c>waitForIdle</c> ⇒
/// <c>StartDriverAsync</c>／<c>WhenIdleAsync()</c>（§254）；显式
/// <c>store.Create(ctx, id)</c> 传 caller（§255）—— <b>没有它就没有 publication，
/// <c>session/event</c> 观察者根本不会被调用</b>。② 上游
/// <c>ctx.on('session/event', (_s, event) =&gt; ...)</c> ⇒ 本仓
/// <c>Context.On(SessionStore.EventEvent, args)</c> 的 <c>args[1]</c> 是
/// <c>SessionEvent</c>（§255／§258 同款）。③ 上游
/// <c>ctx.on('agent/error', ({ error }) =&gt; ...)</c> ⇒ 本仓
/// <c>Context.On(AgentEventNames.Error, args)</c> 取 <c>AgentErrorPayload.Error</c>，
/// 并按 <c>payload.Agent == stack.Agent</c> 过滤。④ <c>boundaryCounts</c> 的
/// <c>toMatchObject</c> ⇒ 本仓逐类型 <c>Assert.Single</c>／<c>Assert.Equal(2, ...)</c>；
/// <c>findIndex</c> 的先后 ⇒ <c>List.FindIndex</c>。⑤ <c>toHaveLength</c> ⇒
/// <c>Assert.Empty</c>／<c>Assert.Single</c>／<c>Assert.Equal(2, ...)</c>。
/// </para>
/// <para>
/// <b>⚠️ 判据补格（上游没断过的那一半）：</b> 三条上游断言大量是「没有 X」的否定形态，
/// <b>监听器压根没被调用也全绿</b>（§255 已踩过一次）。⇒ 三条都补
/// 「监听器恰好抛过 1 次」置位计数、<b>被观察的那个事件真的在日志里</b>（否则观察者
/// 挂错事件也绿）、<c>agent/error</c> 恰好 0 条（<b>被吞掉 ≠ 变成 error 回合</b>）、
/// <c>turn/end</c> 逐条 <c>CompletedTurnEnd</c>、助手文本真的落盘、状态 Idle。
/// T1 另补「请求恰好 1 次」；T2／T3 另补「第二回合的 <c>turn/start.Turn == 2</c>」
/// 与两趟文本各一条（上游只判 <c>requests == 2</c>，"空跑两趟" 也绿）。
/// <b>断言写在动作的后果上；否定断言配正对照；位置与坐标也是判据。</b>
/// </para>
/// </remarks>
public sealed class BoundaryObserverContainmentTests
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

    /// <summary>装一整套驱动服务（与 §255／§261／§262 同形）。</summary>
    /// <param name="script">逐次消费的模型脚本。</param>
    /// <returns>装好的一套。</returns>
    private static async Task<DriverStack> StartDriverAsync(
        params Func<GenerateOptions, IAsyncEnumerable<StreamChunk>>[] script)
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

        var adapter = new ScriptedAdapter(script);
        var llm = new LlmRuntime(ctx);
        _ = llm.RegisterAdapter(["mock"], adapter);

        // 显式传 caller：SessionStore.Enter 只给"已发布"的会话挂 publication，
        // 没有它 session/event 观察者根本不会被调用（§255）。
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

    /// <summary>给定一批 chunk，逐字照上游 <c>MockAdapter</c> 的流式脚本。</summary>
    /// <param name="chunks">这一趟要交付的 chunk。</param>
    /// <returns>适配器脚本的一趟。</returns>
    private static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> Chunks(
        params StreamChunk[] chunks) =>
        _ => ScriptedAdapter.Yield(chunks);

    /// <summary>挂一个 <c>agent/error</c> 收集器，判「被吞掉 ≠ 变成 error 回合」。</summary>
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

    /// <summary>
    /// 上游 <c>:884</c>：post-commit 的 <c>step/start</c> 观察者抛错不改一个成功回合，
    /// 四个边界事件仍然各恰好一条，且 <c>step/end</c> 在 <c>turn/end</c> 之前。
    /// </summary>
    [Fact]
    public async Task AStepStartObserverFailureCannotChangeASuccessfulTurn()
    {
        var stack = await StartDriverAsync(TextScript("request completed"));
        var errors = WatchErrors(stack);

        var thrown = 0;
        _ = stack.Ctx.On(SessionStore.EventEvent, args =>
        {
            if (args[1] is StepStartEvent && Interlocked.Exchange(ref thrown, 1) == 0)
            {
                throw new InvalidOperationException("boom step/start observer");
            }

            return null;
        });

        await SendAsync(stack, "go");

        // 正对照：这一步真的走到了那个观察者，而且它真的抛了（§255 同款死断言）。
        Assert.Equal(1, Volatile.Read(ref thrown));
        var log = stack.Session.SnapshotEvents().ToList();
        Assert.Single(log.OfType<StepStartEvent>());

        // 上游 `boundaryCounts` 的四格 + errors: 0。
        Assert.Single(log.OfType<TurnStartEvent>());
        Assert.Single(log.OfType<TurnEndEvent>());
        Assert.Single(log.OfType<StepStartEvent>());
        Assert.Single(log.OfType<StepEndEvent>());
        Assert.Empty(errors);

        // 上游 `stepEndIdx >= 0` 且 `stepEndIdx < turnEndIdx`。
        var stepEndIdx = log.FindIndex(entry => entry is StepEndEvent);
        var turnEndIdx = log.FindIndex(entry => entry is TurnEndEvent);
        Assert.True(stepEndIdx >= 0);
        Assert.True(stepEndIdx < turnEndIdx);

        // 补格：被吞掉不是「变成 error 回合」，模型真的跑过一次并落了助手文本。
        var end = Assert.Single(log.OfType<TurnEndEvent>());
        Assert.IsType<CompletedTurnEnd>(end.Reason);
        Assert.Single(stack.Adapter.Requests);
        Assert.Single(log, entry => entry.Type == SessionEventTypes.AssistantMessage);
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>
    /// 上游 <c>:1104</c>：<c>turn/start</c> 观察者抛错不许饿死循环，
    /// 第一回合边界平衡、不发 <c>agent/error</c>，第二回合照常跑完。
    /// </summary>
    [Fact]
    public async Task ATurnStartObserverFailureCannotStarveTheLoopOrLaterTurns()
    {
        var stack = await StartDriverAsync(TextScript("turn 1"), TextScript("turn 2"));
        var errors = WatchErrors(stack);

        var thrown = 0;
        _ = stack.Ctx.On(SessionStore.EventEvent, args =>
        {
            if (args[1] is TurnStartEvent && Interlocked.Exchange(ref thrown, 1) == 0)
            {
                throw new InvalidOperationException("boom turn/start observer");
            }

            return null;
        });

        await SendAsync(stack, "go");

        Assert.Equal(1, Volatile.Read(ref thrown));
        Assert.Empty(errors);
        var first = stack.Session.SnapshotEvents().ToList();
        Assert.Single(first.OfType<TurnStartEvent>());
        Assert.Single(first.OfType<TurnEndEvent>());
        var boundaries = first.Where(entry => entry is TurnStartEvent or TurnEndEvent).ToList();
        Assert.Equal(SessionEventTypes.TurnEnd, boundaries[^1].Type);
        Assert.Equal(SessionEventTypes.TurnEnd, first[^1].Type);
        Assert.Single(stack.Adapter.Requests);

        // 上游 `send(agent, 'second'); expect(adapter.requests).toHaveLength(2)`。
        await SendAsync(stack, "second");
        Assert.Equal(2, stack.Adapter.Requests.Count);

        // 补格：第二回合不是空跑 —— 坐标递增、两条终局都是 completed、两趟文本各一条。
        var all = stack.Session.SnapshotEvents().ToList();
        Assert.Equal(2, all.OfType<TurnStartEvent>().Count());
        Assert.Equal(2, all.OfType<TurnEndEvent>().Count());
        Assert.Equal(new List<long> { 1, 2 }, all.OfType<TurnStartEvent>().Select(entry => entry.Turn).ToList());
        Assert.Equal(new List<long> { 1, 2 }, all.OfType<TurnEndEvent>().Select(entry => entry.Turn).ToList());
        Assert.All(all.OfType<TurnEndEvent>(), entry => Assert.IsType<CompletedTurnEnd>(entry.Reason));
        Assert.Equal(2, all.Count(entry => entry.Type == SessionEventTypes.AssistantMessage));
        Assert.Empty(errors);
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>
    /// 上游 <c>:1210</c>：提交之后的 <c>turn/end</c> 监听器抛错仍被包住，
    /// 边界保持权威，第二回合跑到完成、<c>turn/end</c> 恰好两条。
    /// </summary>
    [Fact]
    public async Task ATurnEndObserverFailureIsContainedAndTheLoopSurvives()
    {
        var stack = await StartDriverAsync(TextScript("turn 1"), TextScript("turn 2"));
        var errors = WatchErrors(stack);

        var thrown = 0;
        _ = stack.Ctx.On(SessionStore.EventEvent, args =>
        {
            if (args[1] is TurnEndEvent && Interlocked.Exchange(ref thrown, 1) == 0)
            {
                throw new InvalidOperationException("boom turn/end listener");
            }

            return null;
        });

        await SendAsync(stack, "go");

        Assert.Equal(1, Volatile.Read(ref thrown));
        Assert.Empty(errors);
        var first = stack.Session.SnapshotEvents().ToList();
        Assert.Single(first.OfType<TurnStartEvent>());
        Assert.Single(first.OfType<TurnEndEvent>());
        Assert.Equal(SessionEventTypes.TurnEnd, first[^1].Type);
        Assert.Single(stack.Adapter.Requests);

        await SendAsync(stack, "again");
        Assert.Equal(2, stack.Adapter.Requests.Count);
        var all = stack.Session.SnapshotEvents().ToList();
        Assert.Equal(2, all.OfType<TurnEndEvent>().Count());

        // 补格：第二回合坐标、两条 completed 终局、两趟文本与状态。
        Assert.Equal(new List<long> { 1, 2 }, all.OfType<TurnEndEvent>().Select(entry => entry.Turn).ToList());
        Assert.All(all.OfType<TurnEndEvent>(), entry => Assert.IsType<CompletedTurnEnd>(entry.Reason));
        Assert.Equal(2, all.Count(entry => entry.Type == SessionEventTypes.AssistantMessage));
        Assert.Empty(errors);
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
