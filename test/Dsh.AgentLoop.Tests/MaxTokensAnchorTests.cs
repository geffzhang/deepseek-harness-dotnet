namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;

/// <summary>
/// 一次没有可见内容的模型调用，仍要在耐久日志里留下一个锚；撞上限的那一步还要把
/// 不安全的工具调用丢掉（上游 <c>loop.spec.ts</c> 的 <c>:1530</c>／<c>:1583</c>／
/// <c>:1630</c>／<c>:1665</c>，四条一比一）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这四条是同一个规则的两个观察面。</b> 上游的注释说得很直白：<i>"Empty content still
/// needs an assistant/message to carry usage; derivation skips that host so it does not create
/// a spurious assistant turn"</i>、<i>"The truncated tool call is dropped from durable content,
/// while the successful provider call still needs an exact replay anchor"</i>。所以判据必须
/// 同时钉住三件事：① 日志里**有** <c>assistant/message</c>（哪怕内容是空的、哪怕没有用量）；
/// ② 派生历史里**没有**那个凭空多出来的助手回合；③ 被丢掉的块连同它的重放元数据一起丢。
/// 只判其中一件，另外两件可以各自单独坏掉而全绿。
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复。</b> <c>Dsh.Ai.Tests/BlockAssemblerTests.cs</c> 的
/// <c>ReplayState_WhenTruncationDropsABlock_ShouldPruneTheEntryAtTheSamePosition</c> 直接喂
/// <c>BlockAssembler</c> 再读它的 getter——它证明的是**装配器**算对了，不是这个算出来的值
/// 会不会真的落到会话日志、会不会真的跟着下一次请求发给 provider。本片四条全部经整条循环
/// 观察（<c>Followup</c> ＋ <c>WhenIdleAsync</c> ＋ <c>SnapshotEvents</c> ＋ <c>DeriveMessages</c>
/// ＋ <c>Requests[1]</c>），钉的是**接缝**。同理 <c>StepStreamingTests</c> 的
/// <c>DropsAHalfStreamedToolCallAndKeepsTheCompletedTextBeforeIt</c> 是 <c>cancel.spec.ts:664</c>
/// 的**中断**路径（<c>InterruptedBlocks</c>），本片的 <c>:1665</c> 是 **max-tokens** 路径
/// （<c>Blocks</c>），两道分支互不等价；<c>SurfacesMaxTokensAsTheTurnEndReason</c> 那三条只判
/// <c>turn/end</c> 的原因，一条都不读 <c>assistant/message</c> 的内容与来源。
/// </para>
/// <para>
/// <b>上游盲区／形状差异，逐格写明：</b> ① 上游用 <c>deriveMessages().slice(1)</c> 跳过系统
/// 提示词，本仓派生历史第 0 格同样是表面节点 0，所以对应 <c>DeriveMessages()[1..]</c>；
/// ② 上游 <c>expect(assistant.sourceEventSeqs).toBeUndefined()</c> 在本仓**类型上就没有这一格**
/// （<c>AssistantMessageEvent</c> 只继承 <c>SurfaceSessionEvent</c>），照 §237 的写法用反射判
/// 类型而不是用 <c>is</c>——后者会被编译器判成恒假（<c>CS0184</c>），而"写不出这一格"正是
/// 要钉住的事实；③ 上游 <c>replayState.response</c> 是一个对象，本仓只判 <c>blocks</c> 那一格
/// （上游这四条也只判 <c>blocks</c>），<c>Response</c> 用标量占位，是测试写法等价物、不是行为差异；
/// ④ 上游 <c>toMatchObject</c> 的 <c>id: expect.any(String)</c> 在本仓 <c>Message</c> 的相等性是
/// 引用级 ⇒ 逐字段压到内容块一级（<c>SessionTests.AssertSameEventData</c> 的同一条写法）。
/// </para>
/// <para>
/// <b>⚠️ 判据补格（上游没判的那一半）：</b> <c>:1530</c> 只写 <c>expect(executions).toBe(0)</c>，
/// 而"工具根本没注册上"也会让它绿。T1 在**同一套夹具写法**上另起一个正常 <c>tool-calls</c>
/// 的对照，先证明那个 <c>echo</c> 真的跑得起来（<c>executions == 1</c>），再判 max-tokens 那一步
/// 是 0；没有这一步，整条否定断言是死的。
/// </para>
/// </remarks>
public sealed class MaxTokensAnchorTests
{
    private static SessionId Sid(string value) => new(value);

    private static UserMessage Message(string text) =>
        Messages.CreateUserMessage([new TextBlock(text)]);

    /// <summary>装好的驱动器与它那一套服务。</summary>
    /// <param name="Ctx">上下文。</param>
    /// <param name="Agent">驱动器。</param>
    /// <param name="Session">它驱动的会话。</param>
    /// <param name="Adapter">脚本化适配器（挂在 <c>mock</c> 路由上）。</param>
    /// <param name="Tools">工具运行时。</param>
    private sealed record Stack(
        Context Ctx,
        ReactLoopAgent Agent,
        Session Session,
        ScriptedAdapter Adapter,
        ToolRuntime Tools);

    private static async Task<Stack> StartAsync(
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

        var session = store.Create(id: Sid("anchor"));
        var agent = new ReactLoopAgent(
            ctx,
            session.Id,
            new AgentOptions { Provider = "mock", Model = "mock" },
            session,
            projections,
            new AgentLoopConfig(),
            llm,
            prompt);

        return new Stack(ctx, agent, session, adapter, tools);
    }

    /// <summary>唤醒一次，并等它收敛。</summary>
    /// <param name="stack">那一套。</param>
    /// <param name="text">这一趟说的话。</param>
    private static async Task SendAsync(Stack stack, string text)
    {
        stack.Agent.Followup(Message(text));
        await stack.Agent.WhenIdleAsync();
    }

    /// <summary>日志里所有事件的类型（按落盘顺序）。</summary>
    /// <param name="session">会话。</param>
    /// <returns>类型序列。</returns>
    private static List<string> Types(Session session) =>
        session.SnapshotEvents().Select(entry => entry.Type).ToList();

    /// <summary>日志里所有回合结束的原因。</summary>
    /// <param name="session">会话。</param>
    /// <returns>原因序列。</returns>
    private static List<TurnEndReason> Endings(Session session) =>
        session.SnapshotEvents().OfType<TurnEndEvent>().Select(entry => entry.Reason).ToList();

    /// <summary>注册上游那个 <c>echo</c> 工具；每次真的执行就通知一次。</summary>
    /// <param name="stack">那一套。</param>
    /// <param name="onExecute">执行时的回调。</param>
    private static void RegisterEcho(Stack stack, Action onExecute) =>
        _ = stack.Tools.Register(
            DefineTool.Create(new DefineToolOptions
            {
                Name = "echo",
                Description = string.Empty,
                Parameters = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["text"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" },
                },
                Output = new ToolOutputSpec(
                    new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" },
                    (_, value) => [new TextBlock(value as string ?? string.Empty)]),
                Execute = (_, _) =>
                {
                    onExecute();
                    return Task.FromResult<object?>("should not run");
                },
            }),
            stack.Ctx);

    /// <summary>上游 <c>loop.spec.ts:1530</c>：撞上限的那一步不派发工具调用。</summary>
    /// <remarks>
    /// <b>五格一起判，因为四格都能单独错。</b> ① 工具一次都没执行（配正对照）；② 日志里没有
    /// <c>tool/call</c>；③ 派生历史只有用户消息；④ <c>turn/end</c> 是 <c>max-tokens</c>；
    /// ⑤ 空内容仍有一条 <c>assistant/message</c> 承载用量（上游 <c>toMatchObject</c> 的
    /// <c>turn: 1</c>／<c>step: 1</c>／<c>content: []</c>／<c>usage</c>／<c>source</c>）。
    /// 只判 ① 和 ④ 时，"把被截断的调用也写进耐用消息"照样全绿。
    /// </remarks>
    [Fact]
    public async Task DoesNotDispatchToolCallsFromAMaxTokensTruncatedStep()
    {
        var stack = await StartAsync(Chunks(
            new BlockStartChunk(0, "tool-call"),
            new ToolCallDeltaChunk(0, new ToolCallId("c1"), "echo", """{"text":"x"}"""),
            new BlockEndChunk(0, new ToolCallBlock(new ToolCallId("c1"), "echo", """{"text":"x"}""")),
            new UsageChunk(new TokenUsage(10, 5)),
            new FinishChunk(MaxTokensFinish.Instance)));

        var executions = 0;
        RegisterEcho(stack, () => executions++);

        await SendAsync(stack, "go");

        Assert.Equal(0, executions);
        Assert.DoesNotContain(SessionEventTypes.ToolCall, Types(stack.Session));
        Assert.Equal([new MaxTokensTurnEnd()], Endings(stack.Session));

        var derived = stack.Session.DeriveMessages();
        Assert.Equal(2, derived.Count());
        Assert.Equal(MessageRoles.User, derived.ElementAt(1).Role);
        Assert.Equal([new TextBlock("go")], derived.ElementAt(1).Content);
        Assert.IsType<UserMessageSource>(derived.ElementAt(1).Source);

        var message = Assert.Single(
            stack.Session.SnapshotEvents().OfType<AssistantMessageEvent>());
        Assert.Equal(1, message.Turn);
        Assert.Equal(1, message.Step);
        Assert.Empty(message.Message.Content);
        var source = Assert.IsType<ModelMessageSource>(message.Message.Source);
        Assert.Equal("mock", source.Provider);
        Assert.Equal("mock", source.Model);
        Assert.Equal(new TokenUsage(10, 5), message.Usage);

        // 判据补格：同一个 echo 在一次正常的 tool-calls 结束里确实会执行。
        // 少了这一格，"注册根本没生效"会让上面那个 0 绿得有理。
        var controlExecutions = 0;
        var control = await StartAsync(Chunks(
            new BlockStartChunk(0, "tool-call"),
            new ToolCallDeltaChunk(0, new ToolCallId("c1"), "echo", """{"text":"x"}"""),
            new BlockEndChunk(0, new ToolCallBlock(new ToolCallId("c1"), "echo", """{"text":"x"}""")),
            new UsageChunk(new TokenUsage(10, 5)),
            new FinishChunk(ToolCallsFinish.Instance)),
            Chunks(
                new BlockStartChunk(0, "text"),
                new TextDeltaChunk(0, "done"),
                new BlockEndChunk(0, new TextBlock("done")),
                new FinishChunk(StopFinish.Instance)));
        RegisterEcho(control, () => controlExecutions++);
        await SendAsync(control, "go");
        Assert.Equal(1, controlExecutions);
    }

    /// <summary>上游 <c>loop.spec.ts:1583</c>：撞上限且没有用量时，仍补一条空的完成锚。</summary>
    /// <remarks>
    /// 上游那句注释是这一片的落点：<i>"The truncated tool call is dropped from durable content,
    /// while the successful provider call still needs an exact replay anchor"</i>。所以"日志里
    /// 没有助手消息"和"派生历史里多出一个空助手回合"是两种独立的错法，要各自钉住。
    /// </remarks>
    [Fact]
    public async Task AppendsAnEmptyCompletionAnchorForAMaxTokensStepWithoutUsage()
    {
        var stack = await StartAsync(Chunks(
            new BlockStartChunk(0, "tool-call"),
            new ToolCallDeltaChunk(0, new ToolCallId("c1"), "echo", """{"text":"x"}"""),
            new BlockEndChunk(0, new ToolCallBlock(new ToolCallId("c1"), "echo", """{"text":"x"}""")),
            new FinishChunk(MaxTokensFinish.Instance)));
        RegisterEcho(stack, () => { });

        await SendAsync(stack, "go");

        Assert.Equal([new MaxTokensTurnEnd()], Endings(stack.Session));

        var assistant = Assert.Single(
            stack.Session.SnapshotEvents().OfType<AssistantMessageEvent>());
        Assert.Equal(1, assistant.Turn);
        Assert.Equal(1, assistant.Step);
        Assert.Empty(assistant.Message.Content);
        var source = Assert.IsType<ModelMessageSource>(assistant.Message.Source);
        Assert.Equal("mock", source.Provider);
        Assert.Equal("mock", source.Model);

        // 上游 `expect(assistant.sourceEventSeqs).toBeUndefined()` 的本仓等价物。
        Assert.False(typeof(CitingSurfaceSessionEvent).IsAssignableFrom(typeof(AssistantMessageEvent)));

        // 上游 `stream.length` 的 `toBeGreaterThan(0)`：锚必须带着这次尝试的精确流，
        // 否则"重放消费者"无从知道这次成功调用真的发生过。
        Assert.True(assistant.Stream.Count > 0);

        var derived = stack.Session.DeriveMessages();
        Assert.Equal(2, derived.Count());
        Assert.Equal(MessageRoles.User, derived.ElementAt(1).Role);
        Assert.Equal([new TextBlock("go")], derived.ElementAt(1).Content);
        Assert.IsType<UserMessageSource>(derived.ElementAt(1).Source);
    }

    /// <summary>上游 <c>loop.spec.ts:1630</c>：正常 stop、没有用量时，同样要补空完成锚。</summary>
    /// <remarks>
    /// 与 T2 的分界是**结束原因**：一个撞上限、一个干净收尾。上游注释
    /// <i>"A clean content-less call stays absent from derived messages but remains a durable
    /// successful-call boundary for replay consumers"</i>；只判 T2 会让"正常 stop 退化成一次
    /// <c>assistant/attempt</c>"这种错法全绿。上游把 <c>stream.length</c> 钉成 <c>toBe(1)</c>
    /// ——只有一条 <c>finish</c> chunk，多一条少一条都是别的形状。
    /// </remarks>
    [Fact]
    public async Task AppendsAnEmptyCompletionAnchorForANormalStopWithoutUsage()
    {
        var stack = await StartAsync(Chunks(new FinishChunk(StopFinish.Instance)));

        await SendAsync(stack, "go");

        Assert.Equal([new CompletedTurnEnd()], Endings(stack.Session));

        var assistant = Assert.Single(
            stack.Session.SnapshotEvents().OfType<AssistantMessageEvent>());
        Assert.Equal(1, assistant.Turn);
        Assert.Equal(1, assistant.Step);
        Assert.Empty(assistant.Message.Content);
        var source = Assert.IsType<ModelMessageSource>(assistant.Message.Source);
        Assert.Equal("mock", source.Provider);
        Assert.Equal("mock", source.Model);
        Assert.False(typeof(CitingSurfaceSessionEvent).IsAssignableFrom(typeof(AssistantMessageEvent)));

        // 上游 `stream.length` 的 `toBe(1)`：只有一条 `finish` chunk。
        // xUnit2013 要求用 Assert.Single 表达"恰好一条"，与上游字面量等价。
        Assert.Single(assistant.Stream);

        var derived = stack.Session.DeriveMessages();
        Assert.Equal(2, derived.Count());
        Assert.Equal(MessageRoles.User, derived.ElementAt(1).Role);
        Assert.Equal([new TextBlock("go")], derived.ElementAt(1).Content);
        Assert.IsType<UserMessageSource>(derived.ElementAt(1).Source);
    }

    /// <summary>上游 <c>loop.spec.ts:1665</c>：留着安全的文本，丢掉截断的调用，并同步剪掉它的重放元数据。</summary>
    /// <remarks>
    /// <b>四个观察面缺一不可。</b> ① 日志里没有 <c>tool/call</c>；② 下一次请求里那条助手消息的
    /// <c>replayState.blocks</c> 只剩 <c>['text-meta']</c>（上游逐字），否则 provider 会拿着
    /// 一条已经被丢掉的块的元数据去重放；③ 派生历史逐字四条（<c>go</c>／<c>partial text</c>／
    /// <c>continue</c>／<c>continued</c>），证明"安全的文本"留下了、被截断的调用没有变成一条
    /// 配不上结果的 <c>tool-call</c>；④ 两次模型调用真的发生过。
    /// <c>BlockAssemblerTests</c> 只判装配器的 getter，一处都不碰这四个面。
    /// </remarks>
    [Fact]
    public async Task KeepsSafeMaxTokensContentWhileDroppingTruncatedToolCalls()
    {
        var stack = await StartAsync(
            Chunks(
                new BlockStartChunk(0, "text"),
                new TextDeltaChunk(0, "partial text"),
                new BlockEndChunk(0, new TextBlock("partial text")),
                new BlockStartChunk(1, "tool-call"),
                new ToolCallDeltaChunk(1, new ToolCallId("c1"), "echo", "{\"text\""),
                new FinishChunk(
                    MaxTokensFinish.Instance,
                    new ReplayEnvelope("resp-1", ["text-meta", "tool-meta"]))),
            Chunks(
                new BlockStartChunk(0, "text"),
                new TextDeltaChunk(0, "continued"),
                new BlockEndChunk(0, new TextBlock("continued")),
                new UsageChunk(new TokenUsage(10, 9)),
                new FinishChunk(StopFinish.Instance)));

        await SendAsync(stack, "go");
        await SendAsync(stack, "continue");

        Assert.DoesNotContain(SessionEventTypes.ToolCall, Types(stack.Session));
        Assert.Equal(2, stack.Adapter.Requests.Count);

        // 上游 `adapter.requests[1]?.messages[2]?.source`：重放元数据必须与被丢掉的块
        // 同步剪枝，否则下一次请求带着一条模型从来没承认过的块。
        var replayed = stack.Adapter.Requests[1].Messages[2];
        var source = Assert.IsType<ModelMessageSource>(
            Assert.IsType<AssistantMessage>(replayed).Source);
        var envelope = Assert.IsType<ReplayEnvelope>(source.ReplayState);
        Assert.Equal(new object?[] { "text-meta" }, envelope.Blocks!);

        var derived = stack.Session.DeriveMessages();
        Assert.Equal(5, derived.Count());
        Assert.Equal(MessageRoles.User, derived.ElementAt(1).Role);
        Assert.Equal([new TextBlock("go")], derived.ElementAt(1).Content);
        Assert.Equal(MessageRoles.Assistant, derived.ElementAt(2).Role);
        Assert.Equal([new TextBlock("partial text")], derived.ElementAt(2).Content);
        Assert.Equal(MessageRoles.User, derived.ElementAt(3).Role);
        Assert.Equal([new TextBlock("continue")], derived.ElementAt(3).Content);
        Assert.Equal(MessageRoles.Assistant, derived.ElementAt(4).Role);
        Assert.Equal([new TextBlock("continued")], derived.ElementAt(4).Content);
    }

    /// <summary>给定一批 chunk，逐字照上游 <c>MockAdapter</c> 的流式脚本。</summary>
    /// <param name="chunks">这一趟要交付的 chunk。</param>
    /// <returns>适配器脚本的一趟。</returns>
    private static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> Chunks(
        params StreamChunk[] chunks) =>
        _ => ScriptedAdapter.Yield(chunks);

    /// <summary>逐次消费脚本的适配器（与 <c>StepStreamingTests.MockAdapter</c> 同形，独立一份以免改动既有 19 条判据）。</summary>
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

            await Task.CompletedTask.ConfigureAwait(false);
        }
    }
}
