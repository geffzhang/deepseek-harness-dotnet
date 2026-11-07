namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;

/// <summary>
/// <c>agent/pre-step</c> 瀑布的载荷与它的决定后果三条
/// （上游 <c>packages/core/agent-loop/tests/interception.spec.ts</c>
/// 的 <c>:76</c>／<c>:95</c>／<c>:196</c>，三条一比一）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：按 §198 换族之后的第一片。</b> §259 把三条主线全部封口之后转向
/// <c>contract-regressions.spec.ts</c>；本片按上一片账本留下的候选，取
/// <c>interception.spec.ts</c> 的 <b>23</b> 条（分 5 个 <c>describe</c>，逐格相加
/// 14＋3＋2＋1＋3＝23）。逐 <c>describe</c> 读完夹具之后排除四类：
/// ① <b>JS 特有形状</b>——<c>:123</c> 的 <c>Object.isFrozen</c>／
/// <c>Promise.withResolvers</c> 在 CLR 上没有等价物；<c>:475</c> 的
/// <c>vi.spyOn(agent.session, 'append')</c> 要把公开方法换成另一个实现，
/// 本仓 <c>Session.Append</c> 不是虚方法，改钉 pre-commit projection 只是
/// <b>另一道闸门</b>（§257 已写过同一处等价物），不是这条判据；
/// ② <b>JS 微任务时序</b>——<c>:273</c>／<c>:335</c>／<c>:382</c>／<c>:440</c>／
/// <c>:495</c>／<c>:534</c> 六条都靠「在两个 suspension 点之间 <c>inject()</c>／
/// <c>steer()</c>」卡 <c>await Promise.resolve()</c> 的先后，.NET 上照抄只会得到假缝
/// （<c>loop.spec.ts</c> A 组四条同族，已判结构性挡住）；
/// ③ <b>既有同族判据</b>——<c>:175</c> 的「整批改写」已落在
/// <c>ReactLoopAgentTests.APreStepListenerCanRewriteTheMessages</c>、
/// <c>:250</c> 的「前步否决」已落在
/// <c>APreStepListenerCanRejectTheStepAndTheTurnEndsBlocked</c> 与
/// <c>TurnBoundaryDecisionsTests.ClosesAnEnteredTurnAsBlockedWhenItsNextStepIsRejected</c>；
/// ④ <b>整条原生插件示例</b>——<c>:770</c>／<c>:797</c>／<c>:813</c> 要靠
/// <c>ctx.plugin(NativeGuard)</c> 的装载层（<c>C264</c>）与 HMR 拆 fiber，
/// 四条缝同时挂的那一族留待后续。
/// 取剩下的 <c>:76</c>／<c>:95</c>／<c>:196</c>：它们同属一族 ——
/// <b>前步瀑布看到的那一批输入（以及它的回合／步坐标），经过「默认 next」或
/// 「enter 加料」之后，各自以什么形状进会话日志与模型请求</b>。三条夹具都是
/// <c>harness(adapter)</c> ＋ <c>ctx.on('agent/pre-step', ...)</c> ＋ <c>send</c> ＋
/// <c>waitForIdle</c>，与 §259 的 <c>StartDriverAsync</c> 完全同形；生产接缝集中在
/// <c>src/Dsh.AgentLoop/AgentEvents.cs</c> 的 <c>PreStepAsync</c> 载荷三格
/// （<c>Turn</c>／<c>Step</c>／<c>Messages</c>）、
/// <c>ReactLoopAgent.DecideStepAsync</c> 的最内层默认 <c>next()</c>，以及
/// <c>BuildStepRequestAsync</c> 的「逐条落 <c>user/message</c>」。
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复，逐一点名：</b>
/// <c>AFollowupOpensOneTurnAndOneStep</c> 判的是「一次 followup 开一个回合一步、
/// 落盘用户文本、completed 收口」，<b>一次 pre-step 监听器都没挂</b>，不判载荷；
/// <c>APreStepListenerCanRewriteTheMessages</c> 判的是<b>整批改写</b>的落盘结果，
/// 而 <c>:76</c> 判的是<b>默认 <c>next()</c> 原样保留</b>（上游没断过的那一半正是
/// 「没人改的时候载荷不变」）；<c>RequestReconstructionTests.StartSeriesOnTurn</c>
/// 只是<b>读</b> <c>payload.Turn</c> 当「第几回合起新序列」的夹具条件，
/// <b>从没断言过坐标本身</b>，而 <c>:95</c> 逐字判
/// <c>[{ turn: 1, step: 1, messages: 1 }, { turn: 1, step: 2, messages: 0 }]</c>
/// —— 初始步与<b>工具续步</b>两趟的坐标三格（<c>StepStreamingTests</c> 里那个
/// <c>payload.Turn</c> 是 <c>AgentRequestErrorPayload</c>，不是前步载荷）；
/// <c>:196</c> 的「enter 额外追加一条<b>独立来源</b>的上下文」在本仓测试里零命中
/// （<c>RuntimeContextProjectionTests</c>／<c>SystemPromptProjectionTests</c> 判的是
/// 装配器自己产出的上下文来源，不是监听器塞进 <c>decision.messages</c> 的那一条）。
/// <b>按 §253「装配器判过 ≠ 接缝判过」</b>：这三条都判的是值经
/// <c>PreStepAsync</c> → <c>DecideStepAsync</c> → <c>BuildStepRequestAsync</c>
/// → 落盘／请求投影四道之后的那一格。
/// </para>
/// <para>
/// <b>上游盲区／形状差异，逐格写明：</b>
/// ① <c>:76</c>／<c>:95</c>／<c>:196</c> 三条都只判 <c>seen</c> 或落盘结果，
/// <b>没断言那个监听器真被调用过</b>（§255 同款死断言）⇒ 本片三条都补
/// 「监听器恰好被调用 N 次」的置位计数，并让窄变异单独钉红；
/// ② 三条都不判模型请求 ⇒ 补请求恰好一／两次、请求里真的带那条文本；
/// ③ 三条都不判终局 ⇒ 补 <c>turn/end</c> 恰好一条 <c>CompletedTurnEnd</c>、
/// 状态 Idle；
/// ④ <c>:196</c> 只 <c>find</c> 两条消息、不断言总数 ⇒ 补
/// <c>user/message</c> 恰好两条且按落盘顺序；
/// ⑤ 上游 <c>toEqual({ kind: 'test' })</c> 靠 <c>declare module</c> 扩展
/// <c>MessageSourceMap</c>，本仓 <c>MessageSource</c> 是封闭子类集 ⇒ 用
/// <c>OpaqueMessageSource("test", "{\"kind\":\"test\"}")</c>
/// （<c>Dsh.Tools.Tests/RunCodeContextTests</c> 已用同款）作为<b>测试写法等价物</b>，
/// 不新增差异号；<c>SessionEventSnapshot.Detach</c> 对它的 <c>DetachSource</c>
/// 走 <c>_ =&gt; source</c>，落盘后保形；
/// ⑥ 上游 <c>toEqual([{ type: 'text', text: ... }])</c> 是深比较数组 ⇒
/// 本仓 <c>Message.Content</c> 是引用比较的容器，逐字段压到内容块一级
/// （<c>Assert.Single</c> ＋ <c>Assert.IsType&lt;TextBlock&gt;</c> ＋ <c>.Text</c>），
/// 这是测试写法等价物，不是产品差异；
/// ⑦ <c>JSON.stringify(adapter.requests[0].messages)</c> 无等价物（<c>C295</c>）
/// ⇒ 改判请求消息里的文本块逐条内容；
/// ⑧ 上游 <c>defineContentToolFixture</c> 不校验参数、本仓 <c>DefineTool.Create</c>
/// 校验 ⇒ <c>:95</c> 的 <c>toolCallResponse('c1','echo',{ text:'hi' })</c>
/// 照 §256 的夹具写法声明 <c>text: string</c>，工具执行结果文本相同；
/// ⑨ 无插件装载层（<c>C264</c>）⇒ 与 §237 起惯例一样直接
/// <c>new ReactLoopAgent(...)</c>；<c>waitForIdle</c> 订阅 idle 边 ⇒ 本仓
/// <c>WhenIdleAsync()</c>（§254）；<c>session/event</c> 观察者要
/// <c>store.Create(ctx, id)</c> 显式传 caller（§255）；
/// ⑩ 上游瀑布监听器显式声明 <c>next</c> 形参并 <c>return next()</c> ⇒
/// 本仓 <c>Context.Waterfall</c> 把 <c>next</c> 追加成最后一个参数，
/// 监听器 <c>((Func&lt;object?&gt;)args[^1]!)()</c> 是同一件事的两头。
/// </para>
/// </remarks>
public sealed class PreStepPayloadTests
{
    private static SessionId Sid(string value) => new(value);

    private static UserMessage Message(string text) =>
        Messages.CreateUserMessage([new TextBlock(text)]);

    /// <summary>装好的驱动器与它那一套服务。</summary>
    /// <param name="Ctx">上下文。</param>
    /// <param name="Agent">驱动器。</param>
    /// <param name="Session">它驱动的会话。</param>
    /// <param name="Adapter">脚本化适配器。</param>
    /// <param name="Tools">工具运行时（<c>:95</c> 要注册 echo）。</param>
    private sealed record DriverStack(
        Context Ctx,
        ReactLoopAgent Agent,
        Session Session,
        ScriptedAdapter Adapter,
        ToolRuntime Tools);

    /// <summary>装一整套驱动服务（与 §256／§259 同形）。</summary>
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

    /// <summary>上游 <c>toolCallResponse(id, name, args)</c> 的等价物（§256 同形）。</summary>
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

    /// <summary>注册上游 <c>defineContentToolFixture({ name: 'echo', ... })</c> 的等价物。</summary>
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
                return Task.FromResult<object?>("hi");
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
    /// 上游 <c>:76</c>：默认 <c>next()</c> 不改载荷，<c>user/message</c> 仍是原话。
    /// </summary>
    /// <remarks>
    /// 上游两格：<c>expect(seen).toEqual(['hello'])</c> 与落盘
    /// <c>user/message.data.content</c>。本片补格：监听器恰好被调用一次、
    /// 请求恰好一次且带同一句话、<c>turn/end</c> completed、状态 Idle。
    /// 「上游没断过的那一半」是<b>没人改的时候载荷不变</b> —— 既有
    /// <c>APreStepListenerCanRewriteTheMessages</c> 判的是改写，不是默认路径。
    /// </remarks>
    [Fact]
    public async Task ADefaultNextEnterKeepsTheClaimedMessageUnchanged()
    {
        var stack = await StartDriverAsync(TextScript("ok"));
        var seen = new List<string>();
        var calls = 0;
        _ = stack.Ctx.On(AgentEventNames.PreStep, args =>
        {
            var payload = (AgentPreStepPayload)args![0]!;
            Interlocked.Increment(ref calls);
            seen.Add(Text(Assert.Single(payload.Messages)));

            // 上游 `return next()`：本仓的 Waterfall 把 next 追加成最后一个参数。
            return ((Func<object?>)args[^1]!)();
        });

        await SendAsync(stack, "hello");

        // 上游 `expect(seen).toEqual(['hello'])`。
        Assert.Equal(["hello"], seen);
        Assert.Equal(1, Volatile.Read(ref calls));

        // 上游 `expect(userMsg?.data.content).toEqual([{ type: 'text', text: 'hello' }])`。
        var logged = Assert.Single(stack.Session.SnapshotEvents().OfType<UserMessageEvent>());
        Assert.Equal("hello", Text(logged.Message));

        // 判据补格：请求里也是原话（载荷经四道接缝后的那一格），回合真的收敛。
        Assert.Contains("hello", RequestText(Assert.Single(stack.Adapter.Requests)), StringComparison.Ordinal);
        AssertTurnSettled(stack, requests: 1);
    }

    /// <summary>
    /// 上游 <c>:95</c>：初始步与工具续步的前步坐标分别是
    /// <c>(1, 1, 1)</c> 与 <c>(1, 2, 0)</c>。
    /// </summary>
    /// <remarks>
    /// 上游逐字判 <c>seen</c> 的两条记录。<b>工具续步那一趟的 <c>messages: 0</c>
    /// 是这一族最有牙齿的一格</b>：工具结果之后 <c>Inbox.Claim</c> 交回空批次，
    /// 于是前步载荷里没有新用户消息，只有运行时上下文由最内层 <c>next()</c> 并进去。
    /// 本片补格：工具真执行过一次、请求恰好两次、终局 completed、状态 Idle。
    /// </remarks>
    [Fact]
    public async Task ReportsTheCoordinatesOfInitialAndToolContinuationPreSteps()
    {
        var stack = await StartDriverAsync(
            ToolCallScript("c1", "echo", """{"text":"hi"}"""),
            TextScript("done"));

        var executions = 0;
        RegisterEcho(stack, () => Interlocked.Increment(ref executions));

        var seen = new List<(long Turn, long Step, int Messages)>();
        var calls = 0;
        _ = stack.Ctx.On(AgentEventNames.PreStep, args =>
        {
            var payload = (AgentPreStepPayload)args![0]!;
            Interlocked.Increment(ref calls);
            seen.Add((payload.Turn, payload.Step, payload.Messages.Count));
            return ((Func<object?>)args[^1]!)();
        });

        await SendAsync(stack, "hello");

        // 上游 `expect(seen).toEqual([{ turn: 1, step: 1, messages: 1 }, { turn: 1, step: 2, messages: 0 }])`。
        Assert.Equal([(1L, 1L, 1), (1L, 2L, 0)], seen);
        Assert.Equal(2, Volatile.Read(ref calls));

        // 判据补格：第二趟 pre-step 真的是「工具跑过之后」的续步。
        Assert.Equal(1, Volatile.Read(ref executions));
        Assert.Equal(2, stack.Adapter.Requests.Count);
        Assert.Contains("hello", RequestText(stack.Adapter.Requests[0]), StringComparison.Ordinal);
        AssertTurnSettled(stack, requests: 2);
    }

    /// <summary>
    /// 上游 <c>:196</c>：<c>enter</c> 额外追加的那条上下文以<b>独立来源</b>
    /// 记进同一个回合，并随请求一起发给模型。
    /// </summary>
    /// <remarks>
    /// 上游四格：user 那条存在、ctx 那条的内容、ctx 那条
    /// <c>toEqual({ kind: 'test' })</c> 的来源、请求文本含 <c>extra ctx</c>。
    /// 本片补格：<c>user/message</c> 恰好两条且按落盘顺序、监听器恰好一次、
    /// 请求恰好一次且原文也在、终局 completed、状态 Idle。
    /// </remarks>
    [Fact]
    public async Task AnEnterWithAdditionalMessagesRecordsSeparateSources()
    {
        var stack = await StartDriverAsync(TextScript("ok"));
        var calls = 0;
        _ = stack.Ctx.On(AgentEventNames.PreStep, args =>
        {
            var payload = (AgentPreStepPayload)args![0]!;
            Interlocked.Increment(ref calls);
            var extra = Messages.CreateUserMessage(
                [new TextBlock("<system-reminder>extra ctx</system-reminder>")],
                new OpaqueMessageSource("test", """{"kind":"test"}"""));
            return new EnterPreStep([.. payload.Messages, extra]);
        });

        await SendAsync(stack, "go");

        Assert.Equal(1, Volatile.Read(ref calls));

        var logged = stack.Session.SnapshotEvents().OfType<UserMessageEvent>().ToList();
        Assert.Equal(2, logged.Count);
        // xUnit2031 在警告即错误的仓里是编译错误 ⇒ 用带谓词的 Assert.Single 重载。
        var userMsg = Assert.Single(logged, entry => entry.Message.Source.Kind == "user");
        var ctxMsg = Assert.Single(logged, entry => entry.Message.Source.Kind != "user");
        Assert.Equal("go", Text(userMsg.Message));

        // 上游 `toEqual([{ type: 'text', text: '<system-reminder>extra ctx</system-reminder>' }])`。
        Assert.Equal("<system-reminder>extra ctx</system-reminder>", Text(ctxMsg.Message));

        // 上游 `toEqual({ kind: 'test' })`：本仓 OpaqueMessageSource 逐字段对。
        var source = Assert.IsType<OpaqueMessageSource>(ctxMsg.Message.Source);
        Assert.Equal("test", source.Kind);
        Assert.Equal("""{"kind":"test"}""", source.RawJson);
        Assert.Null(source.Form);

        // 上游 `expect(JSON.stringify(adapter.requests[0]!.messages)).toContain('extra ctx')`。
        var request = RequestText(Assert.Single(stack.Adapter.Requests));
        Assert.Contains("extra ctx", request, StringComparison.Ordinal);
        Assert.Contains("go", request, StringComparison.Ordinal);
        AssertTurnSettled(stack, requests: 1);
    }

    /// <summary>上游 <c>MockAdapter</c> 的脚本化等价物。</summary>
    /// <param name="script">逐次消费的模型脚本。</param>
    /// <summary>
    /// 上游 <c>:123</c>：前步决策被挂住期间，发布给监听器的那一批输入逐字段保真
    /// （含自定义来源），而且那时一条 <c>user/message</c> 都还没落盘；放行后
    /// 落盘与模型请求都还是原话。
    /// </summary>
    /// <remarks>
    /// <b>形状差：</b>上游四层 <c>Object.isFrozen</c> 与「就地改写抛 TypeError」
    /// 在本仓是 <c>init</c>-only 记录 + <c>IReadOnlyList</c>（<c>C011</c>／<c>C075</c>），
    /// 属结构恒真、不能当判据（§285 同款）；<c>observed[0] !== input</c> 的等价后果是
    /// 「不可变消息共享引用是安全的」，改钉「载荷／落盘／请求逐字段保真」这一格。
    /// <c>Promise.withResolvers</c> ⇒ <c>TaskCompletionSource</c> 闸门（§276 已证
    /// <c>SettleAsync&lt;PreStepDecision&gt;</c> 会 await pending <c>Task&lt;T&gt;</c>）。
    /// 自定义 <c>source: {kind:'accepted source'}</c> ⇒
    /// <c>OpaqueMessageSource</c>（<c>declare module</c> 等价物，期望值仍逐字抄）。
    /// <b>补格：</b>有界等待、放行前 Running 与 <c>turn/start</c> 已落盘、
    /// 放行前 <c>WhenIdleAsync()</c> 不许完成、监听器恰好一次、零改写泄漏。
    /// </remarks>
    [Fact]
    public async Task APendingDecisionPublishesTheClaimedMessageVerbatim()
    {
        var stack = await StartDriverAsync(TextScript("ok"));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var decision = new TaskCompletionSource<PreStepDecision>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var observed = new List<UserMessage>();
        var calls = 0;
        var source = new OpaqueMessageSource(
            "accepted-source", "{\"kind\":\"accepted-source\"}");
        var input = Messages.CreateUserMessage([new TextBlock("accepted text")], source);

        _ = stack.Ctx.On(AgentEventNames.PreStep, args =>
        {
            var payload = Assert.IsType<AgentPreStepPayload>(args[0]);
            Interlocked.Increment(ref calls);
            observed.AddRange(payload.Messages);
            entered.TrySetResult();
            return decision.Task;
        });

        stack.Agent.Followup(input);
        await WaitBoundedAsync(entered.Task);

        // 放行之前：回合已经开跑，但决策还挂着 ⇒ 活动没收敛、用户消息没落盘。
        Assert.Equal(AgentStatus.Running, stack.Agent.Status);
        Assert.Contains(stack.Session.SnapshotEvents(), entry => entry is TurnStartEvent);
        var idle = stack.Agent.WhenIdleAsync();
        Assert.False(idle.IsCompleted, "前步闸门未放行时活动不该已经收敛");

        var published = Assert.Single(observed);
        Assert.Equal("accepted text", Text(published));
        Assert.Equal(source, published.Source);
        Assert.Empty(stack.Session.SnapshotEvents().OfType<UserMessageEvent>());

        decision.SetResult(new EnterPreStep([input]));
        await WaitBoundedAsync(idle);

        Assert.Equal(1, Volatile.Read(ref calls));
        var logged = Assert.Single(stack.Session.SnapshotEvents().OfType<UserMessageEvent>());
        Assert.Equal("accepted text", Text(logged.Message));
        Assert.Equal(source, logged.Message.Source);
        Assert.Contains("accepted text", RequestText(Assert.Single(stack.Adapter.Requests)),
            StringComparison.Ordinal);
        AssertTurnSettled(stack, requests: 1);
    }

    /// <summary>
    /// 上游 <c>:175</c>：前步把整批 prompt 改写成 <c>REWRITTEN</c> 之后，
    /// 落盘的 <c>user/message</c> 与交给模型的请求都是改写后的，请求里不许残留原文。
    /// </summary>
    /// <remarks>
    /// <b>判重：</b>既有 <c>APreStepListenerCanRewriteTheMessages</c> 只判
    /// 「落盘 UserTexts == ["rewritten"]」一格；上游另外两格
    /// （<c>JSON.stringify(requests[0].messages).toContain('REWRITTEN')</c> 与
    /// <c>.not.toContain('original')</c>）从没落过 ⇒ 本片补上。
    /// <b>形状差：</b><c>JSON.stringify(...).toContain</c> ⇒ <see cref="RequestText"/>
    /// （<c>C295</c>）。<b>补格：</b>监听器恰好一次、落盘恰好一条、
    /// 请求恰好一条、<c>turn/end</c> completed、Idle。
    /// </remarks>
    [Fact]
    public async Task ARewrittenPromptIsWhatTheModelActuallySees()
    {
        var stack = await StartDriverAsync(TextScript("ok"));
        var calls = 0;
        _ = stack.Ctx.On(AgentEventNames.PreStep, args =>
        {
            _ = Assert.IsType<AgentPreStepPayload>(args[0]);
            Interlocked.Increment(ref calls);
            return new EnterPreStep([Message("REWRITTEN")]);
        });

        await SendAsync(stack, "original");

        Assert.Equal(1, Volatile.Read(ref calls));
        Assert.Equal(
            ["REWRITTEN"],
            stack.Session.SnapshotEvents().OfType<UserMessageEvent>()
                .Select(entry => Text(entry.Message)).ToList());

        var requestText = RequestText(Assert.Single(stack.Adapter.Requests));
        Assert.Contains("REWRITTEN", requestText, StringComparison.Ordinal);
        Assert.DoesNotContain("original", requestText, StringComparison.Ordinal);
        AssertTurnSettled(stack, requests: 1);
    }

    /// <summary>
    /// 上游 <c>:250</c>：前步否决领到的 prompt 之后，模型一次都没调用、
    /// 日志只有 <c>['turn/start','turn/end']</c>、零 <c>user/message</c>、
    /// 零 <c>step/start</c>、<c>turn/end</c> 是 <c>blocked</c>。
    /// </summary>
    /// <remarks>
    /// <b>判重：</b>既有 <c>APreStepListenerCanRejectTheStepAndTheTurnEndsBlocked</c>
    /// 只判「零模型调用 + <c>BlockedTurnEnd</c>」两格；
    /// <c>TurnBoundaryDecisionsTests.ClosesAnEnteredTurnAsBlockedWhenItsNextStepIsRejected</c>
    /// 判的是<em>第二次</em>提议（已有一步、请求恰好一条）⇒ 上游这五格里的
    /// 边界序列、零落盘、零步边界从没落过。
    /// <b>形状差：</b><c>reasons</c> 从 <c>session/event</c> 观察者读 ⇒
    /// 直接读已提交的 <c>TurnEndEvent.Reason</c>（§277 同款等价后果）。
    /// <b>补格：</b>监听器恰好一次、<c>turn/end</c> 恰好一条、Idle、
    /// inbox 两栏都空。
    /// </remarks>
    [Fact]
    public async Task ARejectedClaimedPromptLeavesNoStepOrUserMessage()
    {
        var stack = await StartDriverAsync(TextScript("should not run"));
        var calls = 0;
        _ = stack.Ctx.On(AgentEventNames.PreStep, args =>
        {
            _ = Assert.IsType<AgentPreStepPayload>(args[0]);
            Interlocked.Increment(ref calls);
            return PreStepDecision.Reject;
        });

        await SendAsync(stack, "do something");

        Assert.Equal(1, Volatile.Read(ref calls));
        Assert.Empty(stack.Adapter.Requests);
        var log = stack.Session.SnapshotEvents().ToList();
        Assert.Equal(
            [SessionEventTypes.TurnStart, SessionEventTypes.TurnEnd],
            log.Where(entry => entry is TurnStartEvent or TurnEndEvent)
                .Select(entry => entry.Type).ToList());
        Assert.Empty(log.OfType<UserMessageEvent>());
        Assert.Empty(log.OfType<StepStartEvent>());
        Assert.IsType<BlockedTurnEnd>(Assert.Single(log.OfType<TurnEndEvent>()).Reason);
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
        Assert.Empty(stack.Agent.Inbox.NextTurn);
        Assert.Empty(stack.Agent.Inbox.NextStep);
    }

    /// <summary>有界等待：超时就红，别把「挂住」当成「慢」（§276 同款）。</summary>
    private static async Task WaitBoundedAsync(Task pending)
    {
        var winner = await Task.WhenAny(pending, Task.Delay(TimeSpan.FromSeconds(5)))
            .ConfigureAwait(false);
        Assert.Same(pending, winner);
        await pending.ConfigureAwait(false);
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
