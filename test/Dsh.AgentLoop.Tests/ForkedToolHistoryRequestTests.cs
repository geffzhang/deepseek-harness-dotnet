namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;

/// <summary>
/// fork 切口上的工具结果补给如何抵达下一趟模型请求（上游
/// <c>packages/core/agent-loop/tests/contract-regressions.spec.ts</c> 的
/// <c>describe('forked tool history reaches the next model request')</c>
/// <c>:674</c> 的 <c>it.each</c> 五档）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：第十次「旧判断被证伪后回头重判它压住的其它族」。</b>
/// §292 把 <c>:674</c> 写成「另一族，需单独逐档判重，不并入本片」；
/// 按 §198 逐格核才发现它根本不是「凑不成一族」——一条 <c>it.each</c>
/// 五档 × 每组七格断言，判据单位是观察点而不是 <c>it</c> 行数（§291 先例）。
/// 离线形状确实已被 <c>SessionForkSeedTests.Build_*</c>／
/// <c>SessionRepairTests.OpenTurnClosers_*</c> 判过，但
/// <b>「拿 child seed 起一个活代理，看它的请求里工具结果逐字是什么」</b>
/// 这条入口在 <c>Dsh.AgentLoop.Tests</c> 里零命中：§292 的
/// <c>SeededTurnNumberingTests</c> 只判回合号／合成 closer／头理由，
/// <c>ToolCallSchedulerTests.DerivedHistoryPairsCallsInModelOrderRegardlessOfToolCallLogInterleaving</c>
/// 判的是调度器直接喂进去的派生历史，<c>StepStreamingTests</c> 判单条工具结果载荷，
/// 都不经过 <c>SessionForkSeed.Build</c> → <c>SessionStore.Create(seed)</c> →
/// <c>ReactLoopAgent.BuildRequest</c> 这一条链 ⇒ <b>「单元判据 ≠ 入口判据」第四例</b>。
/// </para>
/// <para>
/// <b>形状差（写明等价物、改钉等价后果、不新增号）：</b>
/// 上游 <c>toolCallResponse('call-first','first',{})</c> ＋
/// <c>toolCallResponse('call-second','second',{})</c> ⇒ 本仓同一趟里两个
/// <c>ToolCallBlock</c>（块下标 0／1）＋ <c>ToolCallsFinish.Instance</c>；
/// <c>defineContentToolFixture</c> ⇒ <c>DefineTool.Create</c>（按作者 schema
/// 校验实参，故参数写合法形状 <c>{}</c>，是夹具写法差不是产品差，§256 同款）；
/// <c>ctx.sessions.fork(parent.session, boundary.seq, ...)</c> ⇒
/// <c>SessionForkSeed.Build(source, boundary)</c>；
/// <c>ctx.agents.create({seed, inheritedEventCount, meta})</c> ⇒
/// <c>SessionStore.Create(caller, id, new CreateSessionOptions { Seed = seed })</c>
/// ＋ 同一个 <c>LlmRuntime</c>／<c>ScriptedAdapter</c> 上的第二个
/// <c>ReactLoopAgent</c>（上游 <c>adapter.requests</c> 也正是同一个适配器累加）；
/// <c>child.firstLiveSeq</c> ⇒ <c>SessionEndSeedEvent</c> 标记之后的那一段；
/// <c>waitForIdle</c> ⇒ <c>WhenIdleAsync()</c>；
/// <c>expectPairedTools</c> ⇒ <c>AssertPairedTools</c>（同一套 pending 集合机）；
/// <c>toEqual</c> 深比较 ⇒ <c>Shape</c> 把消息逐字段压到内容块一级再逐位比。
/// 五档按观察点拆成三条同族 <c>[Fact]</c>，<b>不虚增报数</b>（§289／§291 先例），
/// 每条都配独立正对照。
/// </para>
/// </remarks>
public sealed class ForkedToolHistoryRequestTests
{
    private static readonly (string Type, int Occurrence, int Missing, int StepEnds)[] Cuts =
    [
        (SessionEventTypes.AssistantMessage, 0, 2, 1),
        (SessionEventTypes.ToolCall, 0, 2, 1),
        (SessionEventTypes.ToolResult, 0, 1, 1),
        (SessionEventTypes.ToolResult, 1, 0, 1),
        (SessionEventTypes.StepEnd, 0, 0, 0),
    ];

    private static SessionId Sid(string value) => new(value);

    private static UserMessage Message(string text) =>
        Messages.CreateUserMessage([new TextBlock(text)]);

    /// <summary>装好的一套：parent 与 child 共用同一个上下文、投影注册表与适配器。</summary>
    private sealed record Stack(
        Context Ctx,
        SessionStore Store,
        SessionProjectionRegistry Projections,
        SystemPrompt Prompt,
        LlmRuntime Llm,
        ScriptedAdapter Adapter,
        ToolRuntime Tools,
        Session ParentSession,
        ReactLoopAgent ParentAgent);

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
        var tools = Assert.IsType<ToolRuntime>(ctx.Get<ToolRuntime>(ToolRuntime.ServiceName));

        var adapter = new ScriptedAdapter(
        [
            TwoCallsScript(),
            TextScript("parent complete"),
            TextScript("child complete"),
        ]);
        var llm = new LlmRuntime(ctx);
        _ = llm.RegisterAdapter(["mock"], adapter);

        // 显式传 caller：SessionStore.Enter 只给"已发布"的会话挂 publication（§255）。
        var session = store.Create(ctx, Sid("paired-parent"));
        var agent = new ReactLoopAgent(
            ctx,
            session.Id,
            new AgentOptions { Provider = "mock", Model = "mock" },
            session,
            projections,
            new AgentLoopConfig(),
            llm,
            prompt);
        return new Stack(ctx, store, projections, prompt, llm, adapter, tools, session, agent);
    }

    /// <summary>上游 <c>toolCallResponse(id, name, args)</c> 的等价物（§256／§260 同形）。</summary>
    private static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> TwoCallsScript() =>
        Chunks(
            new BlockStartChunk(0, "tool-call"),
            new ToolCallDeltaChunk(0, new ToolCallId("call-first"), "first", "{}"),
            new BlockEndChunk(0, new ToolCallBlock(new ToolCallId("call-first"), "first", "{}")),
            new BlockStartChunk(1, "tool-call"),
            new ToolCallDeltaChunk(1, new ToolCallId("call-second"), "second", "{}"),
            new BlockEndChunk(1, new ToolCallBlock(new ToolCallId("call-second"), "second", "{}")),
            new UsageChunk(new TokenUsage(5, 5)),
            new FinishChunk(ToolCallsFinish.Instance));

    /// <summary>上游 <c>textResponse(text)</c> 的等价物。</summary>
    private static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> TextScript(string text) =>
        Chunks(
            new BlockStartChunk(0, "text"),
            new TextDeltaChunk(0, text),
            new BlockEndChunk(0, new TextBlock(text)),
            new FinishChunk(StopFinish.Instance));

    private static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> Chunks(
        params StreamChunk[] chunks) =>
        _ => ScriptedAdapter.Yield(chunks);

    /// <summary>上游两个 <c>defineContentToolFixture</c>：执行时按名字记一次。</summary>
    private static void RegisterTools(Stack stack, List<string> executions)
    {
        foreach (var name in new[] { "first", "second" })
        {
            var captured = name;
            _ = stack.Tools.Register(DefineTool.Create(new DefineToolOptions
            {
                Name = captured,
                Description = string.Empty,
                Parameters = new Dictionary<string, object?>(StringComparer.Ordinal),
                Output = new ToolOutputSpec(
                    new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" },
                    (_, value) => [new TextBlock(value as string ?? string.Empty)]),
                Execute = (_, _) =>
                {
                    lock (executions)
                    {
                        executions.Add(captured);
                    }

                    return Task.FromResult<object?>(captured + " result");
                },
            }), stack.Ctx);
        }
    }

    private static async Task<List<SessionEvent>> RunParentAsync(Stack stack)
    {
        stack.ParentAgent.Followup(Message("run both tools"));
        await stack.ParentAgent.WhenIdleAsync();
        return [.. stack.ParentSession.SnapshotEvents()];
    }

    /// <summary>按上游 <c>source.filter(e =&gt; e.type === type)[occurrence]</c> 取切点。</summary>
    private static SessionSeq CutOf(IReadOnlyList<SessionEvent> source, string type, int occurrence) =>
        source.Where(entry => entry.Type == type).ElementAt(occurrence).Seq;

    /// <summary>造 fork seed，并在同一个适配器上起第二个活代理跑到收敛。</summary>
    private static async Task<(IReadOnlyList<SessionEvent> Seed, SessionSeq Boundary, Session Child, GenerateOptions Request)> ForkAsync(
        Stack stack,
        IReadOnlyList<SessionEvent> source,
        string type,
        int occurrence,
        int index)
    {
        var boundary = CutOf(source, type, occurrence);
        var seed = SessionForkSeed.Build(source, boundary);
        var child = stack.Store.Create(
            stack.Ctx,
            Sid("paired-child-" + index),
            new CreateSessionOptions { Seed = seed });
        var agent = new ReactLoopAgent(
            stack.Ctx,
            child.Id,
            new AgentOptions { Provider = "mock", Model = "mock" },
            child,
            stack.Projections,
            new AgentLoopConfig(),
            stack.Llm,
            stack.Prompt);
        agent.Followup(Message("continue this branch"));
        await agent.WhenIdleAsync();
        Assert.Equal(AgentStatus.Idle, agent.Status);
        return (seed, boundary, child, stack.Adapter.Requests[2]);
    }

    /// <summary>marker 之后的那一段合成关闭事件。</summary>
    private static List<SessionEvent> Closers(IReadOnlyList<SessionEvent> seed)
    {
        var marker = Array.FindIndex([.. seed], entry => entry is SessionEndSeedEvent);
        Assert.True(marker >= 0, "fork seed 没有继承切点标记");
        return [.. seed.Skip(marker + 1)];
    }

    /// <summary>
    /// <c>toEqual</c> 深比较 ⇒ 逐字段压到内容块一级的字符串：
    /// 角色／callId／来源／isError／每个块，少一项都会让「两条结果调序」假绿。
    /// </summary>
    private static string Shape(IRequestMessage message) =>
        string.Join("|", new[] { message.Role }
            .Concat(message is ToolResultMessage tool
                ? ["call:" + tool.ToolCallId.Value, "src:" + tool.Source.Kind, "error:" + tool.IsError]
                : [])
            .Concat(message.Content.Select(block =>
                block is TextBlock text ? "text:" + text.Text : block.Type)));

    /// <summary>上游 <c>expectPairedTools</c>：pending 集合严格配对，末尾必须为空。</summary>
    private static void AssertPairedTools(IReadOnlyList<IRequestMessage> messages)
    {
        var pending = new HashSet<ToolCallId>();
        foreach (var message in messages)
        {
            if (pending.Count > 0)
            {
                Assert.Equal(MessageRoles.Tool, message.Role);
            }

            if (message is ToolResultMessage tool)
            {
                Assert.Equal("tool", tool.Source.Kind);
                Assert.True(pending.Remove(tool.ToolCallId), $"orphan tool result {tool.ToolCallId.Value}");
                continue;
            }

            foreach (var block in message.Content.OfType<ToolCallBlock>())
            {
                Assert.False(pending.Contains(block.Id), $"duplicate tool call {block.Id.Value}");
                _ = pending.Add(block.Id);
            }
        }

        Assert.Empty(pending);
    }

    private static List<string> ToolShapes(GenerateOptions request) =>
        [.. request.Messages.Where(entry => entry.Role == MessageRoles.Tool).Select(Shape)];

    /// <summary>一次完整的「parent 双工具回合 → fork → child 续跑」。</summary>
    private static async Task<(Stack Stack, List<string> Executions, List<SessionEvent> Source)> ParentAsync()
    {
        var stack = await StartAsync();
        var executions = new List<string>();
        RegisterTools(stack, executions);
        var source = await RunParentAsync(stack);
        Assert.Equal(2, source.Count(entry => entry.Type == SessionEventTypes.ToolResult));
        Assert.Equal(
            ["call-first", "call-second"],
            [.. source.OfType<ToolResultEvent>().Select(entry => entry.Message.ToolCallId.Value)]);
        return (stack, executions, source);
    }

    /// <summary>
    /// 上游前半：每一个切点上，child 请求里的 tool 消息逐字等于
    /// 「继承前缀里的结果 ＋ 合成结果」，且两条 callId 严格按模型顺序。
    /// </summary>
    [Fact]
    public async Task EveryForkCutCarriesInheritedAndSynthesizedResultsVerbatimIntoTheChildRequest()
    {
        var index = 0;
        foreach (var (type, occurrence, missing, _) in Cuts)
        {
            var (stack, _, source) = await ParentAsync();
            var (seed, _, _, childRequest) = await ForkAsync(stack, source, type, occurrence, index++);

            var closers = Closers(seed);
            Assert.Equal(missing, closers.Count(entry => entry.Type == SessionEventTypes.ToolResult));

            // 正对照：seed 里确实有期望的那一批结果，不是空列表对空列表。
            var expected = seed.OfType<ToolResultEvent>().Select(entry => Shape(entry.Message)).ToList();
            Assert.Equal(2, expected.Count);
            Assert.Equal(expected, ToolShapes(childRequest));
            Assert.Equal(
                ["call-first", "call-second"],
                [.. seed.OfType<ToolResultEvent>().Select(entry => entry.Message.ToolCallId.Value)]);
            AssertPairedTools(childRequest.Messages);
        }
    }

    /// <summary>
    /// 上游中段：五档切点各自补给 <c>missing</c> 条合成结果、按需补一条
    /// <c>step/end</c>、末条一定是 <c>forked</c> 终局，且合成文案逐字可辨。
    /// </summary>
    [Fact]
    public async Task EachForkCutClosesTheOpenTurnWithExactlyTheMissingResults()
    {
        var index = 0;
        foreach (var (type, occurrence, missing, stepEnds) in Cuts)
        {
            var (stack, _, source) = await ParentAsync();
            var (seed, _, _, childRequest) = await ForkAsync(stack, source, type, occurrence, index++);

            var closers = Closers(seed);
            Assert.Equal(missing, closers.Count(entry => entry.Type == SessionEventTypes.ToolResult));
            Assert.Equal(stepEnds, closers.Count(entry => entry.Type == SessionEventTypes.StepEnd));
            var end = Assert.IsType<TurnEndEvent>(closers[^1]);
            Assert.IsType<ForkedTurnEnd>(end.Reason);
            foreach (var result in closers.OfType<ToolResultEvent>())
            {
                var text = Assert.IsType<TextBlock>(Assert.Single(result.Message.Content));
                Assert.Contains("The parent session may have", text.Text);
            }

            // 正对照：不管切在哪一档，child 的请求历史都恰好两条 tool 结果且严格配对。
            Assert.Equal(2, ToolShapes(childRequest).Count);
            AssertPairedTools(childRequest.Messages);
        }
    }

    /// <summary>
    /// 上游后半：fork 不回写 parent、不许重跑工具、parent 第二趟与 child 各
    /// 有一套严格配对的历史、末条派生消息逐字是 <c>child complete</c>；
    /// 剔除 <c>call-second</c> 的结果之后配对必须失败（否定断言的正对照）。
    /// </summary>
    [Fact]
    public async Task AForkDoesNotRerunToolsOrMutateTheParentAndTheChildReplyIsVerbatim()
    {
        var (stack, executions, source) = await ParentAsync();
        Assert.Equal(["first", "second"], executions);

        var (seed, _, child, childRequest) = await ForkAsync(
            stack, source, SessionEventTypes.ToolCall, 0, 0);

        // parent 日志一字未动：合成结果只落在 seed 里。
        var after = stack.ParentSession.SnapshotEvents().ToList();
        Assert.Equal(source.Count, after.Count);
        Assert.Equal(
            source.Select(entry => entry.Type),
            after.Select(entry => entry.Type));
        Assert.Equal(2, after.Count(entry => entry.Type == SessionEventTypes.ToolResult));
        // 切在第一条 tool/call 上：继承前缀里一条结果都没有，两个调用全靠合成补齐。
        Assert.Equal(0, seed.TakeWhile(entry => entry is not SessionEndSeedEvent)
            .Count(entry => entry.Type == SessionEventTypes.ToolResult));
        Assert.Equal(2, Closers(seed).Count(entry => entry.Type == SessionEventTypes.ToolResult));
        Assert.Equal(2, seed.Count(entry => entry.Type == SessionEventTypes.ToolResult));

        // child 没有重跑工具；parent 两趟 + child 一趟，没有多余请求。
        Assert.Equal(["first", "second"], executions);
        Assert.Equal(3, stack.Adapter.Requests.Count);
        AssertPairedTools(stack.Adapter.Requests[1].Messages);
        AssertPairedTools(childRequest.Messages);

        // 否定断言的正对照：少一条结果，pending 集合收不了口。
        Assert.ThrowsAny<Exception>(() => AssertPairedTools(
            [.. childRequest.Messages.Where(entry =>
                entry is not ToolResultMessage tool
                || tool.ToolCallId.Value != "call-second")]));

        var reply = child.DeriveMessages()[^1];
        Assert.Equal("assistant|text:child complete", Shape(reply));
        Assert.Equal(AgentStatus.Idle, stack.ParentAgent.Status); // parent 也没被 fork 弄坏（正对照）
    }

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
