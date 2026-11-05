namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;

/// <summary>
/// 工具拦截点的 <c>additionalContexts</c> 缓冲与 <c>tools/pre-execute</c> 否决门三条
/// （上游 <c>packages/core/agent-loop/tests/interception.spec.ts</c> 的
/// <c>:625</c>／<c>:673</c>／<c>:706</c>，三条一比一）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：§260 余账里的「工具拦截族」整族未动。</b> <c>interception.spec.ts</c> 共
/// <b>23</b> 条、5 个 <c>describe</c>（逐格相加 14＋3＋2＋1＋3＝23）；§260 落了
/// <c>agent/pre-step</c> 三条之后余 20。按 §198 逐 <c>describe</c> 读完夹具与生产接缝，
/// 本片取末尾两族：<c>tool additionalContexts buffering across a step</c> 的 <b>2</b> 条
/// （<c>:625</c>／<c>:673</c>）加 <c>tools/pre-execute gate</c> 的 <b>1</b> 条
/// （<c>:706</c>）。三条同属一族 —— <b>模型给出工具调用之后，监听器带回来的附加上下文
/// （或一次策略否决）以什么形状、在什么位置进会话日志</b>。夹具全部是
/// <c>harness(adapter)</c> ＋ <c>ctx.tools.register(...)</c> ＋ <c>send</c> ＋
/// <c>waitForIdle</c>，与 <c>ToolResultPayloadTests</c>（§256）／
/// <c>PreStepPayloadTests</c>（§260）的 <c>StartDriverAsync</c> 完全同形。余下仍挡住的：
/// <c>worked example</c> 三条要 <c>ctx.plugin(NativeGuard)</c> 的装载层（<c>C264</c>）与
/// HMR 拆 fiber；<c>agent/created</c> 三条已被
/// <c>ResumeRoundTripTests</c>／<c>AgentLoopFactoryTests</c>／<c>AgentRegistryTests</c>
/// 的 created／lifecycle 同族覆盖；<c>:223</c>／<c>:250</c>／<c>:534</c> 是 JS 微任务时序或
/// 既有前步否决族（§260 头注逐条点名）。
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复，逐一点名：</b>
/// ① <c>Dsh.AgentLoop.Tests</c> 全目录搜 <c>ToolEvents.PostExecute</c>／
/// <c>PostToolDecisions</c>／<c>PreToolDecisions.Deny</c> <b>零命中</b> —— 这三条在整条循环层
/// 一条都没落。② <c>ToolCallSchedulerTests.StopsReplenishingAfterAbortAndCommitsStartedResultsWithTheirContexts</c>
/// 判的是<b>直接喂调度器</b>时 contexts 按模型顺序交给 <c>acceptContext</c>，假接缝、
/// 一次整条循环都没跑（§232 的先例），而且是 <c>Abort</c> 场景；本片跑的是
/// <c>ScriptedAdapter</c> → 驱动器 → 真 <c>ToolRuntime</c> → <c>Inbox.Splice</c> → 下一圈
/// <c>enter.Messages</c> → <c>Session.Append</c>，判的是<b>落盘位置与顺序</b>。
/// ③ <c>Dsh.Tools.Tests</c> 的 <c>ToolRuntimePipelineTests</c>（<c>AdditionalContexts</c>／
/// <c>DeferContext</c>）、<c>ToolRuntimeStagedTests</c>（deny ＋ post-execute 观察）、
/// <c>RunCodePreExecuteTests</c>（deny）都在<b>工具运行时层</b>判
/// <c>ToolExecutionResult</c>，不经过 <c>ReactLoopAgent.DispatchToolCallsAsync</c> 的
/// <c>acceptContext</c>、不判 <c>tool/result</c> 会话事件，也不判「晚于全部结果」这个位置。
/// ④ <c>ToolResultPayloadTests</c>（§256）夹具同形、也挂了 <c>tools/pre-execute</c>，但那是
/// 一个<b>只读观察者</b>（恒 <c>Allow</c>），四条判的是工具结果四格载荷，完全不碰 deny 与
/// contexts。⑤ <c>PreStepPayloadTests</c>（§260）T3 的 <c>EnterPreStep</c> 加料是
/// <b>同一条落盘接缝的另一个入口</b>（前步瀑布手动加消息），不是工具结果带回来的上下文，
/// 而且它零工具调用、只跑一趟。
/// <b>「调度器判过 / 运行时判过 / 事件类型判过」≠「这条接缝判过」</b>（§253）。
/// </para>
/// <para>
/// <b>上游盲区／形状差异，逐格写明：</b> ① 上游 <c>harness(adapter)</c> 走
/// <c>ctx.plugin(AgentLoop, { agents: [] })</c> ＋ <c>ctx.agentLoop.create(...)</c>；本仓没有
/// 插件装载层（<c>C264</c>），照 §237 起的惯例直接 <c>new ReactLoopAgent(...)</c>，观察面仍是
/// <c>Followup</c> ＋ <c>WhenIdleAsync</c> ＋ <c>SnapshotEvents</c>。② 上游 <c>waitForIdle</c>
/// 订阅 <c>agent/status</c> 的 idle 边；本仓 <c>WhenIdleAsync()</c> 等静默，不是等一条边（§254）。
/// ③ 上游 <c>defineContentToolFixture</c> <b>不做参数 schema 校验</b>；本仓等价夹具
/// <c>DefineTool.Create</c> 按作者 schema 校验实参 ⇒ 三条的参数都写成合法形状
/// （<c>{"text":"a"}</c>／<c>{}</c>），这是<b>测试夹具写法的形状差，不是产品差异</b>
/// （§256 同款，不新增号）。④ 上游 <c>declare module '@deepseek-ai/dsh-llm'</c> 扩展出
/// <c>{kind:'p'|'a'|'b'}</c> 三种来源；本仓 <c>MessageSource</c> 是封闭子类集 ⇒ 用
/// <c>OpaqueMessageSource(kind, rawJson)</c> 保形，<c>DetachSource</c> 走 <c>_ =&gt; source</c>
/// （§260 同款，不新增号）。⑤ 上游 <c>toEqual([{ kind: 'a' }, { kind: 'b' }])</c> 深比较对象；
/// 本仓逐字段对 <c>Kind</c>／<c>RawJson</c>／<c>Form</c>。⑥ 上游
/// <c>execute(_args, exec) { exec.deferContext(...) }</c> 的第二参是运行上下文；本仓
/// <c>DefineToolOptions.Execute</c> 的第二参就是 <c>ToolRunContext</c>，<c>DeferContext</c>
/// 公开 ⇒ 逐字同形。⑦ 上游 <c>ctx.on('tools/pre-execute', async (exec, next) =&gt; ...)</c>
/// 是瀑布；本仓 <c>Context.On</c> 里 <c>((Func&lt;object?&gt;)args[^1]!)()</c> 就是 <c>next()</c>
/// 的等价物（§260 pre-step 同款）。⑧ 上游
/// <c>content.some(b =&gt; b.text.includes('blocked dangerous tool'))</c>；本仓
/// <c>ToolOutcomes.Failure(reason)</c> 渲染成 <c>Error: {reason}</c>，判 <c>Assert.Contains</c>
/// 保留上游的 <c>includes</c> 语义，并额外逐字钉住那块文本。⑨ 上游
/// <c>findIndex(e =&gt; e === injected[0])</c> 用对象身份定位；本仓
/// <c>SnapshotEvents()</c> 按落盘序返回 <c>IReadOnlyList&lt;SessionEvent&gt;</c>，改用类型谓词的
/// <c>FindIndex</c>／<c>FindLastIndex</c>，逐字对应「第一条结果／最后一条结果／第一条注入」。
/// </para>
/// <para>
/// <b>⚠️ 判据补格（上游没断过的那一半）：</b> T1 上游只判「第一条 ctx 晚于最后一条
/// result」与两条文本 —— <b>「监听器根本没被调用、工具根本没跑、contexts 是别处凑出来的」
/// 也全绿</b> ⇒ 补 post-execute 恰好 2 次、工具体恰好 2 次、两条 <c>tool/result</c> 按
/// <c>c1</c>／<c>c2</c>、注入的 <c>user/message</c> 恰好 2 条（多一条也不行）、第二次请求
/// 真的发出、终局 completed ／ Idle。T2 上游只判第一条 ctx 晚于 result 与 source 两格 ⇒
/// 补工具体恰好 1 次、外层结果 <c>outer result</c> 真的落在 <c>tool/result</c> 上、两条注入
/// 文本与顺序、第二次请求、终局。T3 上游 <c>expect(ran).toBe(false)</c> 是<b>典型死断言</b>
/// —— 什么都不派发也是 <c>false</c> ⇒ 补 pre-execute 恰好被调用 1 次、<c>tool/result</c>
/// 恰好 1 条且 <c>IsError == true</c>、<c>Content</c> 恰好一块且逐字是
/// <c>Error: blocked dangerous tool</c>、第二次请求真的发出（模型看见了这条失败）、终局
/// completed ／ Idle。<b>断言一律写在动作的后果上；否定断言配正对照；「位置」也是判据。</b>
/// </para>
/// </remarks>
public sealed class ToolInterceptionContextsTests
{
    private static SessionId Sid(string value) => new(value);

    private static UserMessage Message(string text) =>
        Messages.CreateUserMessage([new TextBlock(text)]);

    /// <summary>造一条上游 <c>declare module</c> 扩展出来的插件来源（§260 同款）。</summary>
    /// <param name="kind">来源种类。</param>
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

    /// <summary>装一整套驱动服务（与 §256／§259／§260 同形）。</summary>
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

    /// <summary>上游 <c>toolCallResponse(id, name, args)</c> 的等价物（§256／§260 同形）。</summary>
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

    /// <summary>
    /// 上游 <c>:625</c> 的 <c>twoCalls</c>：同一趟里两条 <c>echo</c> 调用，
    /// 块下标 <c>0</c>／<c>1</c>，参数 <c>a</c>／<c>b</c>，第二条响应收口。
    /// </summary>
    /// <returns>适配器脚本的一趟。</returns>
    private static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> TwoToolCallsScript() =>
        Chunks(
            new BlockStartChunk(0, "tool-call"),
            new ToolCallDeltaChunk(0, new ToolCallId("c1"), "echo", "{\"text\":\"a\"}"),
            new BlockEndChunk(0, new ToolCallBlock(new ToolCallId("c1"), "echo", "{\"text\":\"a\"}")),
            new BlockStartChunk(1, "tool-call"),
            new ToolCallDeltaChunk(1, new ToolCallId("c2"), "echo", "{\"text\":\"b\"}"),
            new BlockEndChunk(1, new ToolCallBlock(new ToolCallId("c2"), "echo", "{\"text\":\"b\"}")),
            new UsageChunk(new TokenUsage(5, 5)),
            new FinishChunk(ToolCallsFinish.Instance));

    /// <summary>给定一批 chunk，逐字照上游 <c>MockAdapter</c> 的流式脚本。</summary>
    /// <param name="chunks">这一趟要交付的 chunk。</param>
    /// <returns>适配器脚本的一趟。</returns>
    private static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> Chunks(
        params StreamChunk[] chunks) =>
        _ => ScriptedAdapter.Yield(chunks);

    /// <summary>上游 <c>defineContentToolFixture({ name: 'echo', ... })</c> 的等价物。</summary>
    /// <param name="stack">那一套。</param>
    /// <param name="executions">工具执行次数。</param>
    private static void RegisterEcho(DriverStack stack, Action executions) =>
        _ = stack.Tools.Register(DefineTool.Create(new DefineToolOptions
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
                executions();
                return Task.FromResult<object?>("echoed");
            },
        }), stack.Ctx);

    /// <summary>上游 <c>:673</c> 的 <c>composite</c>：工具体内 <c>deferContext</c> 两次。</summary>
    /// <param name="stack">那一套。</param>
    /// <param name="executions">工具执行次数。</param>
    private static void RegisterComposite(DriverStack stack, Action executions) =>
        _ = stack.Tools.Register(DefineTool.Create(new DefineToolOptions
        {
            Name = "composite",
            Description = string.Empty,
            Parameters = new Dictionary<string, object?>(StringComparer.Ordinal),
            Output = new ToolOutputSpec(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" },
                (_, value) => [new TextBlock(value as string ?? string.Empty)]),
            Execute = (_, run) =>
            {
                executions();
                run.DeferContext(Messages.CreateUserMessage(
                    [new TextBlock("nested-a")], Source("a")));
                run.DeferContext(Messages.CreateUserMessage(
                    [new TextBlock("nested-b")], Source("b")));
                return Task.FromResult<object?>("outer result");
            },
        }), stack.Ctx);

    /// <summary>上游 <c>:706</c> 的 <c>danger</c>：一旦真派发就把 <c>ran</c> 置起来。</summary>
    /// <param name="stack">那一套。</param>
    /// <param name="ran">工具体执行次数。</param>
    private static void RegisterDanger(DriverStack stack, Action ran) =>
        _ = stack.Tools.Register(DefineTool.Create(new DefineToolOptions
        {
            Name = "danger",
            Description = string.Empty,
            Parameters = new Dictionary<string, object?>(StringComparer.Ordinal),
            Output = new ToolOutputSpec(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" },
                (_, value) => [new TextBlock(value as string ?? string.Empty)]),
            Execute = (_, _) =>
            {
                ran();
                return Task.FromResult<object?>("should not run");
            },
        }), stack.Ctx);

    /// <summary>从一条消息里读出唯一的文本块内容（逐字段压到内容块一级）。</summary>
    /// <param name="message">消息。</param>
    /// <returns>文本。</returns>
    private static string Text(UserMessage message) =>
        Assert.IsType<TextBlock>(Assert.Single(message.Content)).Text;

    /// <summary>请求里所有文本块的内容（<c>JSON.stringify(...).toContain</c> 的等价物）。</summary>
    /// <param name="request">这次请求。</param>
    /// <returns>按消息顺序拼起来的文本。</returns>
    private static string RequestText(GenerateOptions request) =>
        string.Join(
            "|",
            request.Messages
                .SelectMany(message => message.Content.OfType<TextBlock>())
                .Select(block => block.Text));

    /// <summary>三条共有的补格：终局、状态、请求数。</summary>
    /// <param name="stack">那一套。</param>
    /// <param name="requests">期望的请求次数。</param>
    private static void AssertTurnSettled(DriverStack stack, int requests)
    {
        var end = Assert.Single(stack.Session.SnapshotEvents().OfType<TurnEndEvent>());
        Assert.IsType<CompletedTurnEnd>(end.Reason);
        Assert.Equal(requests, stack.Adapter.Requests.Count);
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>
    /// 上游 <c>:625</c>：两条调用的附加上下文<b>只在全部 <c>tool/result</c> 之后</b>追加，
    /// 保持工具调用／结果相邻，且按模型顺序 <c>ctx-c1</c>／<c>ctx-c2</c>。
    /// </summary>
    /// <remarks>
    /// 上游四格：<c>firstResult &gt;= 0</c>、<c>lastResult &gt; firstResult</c>、<c>firstCtx &gt; lastResult</c>、
    /// <c>ctxTexts toEqual ['ctx-c1','ctx-c2']</c>。本片补格见类头注。
    /// </remarks>
    [Fact]
    public async Task AppendsEachCallsContextsOnlyAfterAllToolResults()
    {
        var stack = await StartDriverAsync(TwoToolCallsScript(), TextScript("done"));
        var executions = 0;
        RegisterEcho(stack, () => Interlocked.Increment(ref executions));

        var postCalls = 0;
        _ = stack.Ctx.On(ToolEvents.PostExecute, args =>
        {
            var execution = Assert.IsType<ToolExecution>(args[0]);
            Interlocked.Increment(ref postCalls);
            var context = Messages.CreateUserMessage(
                [new TextBlock($"ctx-{execution.CallId.Value}")], Source("p"));
            return new PostToolDecision.AcceptContent(null, [context]);
        });

        await SendAsync(stack, "go");

        // 正对照：这一步真的走到了两次派发，两条上下文不是凭空凑出来的。
        Assert.Equal(2, Volatile.Read(ref executions));
        Assert.Equal(2, Volatile.Read(ref postCalls));

        var log = stack.Session.SnapshotEvents().ToList();
        var results = log.OfType<ToolResultEvent>().ToList();
        Assert.Equal(2, results.Count);
        Assert.Equal(["c1", "c2"], [.. results.Select(entry => entry.Message.ToolCallId.Value)]);

        var injected = log.OfType<UserMessageEvent>()
            .Where(entry => entry.Message.Source.Kind != "user")
            .ToList();
        // ⚠️ 条数先判再取下标：否则「一条都没注入」会红成
        // ArgumentOutOfRangeException（形状差，看不出缺的是哪一条）。
        Assert.Equal(2, injected.Count);

        // 上游 `expect(firstResult).toBeGreaterThanOrEqual(0)`。
        var firstResult = log.FindIndex(entry => entry is ToolResultEvent);
        Assert.True(firstResult >= 0);
        // 上游 `expect(lastResult).toBeGreaterThan(firstResult)`（两条结果）。
        var lastResult = log.FindLastIndex(entry => entry is ToolResultEvent);
        Assert.True(lastResult > firstResult);
        // 上游 `expect(firstCtx).toBeGreaterThan(lastResult)`（全部结果之后才追加）。
        var firstCtx = log.IndexOf(injected[0]);
        Assert.True(firstCtx > lastResult);

        // 上游 `expect(ctxTexts).toEqual(['ctx-c1', 'ctx-c2'])`。
        Assert.Equal(["ctx-c1", "ctx-c2"], [.. injected.Select(entry => Text(entry.Message))]);
        var kinds = injected.Select(entry => Assert.IsType<OpaqueMessageSource>(entry.Message.Source)).ToList();
        Assert.Equal(["p", "p"], [.. kinds.Select(source => source.Kind)]);
        Assert.All(kinds, source =>
        {
            Assert.Equal("{\"kind\":\"p\"}", source.RawJson);
            Assert.Null(source.Form);
        });

        // 上下文要附到下一次请求上，而不是只落盘。
        var followup = RequestText(stack.Adapter.Requests[1]);
        Assert.Contains("ctx-c1", followup, StringComparison.Ordinal);
        Assert.Contains("ctx-c2", followup, StringComparison.Ordinal);
        AssertTurnSettled(stack, requests: 2);
    }

    /// <summary>
    /// 上游 <c>:673</c>：一个复合工具 <c>deferContext</c> 两条，都在<b>外层结果之后</b>按调用序追加。
    /// </summary>
    /// <remarks>
    /// 上游三格：<c>resultIndex &gt;= 0</c>、第一条上下文的位置大于 <c>resultIndex</c>、
    /// <c>toEqual([{ kind: 'a' }, { kind: 'b' }])</c>。本片补格见类头注。
    /// </remarks>
    [Fact]
    public async Task AppendsMultipleContextsDeferredByOneCompositeTool()
    {
        var stack = await StartDriverAsync(ToolCallScript("c1", "composite", "{}"), TextScript("done"));
        var executions = 0;
        RegisterComposite(stack, () => Interlocked.Increment(ref executions));

        await SendAsync(stack, "go");

        // 正对照：工具体真的跑了一次，外层结果真的落盘。
        Assert.Equal(1, Volatile.Read(ref executions));
        var result = Assert.Single(stack.Session.SnapshotEvents().OfType<ToolResultEvent>());
        Assert.Equal("outer result", Assert.IsType<TextBlock>(Assert.Single(result.Message.Content)).Text);
        Assert.False(result.Message.IsError);

        var log = stack.Session.SnapshotEvents().ToList();
        var resultIndex = log.FindIndex(entry => entry is ToolResultEvent);
        Assert.True(resultIndex >= 0);

        var injected = log.OfType<UserMessageEvent>()
            .Where(entry => entry.Message.Source.Kind != "user")
            .ToList();
        Assert.Equal(2, injected.Count);
        // 上游 `expect(log.findIndex(event => event === contextEvents[0])).toBeGreaterThan(resultIndex)`。
        Assert.True(log.IndexOf(injected[0]) > resultIndex);
        Assert.True(log.IndexOf(injected[1]) > log.IndexOf(injected[0]));

        // 上游 `toEqual([{ kind: 'a' }, { kind: 'b' }])`：本仓逐字段对来源，并补文本与顺序。
        Assert.Equal(["nested-a", "nested-b"], [.. injected.Select(entry => Text(entry.Message))]);
        var sources = injected.Select(entry => Assert.IsType<OpaqueMessageSource>(entry.Message.Source)).ToList();
        Assert.Equal(["a", "b"], [.. sources.Select(source => source.Kind)]);
        Assert.Equal("{\"kind\":\"a\"}", sources[0].RawJson);
        Assert.Equal("{\"kind\":\"b\"}", sources[1].RawJson);
        Assert.All(sources, source => Assert.Null(source.Form));

        var followup = RequestText(stack.Adapter.Requests[1]);
        Assert.Contains("nested-a", followup, StringComparison.Ordinal);
        Assert.Contains("nested-b", followup, StringComparison.Ordinal);
        AssertTurnSettled(stack, requests: 2);
    }

    /// <summary>
    /// 上游 <c>:706</c>：<c>tools/pre-execute</c> 的 <c>deny</c> 短路派发，
    /// 落成一条模型看得见的 <c>isError</c> 结果。
    /// </summary>
    /// <remarks>
    /// 上游三格：<c>ran === false</c>、<c>isError === true</c>、内容含
    /// <c>blocked dangerous tool</c>。本片补格见类头注——尤其 <c>ran === false</c>
    /// 什么都不派发也成立，必须配「门真的被调用过」这条正对照。
    /// </remarks>
    [Fact]
    public async Task DenyShortCircuitsDispatchIntoAnIsErrorResultTheModelSees()
    {
        var stack = await StartDriverAsync(ToolCallScript("c1", "danger", "{}"), TextScript("ok"));
        var ran = 0;
        RegisterDanger(stack, () => Interlocked.Increment(ref ran));

        var gateCalls = 0;
        _ = stack.Ctx.On(ToolEvents.PreExecute, args =>
        {
            Interlocked.Increment(ref gateCalls);
            // 上游 `if (exec.name === 'danger') return { kind: 'deny', reason: ... }; return next()`。
            return args[0] is ToolExecution execution && execution.Name == "danger"
                ? PreToolDecisions.Deny("blocked dangerous tool")
                : ((Func<object?>)args[^1]!)();
        });

        await SendAsync(stack, "go");

        // 上游 `expect(ran).toBe(false)`；正对照是下面这条门调用计数与恰好一条 tool/result。
        Assert.Equal(0, Volatile.Read(ref ran));
        Assert.Equal(1, Volatile.Read(ref gateCalls));

        var result = Assert.Single(stack.Session.SnapshotEvents().OfType<ToolResultEvent>());
        // 上游 `expect(result?.type === 'tool/result' && result.data.message.isError).toBe(true)`。
        Assert.True(result.Message.IsError);
        // 上游 `content.some(b => b.type === 'text' && b.text.includes('blocked dangerous tool'))`；
        // 本仓补「恰好一块」，并逐字钉住 deny 的理由被物化。
        var text = Assert.IsType<TextBlock>(Assert.Single(result.Message.Content)).Text;
        Assert.Equal("Error: blocked dangerous tool", text);
        Assert.Contains("blocked dangerous tool", text, StringComparison.Ordinal);

        // 模型真的收到了这一条失败：第二次请求发出且带着拒绝理由。
        var followup = RequestText(stack.Adapter.Requests[1]);
        Assert.Contains("blocked dangerous tool", followup, StringComparison.Ordinal);
        AssertTurnSettled(stack, requests: 2);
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
