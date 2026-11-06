namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;

/// <summary>
/// <c>Session.Commit</c> 提交之后的三个可观察面
/// （上游 <c>packages/core/agent-loop/tests/contract-regressions.spec.ts</c> 的
/// <c>:471</c>／<c>:514</c>／<c>:844</c>，三条一比一）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：§263 余账里换族。</b> <c>interception.spec.ts</c> 的
/// <c>agent/created</c> 三条已高度同族覆盖 ——
/// <c>ResumeRoundTripTests.AgentCreatedFiresStartupForCreateAndResumeForResume</c>
/// 落了 source，<c>AgentRegistryTests</c>／<c>AgentLoopFactoryTests</c> 的多条
/// 落了「抛错回滚两个注册表」；<c>worked example</c> 三条要 <c>C264</c> 装载层与 HMR
/// 拆 fiber。<c>contract-regressions.spec.ts</c> 里 <c>:914</c>／<c>:942</c>／<c>:971</c>
/// 结构性挡住（§263 已写明）、<c>:1137</c> 与 §255 同族。
/// 于是取「<b>提交之后的事件观察面</b>」三条：<c>agent/inbox/spliced</c> 的载荷与来源
/// （<c>:471</c>）、claim 与 admitted 落盘的先后（<c>:514</c>）、
/// <c>step/start</c> 在 <c>session/event</c> 观察者触发时已在快照里（<c>:844</c>）。
/// 三条钉的是同一条生产规则的不同后果：<c>Session.Commit</c> <b>先</b>
/// <c>_log.Add(evt)</c>、<b>再</b> <c>InvokeEventObservers</c>，且 splice 事件
/// 带着原始消息身份与来源落盘。§263 判的是「观察者抛错被吞」，本片判的是
/// 「载荷形状／顺序／快照可见」，两片互补。
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复，逐一点名：</b>
/// ① <c>ReactLoopInboxTests</c> 里那处 <c>session/event</c> ＋
/// <c>AgentInboxSplicedEvent</c> 判的是<b>投影单元</b>在观察者触发时已更新，
/// 而且是<b>直接喂 <c>inbox.Append</c> 的假接缝</b>，不经过整条循环；
/// ② <c>ConsumedWorkTests</c>／<c>ReactLoopInboxTests</c> 里大量
/// <c>new AgentInboxSplicedEvent(...)</c> 是<b>构造事件喂读侧</b>，不是从驱动器读载荷；
/// ③ <c>AbortedToolBatchContextsTests</c>（§262）只判「恰好一条带注入来源的 splice
/// 事件」当正对照，不判两条的 target 序列、来源、形状与 claim 顺序；
/// ④ §260／§261／§262 的 inbox contexts 判的是「下一圈落盘」，不判
/// 「claim 的 seq 早于 admitted、且早于下一条 claim」；
/// ⑤ <c>BoundaryObserverContainmentTests</c>（§263）的监听器只抛错、不读快照，
/// 全目录搜 <c>snapshotEvents()</c> 出现在 <c>session/event</c> 监听器<b>内部</b>零命中。
/// </para>
/// <para>
/// <b>上游盲区／形状差异：</b> ① 无插件装载层（<c>C264</c>）⇒ 照 §256 起惯例
/// 直接 <c>new ReactLoopAgent(...)</c>；<c>harness(adapter)</c>／<c>waitForIdle</c> ⇒
/// <c>StartDriverAsync</c>／<c>WhenIdleAsync()</c>（§254）；显式
/// <c>store.Create(ctx, id)</c> 传 caller（§255）—— 没有它就没有 publication。
/// ② 上游 <c>{ kind: 'goal' } as unknown as MessageSource</c> 由
/// <c>declare module</c> 扩展 ⇒ <c>OpaqueMessageSource("goal", rawJson)</c> 保形
/// （§260／§261／§262 同款，<b>不新增号</b>）。
/// ③ ⚠️ <c>Object.keys(message).sort()</c> 这个「消息恰好四键」的断言在 C# 里
/// <b>没有等价物</b>：<c>UserMessage</c> 是强类型 record，不是 JSON 对象。
/// 按 §256／§262 的「夹具写法等价物」口径改钉等价后果 —— 逐字段判
/// <c>Id</c> 非默认、<c>Role == "user"</c>、<c>Content</c> 恰好一块文本、
/// <c>Source</c> 非空，<b>不新增差异号</b>。
/// ④ 上游 <c>defineContentToolFixture</c> 返回 <c>[]</c>（零内容块），
/// 本仓 <c>DefineTool.Create</c> 的 <c>Output</c> 把返回值转成一个文本块 ⇒
/// 工具体返回 <c>""</c>，落一个空文本块，同为夹具写法形状差。
/// ⑤ <c>event.data.outcome !== 'canceled'</c> ⇒ <c>!splice.Canceled</c>；
/// <c>removedCount &gt; 0</c> ⇒ <c>splice.RemovedCount &gt; 0</c>；
/// <c>admitted.seq &gt; claim.seq</c> ⇒ <c>SessionSeq.Value</c>（long）比较；
/// <c>target</c> ⇒ <c>InboxTarget.Value</c>（<c>"next-turn"</c>／<c>"next-step"</c>）。
/// ⑥ <c>toMatchObject</c> ⇒ 逐字段 <c>Assert.Equal</c>；<c>toHaveLength</c> ⇒
/// <c>Assert.Single</c>／<c>Assert.Equal(2, …)</c>。
/// </para>
/// <para>
/// <b>⚠️ 判据补格（上游没断过的那一半）：</b> 三条上游断言大量是「数组等于某形状」，
/// <b>监听器压根没被调用、工具体压根没跑也全绿</b>。⇒ 三条都补
/// 「监听器/工具体真的被调用过」的置位计数、请求恰好 N 次、
/// <c>turn/end</c> 是 <c>CompletedTurnEnd</c>、状态 Idle；
/// T1 补 <c>tool/result</c> 恰好 1 条；T2 补两条 <c>tool/result</c> 与
/// 三次请求；T3 补 <c>step/start</c> 恰好 1 条。
/// <b>「提交之后」四个字要靠「观察者在触发时读得到」证明，不是靠「最后日志里有」。</b>
/// </para>
/// </remarks>
public sealed class CommittedEventObservationTests
{
    private static SessionId Sid(string value) => new(value);

    private static UserMessage Message(string text) =>
        Messages.CreateUserMessage([new TextBlock(text)]);

    /// <summary>造一条上游 <c>declare module</c> 扩展出来的测试来源（§260–§262 同款）。</summary>
    /// <param name="kind">来源 kind。</param>
    /// <returns>保形的来源。</returns>
    private static OpaqueMessageSource Source(string kind) =>
        new(kind, "{\"kind\":\"" + kind + "\"}");

    /// <summary>装好的驱动器与它那一套服务。</summary>
    /// <param name="Ctx">上下文。</param>
    /// <param name="Agent">驱动器。</param>
    /// <param name="Session">它驱动的会话。</param>
    /// <param name="Adapter">脚本化适配器。</param>
    /// <param name="Tools">工具运行时。</param>
    private sealed record DriverStack(
        Context Ctx,
        ReactLoopAgent Agent,
        Session Session,
        ScriptedAdapter Adapter,
        ToolRuntime Tools);

    /// <summary>装一整套驱动服务（与 §262／§263 同形）。</summary>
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
        var tools = Assert.IsType<ToolRuntime>(ctx.Get<ToolRuntime>(ToolRuntime.ServiceName));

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

        return new DriverStack(ctx, agent, session, adapter, tools);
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

    /// <summary>上游 <c>toolCallResponse(id, name, args)</c> 的等价物。</summary>
    /// <param name="id">调用 id。</param>
    /// <param name="name">工具名。</param>
    /// <param name="arguments">模型给的原始参数串。</param>
    /// <returns>适配器脚本的一趟。</returns>
    private static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> ToolCallScript(
        string id,
        string name,
        string arguments) =>
        Chunks(
            new BlockStartChunk(0, "tool-call"),
            new ToolCallDeltaChunk(0, new ToolCallId(id), name, arguments),
            new BlockEndChunk(0, new ToolCallBlock(new ToolCallId(id), name, arguments)),
            new UsageChunk(new TokenUsage(10, 5)),
            new FinishChunk(ToolCallsFinish.Instance));

    /// <summary>给定一批 chunk，逐字照上游 <c>MockAdapter</c> 的流式脚本。</summary>
    /// <param name="chunks">这一趟要交付的 chunk。</param>
    /// <returns>适配器脚本的一趟。</returns>
    private static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> Chunks(
        params StreamChunk[] chunks) =>
        _ => ScriptedAdapter.Yield(chunks);

    /// <summary>注册一个空参数、返回字符串的工具（上游 <c>defineContentToolFixture</c> 等价物）。</summary>
    /// <param name="stack">那一套。</param>
    /// <param name="name">工具名。</param>
    /// <param name="execute">工具体。</param>
    private static void RegisterTool(
        DriverStack stack,
        string name,
        Func<object?, ToolRunContext, Task<object?>> execute) =>
        _ = stack.Tools.Register(DefineTool.Create(new DefineToolOptions
        {
            Name = name,
            Description = string.Empty,
            Parameters = new Dictionary<string, object?>(StringComparer.Ordinal),
            Output = new ToolOutputSpec(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" },
                (_, value) => [new TextBlock(value as string ?? string.Empty)]),
            Execute = execute,
        }), stack.Ctx);

    /// <summary>补格：这一趟真的收口成 completed，且驱动器回到 Idle。</summary>
    /// <param name="stack">那一套。</param>
    /// <param name="requests">期望的请求次数。</param>
    private static void AssertSettled(DriverStack stack, int requests)
    {
        Assert.Equal(requests, stack.Adapter.Requests.Count);
        var end = Assert.Single(stack.Session.SnapshotEvents().OfType<TurnEndEvent>());
        Assert.IsType<CompletedTurnEnd>(end.Reason);
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>
    /// 上游 <c>:471</c>：<c>agent/inbox/spliced</c> 带着原始消息身份与来源落盘，
    /// 被认领的 steer 落盘后仍保持插件来源，不会被误标成用户提示。
    /// </summary>
    [Fact]
    public async Task DurableInboxSplicesCarryExactMessagesAndClaimedSteerKeepsItsSource()
    {
        var stack = await StartDriverAsync(
            ToolCallScript("c1", "noop", "{}"), TextScript("done"));

        var executions = 0;
        RegisterTool(stack, "noop", (_, _) =>
        {
            Interlocked.Increment(ref executions);
            stack.Agent.Steer(Messages.CreateUserMessage(
                [new TextBlock("s")], Source("goal")));
            return Task.FromResult<object?>("");
        });

        var observerCalls = 0;
        var insertedSources = new List<string>();
        var targets = new List<string>();
        var inserted = new List<UserMessage>();
        _ = stack.Ctx.On(SessionStore.EventEvent, args =>
        {
            if (!ReferenceEquals(args[0], stack.Session))
            {
                return null;
            }

            if (args[1] is AgentInboxSplicedEvent splice)
            {
                Interlocked.Increment(ref observerCalls);
                foreach (var message in splice.Inserted)
                {
                    insertedSources.Add(message.Source.Kind);
                    targets.Add(splice.Target.Value);
                    inserted.Add(message);
                }
            }

            return null;
        });

        await SendAsync(stack, "go");

        // 正对照：监听器与工具体真的跑过，否则两个数组相等是死断言。
        Assert.True(Volatile.Read(ref observerCalls) >= 2);
        Assert.Equal(1, Volatile.Read(ref executions));

        // 上游 `expect(insertedSources).toEqual([{kind:'user'},{kind:'goal'}])`。
        Assert.Equal(new List<string> { "user", "goal" }, insertedSources);
        // 上游 `expect(targets).toEqual(['next-turn','next-step'])`。
        Assert.Equal(new List<string> { InboxTarget.NextTurnValue, InboxTarget.NextStepValue }, targets);

        // 上游 `expect(insertedShapes).toEqual([['content','id','role','source'], …])`。
        // ⚠️ 强类型 record 没有「对象键集合」；改钉等价后果（夹具写法等价物，不新增号）。
        Assert.Equal(2, inserted.Count);
        Assert.All(inserted, message =>
        {
            Assert.NotEqual(default(MessageId), message.Id);
            Assert.Equal("user", message.Role);
            Assert.Single(message.Content);
            Assert.IsType<TextBlock>(message.Content[0]);
            Assert.NotNull(message.Source);
        });

        // 上游 `expect(steeringSources).toEqual([{kind:'goal'}])`。
        Assert.Equal(
            new List<string> { "goal" },
            stack.Session.SnapshotEvents().OfType<UserMessageEvent>()
                .Where(entry => entry.Message.Source.Kind != "user")
                .Select(entry => entry.Message.Source.Kind)
                .ToList());

        // 补格：工具结果落了一条，整趟两请求、completed 收口、Idle。
        Assert.Single(stack.Session.SnapshotEvents().OfType<ToolResultEvent>());
        AssertSettled(stack, requests: 2);
    }

    /// <summary>
    /// 上游 <c>:514</c>：每一批被认领的 next-step 输入，都要在<b>下一次 claim 之前</b>
    /// 以 <c>user/message</c> 落盘（按 seq 钉死三段先后）。
    /// </summary>
    [Fact]
    public async Task RecordsEachAdmittedNextStepBatchBeforeTheFollowingClaim()
    {
        var steering = new[]
        {
            Message("first steer"),
            Message("second steer"),
        };
        var stack = await StartDriverAsync(
            ToolCallScript("c1", "steer_next", "{}"),
            ToolCallScript("c2", "steer_next", "{}"),
            TextScript("done"));

        var execution = 0;
        RegisterTool(stack, "steer_next", (_, _) =>
        {
            var index = Interlocked.Increment(ref execution) - 1;
            if (index < steering.Length)
            {
                stack.Agent.Steer(steering[index]);
            }

            return Task.FromResult<object?>("");
        });

        await SendAsync(stack, "go");

        // 正对照：两次 steer 真的发生在两趟工具执行里。
        Assert.Equal(2, Volatile.Read(ref execution));

        var events = stack.Session.SnapshotEvents().ToList();
        // 上游 `target === 'next-step' && outcome !== 'canceled' && removedCount > 0`。
        var claims = events.OfType<AgentInboxSplicedEvent>()
            .Where(splice => splice.Target.Value == InboxTarget.NextStepValue
                && !splice.Canceled
                && (splice.RemovedCount ?? 0) > 0)
            .ToList();
        Assert.Equal(2, claims.Count);

        for (var index = 0; index < steering.Length; index++)
        {
            var claim = claims[index];
            var admitted = events.OfType<UserMessageEvent>()
                .FirstOrDefault(entry => entry.Message.Id == steering[index].Id);
            Assert.NotNull(admitted);

            // 上游 `expect(admitted.seq).toBeGreaterThan(claim.seq)`。
            Assert.True(admitted!.Seq.Value > claim.Seq.Value);
            // 上游 `expect(admitted.seq).toBeLessThan(nextClaim.seq)`。
            if (index + 1 < claims.Count)
            {
                Assert.True(admitted.Seq.Value < claims[index + 1].Seq.Value);
            }
        }

        // 补格：两趟工具各落一条结果、三请求、completed 收口、Idle。
        Assert.Equal(2, events.OfType<ToolResultEvent>().Count());
        AssertSettled(stack, requests: 3);
    }

    /// <summary>
    /// 上游 <c>:844</c>：<c>step/start</c> 的 <c>session/event</c> 观察者触发时，
    /// 该事件<b>已经</b>在 <c>snapshotEvents()</c> 里，而且是最后一条。
    /// </summary>
    [Fact]
    public async Task StepStartIsVisibleInTheSnapshotWhenItsObserverFires()
    {
        var stack = await StartDriverAsync(TextScript("done"));

        var observed = new List<(long Turn, long Step, string Last, bool Saw)>();
        _ = stack.Ctx.On(SessionStore.EventEvent, args =>
        {
            if (!ReferenceEquals(args[0], stack.Session))
            {
                return null;
            }

            if (args[1] is StepStartEvent start)
            {
                // ⚠️ 必须在监听器**内部**读快照：提交之后才通知观察者，
                // 于是这一刻快照里已经有这条 step/start，且它是最后一条。
                var snapshot = stack.Session.SnapshotEvents().ToList();
                observed.Add((
                    start.Turn,
                    start.Step,
                    snapshot[^1].Type,
                    snapshot.Any(entry => entry is StepStartEvent seen
                        && seen.Turn == start.Turn && seen.Step == start.Step)));
            }

            return null;
        });

        await SendAsync(stack, "go");

        // 上游 `expect(observed).toHaveLength(1)` + `toMatchObject({...})`。
        Assert.Single(observed);
        Assert.Equal(1L, observed[0].Turn);
        Assert.Equal(1L, observed[0].Step);
        Assert.Equal(SessionEventTypes.StepStart, observed[0].Last);
        Assert.True(observed[0].Saw);

        // 补格：整趟只开了一步、请求恰好一次、completed 收口、Idle。
        Assert.Single(stack.Session.SnapshotEvents().OfType<StepStartEvent>());
        AssertSettled(stack, requests: 1);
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
