namespace Dsh.AgentLoop.Tests;

using System.Runtime.CompilerServices;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;

/// <summary>
/// post-execute 把工具结果内容换掉之后，<c>tool/result</c> 的身份仍来自模型原始 call.id
/// （上游 <c>packages/core/agent-loop/tests/contract-regressions.spec.ts</c> 的
/// <c>describe('tool result call identity')</c> <c>:1239</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：第十七次「旧判断被证伪后回头重判它压住的其它族」。</b>
/// §299 推翻了同一批旧判（§296／§297／§298 的选片表）里的 <c>:206</c>／<c>:259</c>；
/// 按 §198 要回头重判那几句旧判<b>压住的同批剩余候选</b>。
/// <c>:750</c>（编译期 <c>switch</c> 窄化）、<c>:1043</c>（与 §294 同族）、
/// <c>:1137</c>（<c>BoundaryObserverContainmentTests</c> 的 step/start／turn/start／
/// turn/end 三观察点 ＋ §255 的 step/end 观察点已逐格判过 <c>boundaryCounts</c>／
/// <c>stepEndIdx &lt; turnEndIdx</c>／loop survives）复核后维持原判；
/// 但账本 34423／34805／34980／35170／35404 连写五次的
/// 「<c>:1239</c> 的 <c>ToolCallId</c> 已被 <c>ToolInterceptionContextsTests</c>／
/// <c>AbortedToolBatchContextsTests</c> 逐位判过」**说反了**：
/// </para>
/// <para>
/// ① 全仓 <c>test/Dsh.AgentLoop.Tests</c> 里
/// <c>PostToolDecision.AcceptContent</c> 的<b>第一个参数（替换内容）恒为 <c>null</c></b>
/// —— 所有既有判据走的都是「不换内容、只加 <c>additionalContexts</c>」；
/// 上游 <c>:1239</c> 的 <c>{kind:'accept', content:[{type:'text',text:'ok'}]}</c>
/// （注释逐字写着 <b>accept-with-replacement</b>）这条路径<b>零命中</b>。
/// ② 既有 <c>ToolResultEvent.Message.ToolCallId.Value</c> 的判据分别在
/// 中止批次（§261 T1/T2）、fork seed（§293）、拆解注入（§299 T1）、
/// 工具拦截 contexts（§260）与<b>直接喂调度器的假接缝</b>
/// （<c>ToolCallSchedulerTests</c> 的 <c>DeriveMessages().OfType&lt;ToolResultMessage&gt;()</c>），
/// 没有一条经过 <c>ToolRuntime.PostExecuteAsync</c> 的
/// <c>AcceptContent</c> 分支。③ 上游第二条断言
/// <c>deriveMessages().find(m =&gt; m.role === 'tool').toolCallId</c>
/// 在<b>派生历史里把结果与助手 tool-call 配对</b>，
/// 既有 <c>ForkedToolHistoryRequestTests.Shape</c> 只在 fork seed 的前缀重建里压过
/// <c>call:</c> 一格，从不判「替换内容之后仍按 <c>c1</c> 配对」。
/// 按 §291「只余一格 ≠ 凑不成一族」，一条 <c>it</c> 拆三条同族 <c>[Fact]</c>，
/// <b>不虚增报数</b>（§289／§291–§299 先例）。
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复，逐一点名：</b>
/// ① <c>AbortedToolBatchContextsTests.ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort</c>
/// 判的是取消路径的 <c>tool/result</c> callId，post-execute 只加 context、不换内容；
/// ② <c>ToolInterceptionContextsTests.AppendsEachCallsContextsOnlyAfterAllToolResults</c>
/// 判 contexts 落盘位置与 <c>["c1","c2"]</c> 顺序，不判替换；
/// ③ <c>ForkedToolHistoryRequestTests</c> 的 <c>Shape</c> 是 fork seed 前缀重建的
/// 逐字形状，工具结果来自 seed 而不是活循环；
/// ④ <c>ToolCallSchedulerTests</c> 是<b>直接喂调度器的假接缝</b>（§232 先例），
/// 不经过 <c>ReactLoopAgent.DispatchToolCallsAsync</c> → <c>ToolRuntime.PostExecuteAsync</c>
/// → <c>ToolCallScheduler.CommitResultAsync</c> → <c>Session.Append</c>；
/// ⑤ <c>NativeHookPluginWorkedExampleTests</c> 的 <c>AcceptContent</c>
/// 第一个参数也是 <c>null</c>（只附审计上下文）。
/// ⇒ 「callId 在正常／取消／fork 路径判过」≠「<b>内容被替换之后身份仍不丢</b>判过」。
/// </para>
/// <para>
/// <b>形状差（写明等价物、改钉等价后果、不新增号）：</b>
/// 上游 <c>{kind:'accept', content:[{type:'text',text:'ok'}]}</c> ⇒
/// <c>PostToolDecisions.Replace([new TextBlock("replaced")])</c>
/// （本仓 <c>AcceptContent</c> 的第一参数就是替换内容，逐字同义）；
/// <c>defineContentToolFixture</c> 不校验参数 schema ⇒
/// <c>DefineTool.Create</c> 写合法空 <c>{}</c>（§256／§261 同款夹具写法差）；
/// 监听器里的 <c>expect(exec.callId).toBe(ToolCallId('c1'))</c>
/// 是<b>死断言</b>（§198 五形之一：监听器内的 expect 不影响 <c>waitForIdle</c> 成败）
/// ⇒ 改钉「监听器载荷的 <c>ToolExecution.CallId</c>／<c>Name</c> 与落盘、
/// 派生三处逐字一致」并配正对照；
/// <c>resultEvent.data.message.source.callId</c> ⇒
/// <c>ToolResultEvent.Message.ToolCallId</c>（本仓 <c>ToolMessageSource</c> 由
/// <c>toolCallId</c> 构造，同一身份）；
/// <c>deriveMessages().at(-1)</c> ⇒ <c>DeriveMessages()[^1]</c>；
/// <c>JSON.stringify(...).toContain</c> 无等价物（<c>C295</c>）⇒ 改判派生消息类型与字段。
/// 均为夹具写法等价物／等价后果，<c>diff_register.py check</c> 不新增号。
/// </para>
/// <para>
/// <b>⚠️ 补格（上游没断过的那半）：</b> T1 补工具体／post-execute 各恰好 1 次、
/// <b>替换内容真的生效</b>（落盘内容块逐字 <c>replaced</c>，而工具体返回的是
/// <c>original</c>）、<c>IsError == false</c>、请求恰好两趟、Idle ——
/// 少了这些，「监听器根本没被挂上／替换没生效」也全绿（§261 第一轮 M4 实测）。
/// T2 补派生历史里 <c>AssistantMessage</c> 的 <c>ToolCallBlock.Id</c> 与
/// <c>ToolResultMessage.ToolCallId</c> 严格配对、第二趟请求里也有那条结果、
/// 末条派生消息逐字 <c>done</c>、<c>UserTexts == ['use tool']</c>、
/// <c>CompletedTurnEnd</c>。T3 补监听器恰好调用 1 次、
/// <c>step/start</c>／<c>step/end</c> 各<b>两条且 Step 坐标逐字 1、2</b>
/// （一次工具调用回合是一个回合两步，首跑写成各一条是错的、按实测改）、
/// <c>turn/start</c>／<c>turn/end</c> 各一条、
/// <b>请求文本里不含工具体原话 <c>original</c></b>、Idle。
/// <b>断言写在动作后果上；否定断言配正对照；成功／默认路径要走过。</b>
/// </para>
/// </remarks>
public sealed class ToolResultCallIdentityTests
{
    private static SessionId Sid(string value) => new(value);

    private static UserMessage Message(string text) =>
        Messages.CreateUserMessage([new TextBlock(text)]);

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

    /// <summary>监听器里那次执行的身份快照。</summary>
    /// <param name="CallId">调用 id。</param>
    /// <param name="Name">工具名。</param>
    private sealed record ExecutionIdentity(string CallId, string Name);

    /// <summary>装一整套驱动服务（与 §261／§299 同形）。</summary>
    /// <param name="script">逐次消费的模型脚本。</param>
    /// <returns>装好的一套。</returns>
    private static async Task<DriverStack> StartAsync(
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

        // ⚠️ 顺序不能换：ToolRuntime.Plugin 依赖 SystemPrompt 先在 ctx 上提供的服务（§299）。
        var prompt = new SystemPrompt(ctx, new SystemPromptConfig());
        await ctx.Plugin(ToolRuntime.Plugin).AwaitAsync();
        var tools = Assert.IsType<ToolRuntime>(ctx.Get<ToolRuntime>(ToolRuntime.ServiceName));
        var adapter = new ScriptedAdapter(script);
        var llm = new LlmRuntime(ctx);
        _ = llm.RegisterAdapter(["mock"], adapter);

        var session = store.Create(ctx, Sid("a-callid"));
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

    /// <summary>注册一个工具，并把监听器与计数器一起装好。</summary>
    /// <param name="stack">那一套。</param>
    /// <param name="identities">监听器看到的身份。</param>
    /// <param name="executions">工具体执行次数。</param>
    /// <param name="postCalls">post-execute 调用次数。</param>
    /// <returns>可等待的任务。</returns>
    private static async Task<DriverStack> MountAsync(
        DriverStack stack,
        List<ExecutionIdentity> identities,
        StrongBox<int> executions,
        StrongBox<int> postCalls)
    {
        _ = stack.Tools.Register(DefineTool.Create(new DefineToolOptions
        {
            Name = "echo",
            Description = string.Empty,
            Parameters = new Dictionary<string, object?>(StringComparer.Ordinal),
            Output = new ToolOutputSpec(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" },
                (_, value) => [new TextBlock(value as string ?? string.Empty)]),
            Execute = (_, _) =>
            {
                Interlocked.Increment(ref executions.Value);
                return Task.FromResult<object?>("original");
            },
        }), stack.Ctx);

        // 上游 `{kind:'accept', content:[{type:'text',text:'ok'}]}` 的等价物：
        // accept-with-replacement 只换模型读到的块，身份仍由 block.Id 决定。
        _ = stack.Ctx.On(ToolEvents.PostExecute, args =>
        {
            Interlocked.Increment(ref postCalls.Value);
            var execution = Assert.IsType<ToolExecution>(args[0]);
            lock (identities)
            {
                identities.Add(new ExecutionIdentity(execution.CallId.Value, execution.Name));
            }

            return PostToolDecisions.Replace([new TextBlock("replaced")]);
        });
        return await Task.FromResult(stack);
    }

    /// <summary>上游 <c>toolCallResponse(id, name, args)</c> 的等价物。</summary>
    /// <param name="id">调用 id。</param>
    /// <param name="name">工具名。</param>
    /// <returns>适配器脚本的一趟。</returns>
    private static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> ToolCallScript(
        string id,
        string name) =>
        Chunks(
            new BlockStartChunk(0, "tool-call"),
            new ToolCallDeltaChunk(0, new ToolCallId(id), name, "{}"),
            new BlockEndChunk(0, new ToolCallBlock(new ToolCallId(id), name, "{}")),
            new UsageChunk(new TokenUsage(10, 5)),
            new FinishChunk(ToolCallsFinish.Instance));

    /// <summary>上游 <c>textResponse(text)</c> 的等价物。</summary>
    /// <param name="text">这一趟说的话。</param>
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

    /// <summary>会话日志里所有用户消息的文本。</summary>
    /// <param name="session">会话。</param>
    /// <returns>按落盘顺序的文本。</returns>
    private static List<string> UserTexts(Session session) =>
        [.. session.SnapshotEvents().OfType<UserMessageEvent>()
            .Where(entry => entry.Message.Source.Kind == "user")
            .Select(entry => Assert.IsType<TextBlock>(Assert.Single(entry.Message.Content)).Text)];

    /// <summary>回合终局原因。</summary>
    /// <param name="session">会话。</param>
    /// <returns>按落盘顺序的终局。</returns>
    private static List<TurnEndReason> Endings(Session session) =>
        [.. session.SnapshotEvents().OfType<TurnEndEvent>().Select(entry => entry.Reason)];

    /// <summary>请求里所有文本块的内容（<c>JSON.stringify(...).toContain</c> 的等价物）。</summary>
    /// <param name="request">这次请求。</param>
    /// <returns>按消息顺序拼起来的文本。</returns>
    private static string RequestText(GenerateOptions request) =>
        string.Join(
            "|",
            request.Messages
                .SelectMany(message => message.Content.OfType<TextBlock>())
                .Select(block => block.Text));

    /// <summary>
    /// 上游第一格：内容被替换之后，落盘 <c>tool/result</c> 的 callId 仍是模型原始 <c>c1</c>。
    /// </summary>
    [Fact]
    public async Task AReplacedToolResultKeepsTheModelCallIdAndTheReplacementContent()
    {
        var stack = await StartAsync(ToolCallScript("c1", "echo"), TextScript("done"));
        var identities = new List<ExecutionIdentity>();
        var executions = new StrongBox<int>(0);
        var postCalls = new StrongBox<int>(0);
        await MountAsync(stack, identities, executions, postCalls);

        stack.Agent.Followup(Message("use tool"));
        await stack.Agent.WhenIdleAsync();

        // 正对照：工具体与 post-execute 真的各跑过一次，替换不是凭空来的。
        Assert.Equal(1, executions.Value);
        Assert.Equal(1, postCalls.Value);

        // 上游 `expect(resultEvent.data.message.source.callId).toBe(ToolCallId('c1'))`。
        var result = Assert.Single(stack.Session.SnapshotEvents().OfType<ToolResultEvent>());
        Assert.Equal("c1", result.Message.ToolCallId.Value);
        Assert.False(result.Message.IsError);

        // 补格：替换内容真的生效（工具体返回的是 `original`）。
        Assert.Equal([new TextBlock("replaced")], result.Message.Content);
        Assert.Equal(2, stack.Adapter.Requests.Count);
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>
    /// 上游第二格：派生历史与第二趟请求里，替换过的结果仍按 <c>c1</c> 与助手 tool-call 配对。
    /// </summary>
    [Fact]
    public async Task TheDerivedHistoryAndTheNextRequestPairTheReplacedResultWithTheOriginalCall()
    {
        var stack = await StartAsync(ToolCallScript("c1", "echo"), TextScript("done"));
        var identities = new List<ExecutionIdentity>();
        var executions = new StrongBox<int>(0);
        var postCalls = new StrongBox<int>(0);
        await MountAsync(stack, identities, executions, postCalls);

        stack.Agent.Followup(Message("use tool"));
        await stack.Agent.WhenIdleAsync();

        var derived = stack.Session.DeriveMessages();
        var toolResult = Assert.Single(derived.OfType<ToolResultMessage>());
        Assert.Equal(new ToolCallId("c1"), toolResult.ToolCallId);
        Assert.Equal([new TextBlock("replaced")], toolResult.Content);

        // 配对：派生历史里那条助手 tool-call 用的是同一个 id。
        var callIds = derived.OfType<AssistantMessage>()
            .SelectMany(message => message.Content.OfType<ToolCallBlock>())
            .Select(block => block.Id.Value)
            .ToList();
        Assert.Equal(["c1"], callIds);

        // 第二趟请求的历史里也带着这条结果，身份没被替换掉。
        Assert.Equal(2, stack.Adapter.Requests.Count);
        var sent = Assert.Single(stack.Adapter.Requests[1].Messages.OfType<ToolResultMessage>());
        Assert.Equal("c1", sent.ToolCallId.Value);
        Assert.Equal([new TextBlock("replaced")], sent.Content);

        // 补格：末条派生消息逐字 `done`、用户消息逐字、平衡终局、Idle。
        Assert.Equal(
            [new TextBlock("done")],
            Assert.IsType<AssistantMessage>(derived[^1]).Content);
        Assert.Equal(["use tool"], UserTexts(stack.Session));
        Assert.IsType<CompletedTurnEnd>(Assert.Single(Endings(stack.Session)));
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>
    /// 上游监听器内的死断言改成有牙齿的载荷检查：执行身份与落盘／派生三处逐字一致，
    /// 且替换前后内容确实不同、边界仍然平衡。
    /// </summary>
    [Fact]
    public async Task ThePostExecutePayloadCarriesTheUnchangedExecutionIdentity()
    {
        var stack = await StartAsync(ToolCallScript("c1", "echo"), TextScript("done"));
        var identities = new List<ExecutionIdentity>();
        var executions = new StrongBox<int>(0);
        var postCalls = new StrongBox<int>(0);
        await MountAsync(stack, identities, executions, postCalls);

        stack.Agent.Followup(Message("use tool"));
        await stack.Agent.WhenIdleAsync();

        // 正对照：监听器恰好一次；上游 `expect(exec.callId).toBe('c1')` 在这里真的判了。
        var identity = Assert.Single(identities);
        Assert.Equal("c1", identity.CallId);
        Assert.Equal("echo", identity.Name);
        Assert.Equal(1, postCalls.Value);

        // 三处身份逐字一致：监听器载荷、落盘 tool/result、派生历史。
        var result = Assert.Single(stack.Session.SnapshotEvents().OfType<ToolResultEvent>());
        var derived = Assert.Single(stack.Session.DeriveMessages().OfType<ToolResultMessage>());
        Assert.Equal(identity.CallId, result.Message.ToolCallId.Value);
        Assert.Equal(identity.CallId, derived.ToolCallId.Value);

        // 补格：替换真的发生（请求文本里不该再出现工具体原话）。
        Assert.Equal(2, stack.Adapter.Requests.Count);
        Assert.Contains("replaced", RequestText(stack.Adapter.Requests[1]), StringComparison.Ordinal);
        Assert.DoesNotContain("original", RequestText(stack.Adapter.Requests[1]), StringComparison.Ordinal);
        // ⚠️ 首跑实测：一次工具调用回合是**一个回合两步**（第一步发 tool-call、
        // 第二步带 tool/result 再发文本回复），不是各一条。按实测逐格钉坐标。
        var starts = stack.Session.SnapshotEvents().OfType<StepStartEvent>().ToList();
        Assert.Equal(2, starts.Count);
        Assert.Equal(1L, starts[0].Step);
        Assert.Equal(2L, starts[1].Step);
        var ends = stack.Session.SnapshotEvents().OfType<StepEndEvent>().ToList();
        Assert.Equal(2, ends.Count);
        Assert.Equal(1L, ends[0].Step);
        Assert.Equal(2L, ends[1].Step);
        Assert.Single(stack.Session.SnapshotEvents().OfType<TurnStartEvent>());
        Assert.Single(Endings(stack.Session));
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
