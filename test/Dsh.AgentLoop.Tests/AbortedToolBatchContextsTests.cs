namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;

/// <summary>
/// 中止的工具批次把结果上下文停在 inbox、以及空批次收口成无步骤回合的三条
/// （上游 <c>packages/core/agent-loop/tests/contract-regressions.spec.ts</c> 的
/// <c>:82</c>／<c>:132</c>／<c>:187</c>，三条一比一）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：§261 之后按 §198 换族，本片是「工具结果 contexts」这条链的<em>中止分支</em>。</b>
/// <c>contract-regressions.spec.ts</c> 共 <b>40</b> 条、<b>15</b> 个 <c>describe</c>
/// （逐格相加 1＋5＋1＋1＋2＋5＋2＋1＋1＋3＋1＋11＋1＋5＋1＝40）；§259／早前累计落
/// <b>4</b>、余 <b>36</b>。逐 <c>describe</c> 读完夹具之后先排掉最有希望的一族：
/// <c>disposal and cancellation during pre-step assembly</c>（<c>:1284</c>／<c>:1336</c>／
/// <c>:1385</c>／<c>:1431</c>／<c>:1477</c>）里三条挂在
/// <c>system-prompt/assemble</c> 的异步窗口上，而本仓 <c>SystemPrompt.Assemble</c> 是
/// <b>同步</b>瀑布（<c>C246</c>）；既有
/// <c>ReactLoopAgentTests.ASynchronousCancelAfterAWakingSendClosesTheTurnWithoutAStep</c>
/// 的注释已实测写明「在监听器里同步阻塞会把驱动器的线程占住 ⇒ 死锁（整份挂住、无汇总行）」，
/// 因此那三条结构性挡住；<c>:1431</c>（cancel during pre-step）又已被该判据
/// （上游 <c>cancel.spec.ts:333</c>）同族覆盖。⇒ 按 §198「支线余账全挡住就换族」，
/// 取 <c>abort during tool execution ends the turn</c> 族。
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复，逐一点名：</b>
/// ① <c>ToolCallSchedulerTests.StopsReplenishingAfterAbortAndCommitsStartedResultsWithTheirContexts</c>
/// 是<b>直接喂调度器的假接缝</b>（§232 先例），判的是 contexts 按模型顺序交给
/// <c>acceptContext</c>；它不经过 <c>ReactLoopAgent.DispatchToolCallsAsync</c> →
/// <c>Inbox.Splice</c> → 下一圈 <c>Claim</c> → <c>Session.Append</c>，也不判
/// 「回合中止时 contexts <b>不</b>落盘、停在 <c>NextStep</c>、下一次唤醒才送达」。
/// ② §261 <c>ToolInterceptionContextsTests</c> 判的是<b>正常路径</b>：两条 contexts
/// 在全部 <c>tool/result</c> 之后的下一圈落盘；本片判的是<b>中止路径</b>的相反后果，
/// 是同一条接缝的另一半（<c>C325</c>「成功那条路也要有人走过」的反面同样成立）。
/// ③ <c>ModelSelectionTests.PreservesEmptyNoCallDecisionsAndAnnouncesAnEmptyToolContinuation</c>
/// 只直接喂 <c>AgentEvents.PreStepAsync</c> 并断言决定里的消息，<b>没跑整条循环</b>，
/// 不判 <c>:187</c> 的「零请求、<c>[turn/start, turn/end]</c>、<c>CompletedTurnEnd</c>、
/// <c>NextTurn</c> 空」。③b ⚠️ <b>本片侦察时漏点名、第一轮变异才撞出来的一条</b>：
/// <c>ReactLoopAgentTests.AnEmptyFirstBatchOwnsTheTurnBoundaryWithoutSpendingAModelCall</c>
/// 已经判了 <c>:187</c> 的<b>两格</b>（零模型调用、<c>CompletedTurnEnd</c>），
/// 但它用 <c>FakeModel</c> 且只判 <c>Endings</c>；本片 T3 补的是上游另外四格：
/// <c>['turn/start','turn/end']</c> 类型序列（含 <c>step/start</c> 恰好 0 条）、
/// <c>turn/end</c> 的 <c>turn == 1</c> 坐标、<c>NextTurn</c> 空、状态 Idle，
/// 以及「监听器恰好被调用 1 次」的正对照。M2 的 <c>extra</c> 正是这条既有判据
/// （同一个因）⇒ 按实测补 <c>COLLATERAL</c>。
/// ④ <c>ReactLoopAgentTests</c> 里那两处 <c>Assert.Single(Inbox.NextStep)</c> 是
/// 「维护中闩住的唤醒」判据里 <c>Inject</c> 的<b>直接后果</b>，零工具调用、
/// 零 post-execute、零 contexts。
/// ⑤ 全目录搜 <c>accepted result context</c>／<c>abort.*context</c> <b>零命中</b>。
/// <b>「调度器判过／装配器判过」≠「整条循环判过」</b>（§253／§261）。
/// </para>
/// <para>
/// <b>上游盲区／形状差异，逐格写明：</b> ① 无插件装载层（<c>C264</c>）⇒ 照 §256 起惯例
/// 直接 <c>new ReactLoopAgent(...)</c>；<c>harness(adapter)</c>／<c>waitForIdle</c> ⇒
/// <c>StartDriverAsync</c>／<c>WhenIdleAsync()</c>（§254），显式
/// <c>store.Create(ctx, id)</c> 传 caller（§255）。② 上游
/// <c>defineContentToolFixture</c> 不校验参数 schema，本仓 <c>DefineTool.Create</c> 校验
/// ⇒ 参数写成合法 <c>{}</c>，这是<b>测试夹具写法的形状差，不是产品差异</b>（§256／§261
/// 同款，不新增号）。③ <c>{ kind: 'test' }</c> 来源由 <c>declare module</c> 扩展 ⇒
/// <c>OpaqueMessageSource("test", "{\"kind\":\"test\"}")</c> 保形、<c>DetachSource</c> 走
/// <c>_ =&gt; source</c>（§260／§261 同款，不新增号）。④ 上游
/// <c>agent.inject(...)</c>／<c>agent.cancel({ kind: 'user' })</c> ⇒ 本仓
/// <c>Agent.Inject(...)</c>／<c>Agent.Cancel(new UserAgentCancel())</c> 都是公开方法，
/// 逐字同形。⑤ <c>agent.inbox.nextStep.map(inboxText)</c> ⇒
/// <c>Agent.Inbox.NextStep.Select(Text)</c>；<c>agent.inbox.nextTurn</c> ⇒
/// <c>Agent.Inbox.NextTurn</c>。⑥ 上游
/// <c>ctx.on('tools/post-execute', async (): Promise&lt;PostToolDecision&gt; =&gt; ...)</c> ⇒
/// 本仓 <c>Context.On(ToolEvents.PostExecute, ...)</c> 返回
/// <c>PostToolDecision.AcceptContent</c>（§261 同款）。⑦ <c>toHaveLength(0)</c> ⇒
/// <c>Assert.Empty</c>；<c>toEqual([...])</c> 里的对象深比较 ⇒ record 逐字段相等。
/// ⑧ <c>JSON.stringify(...).toContain</c> 无等价物（<c>C295</c>）⇒ 改判请求消息里的文本块。
/// ⑨ 上游 <c>Promise.withResolvers</c>／<c>fiber.dispose()</c>／<c>exec.signal</c> 那两条
/// （<c>:206</c>／<c>:259</c>）本片不取，留余账并写明原因。
/// </para>
/// <para>
/// <b>⚠️ 判据补格（上游没断过的那一半）：</b> 三条上游断言大量是「没有 X」的否定形态 ——
/// <b>什么都不结算也全绿</b>。⇒ T1 补 post-execute 恰好 1 次、工具体恰好 1 次、
/// <c>tool/result</c> 恰好 1 条且 callId 是 <c>c1</c>、<c>turn/end</c> 逐字段是
/// <c>AbortedTurnEnd(UserAgentCancel)</c>、第二次请求真的发出且带那条 context、
/// 状态 Idle；T2 补两个工具体各执行 1 次、两条 <c>tool/result</c> 按 <c>c1</c>／<c>c2</c>、
/// <c>NextStep</c> 为空（c1 的 context 在取消之前就 splice、被 <c>Inbox.Clear()</c>
/// 清掉；与 T1「取消之后才到 ⇒ 留下」互为对照）、请求恰好 1 次，
/// 以及 <c>agent/inbox/spliced</c> 恰好一条且 inserted 是那条 context
/// （上游 <c>:206</c> 同款观察面）—— 否则「context 根本没被造出来」也全绿，
/// 第一轮 M4 正是这样绿得有理；
/// T3 补 pre-step 监听器恰好调用 1 次、<c>turn/start</c>／<c>turn/end</c> 各恰好 1 条、
/// <c>step/start</c> 恰好 0 条、状态 Idle。
/// <b>断言写在动作的后果上；否定断言配正对照；「停在哪」也是判据。</b>
/// </para>
/// <para>
/// <b>⚠️ 顺序是本片的牙齿。</b> 本仓 <c>ReactLoopAgent.Cancel</c> 不带
/// <c>KeepInbox</c> 时<b>先</b> <c>Inbox.Clear()</c> <b>再</b> <c>Abort(...)</c>：
/// 工具体里 <c>Inject</c> 的那条被清掉，而 post-execute 的 context 是在工具结算
/// <b>之后</b>才由 <c>acceptContext</c> splice 进 <c>NextStep</c> 的 ⇒ 它留了下来。
/// 于是 <c>NextStep</c> 恰好一条既是「清了 inject」也是「没清掉迟到的 context」的
/// 双重观察面。T2 是同一条规则的反面：<c>first</c> 的 context 在 <c>aborter</c> 取消
/// <b>之前</b>就 splice 了 ⇒ 一起被清掉，<c>NextStep</c> 为空。
/// ⚠️ 上游 <c>:132</c> 只判「没有注入的 <c>user/message</c>」，没判 inbox；
/// 本仓补这一格是<b>按实测写形状</b>，不是把上游期望值改宽，也不是新增差异号。
/// </para>
/// </remarks>
public sealed class AbortedToolBatchContextsTests
{
    private static SessionId Sid(string value) => new(value);

    private static UserMessage Message(string text) =>
        Messages.CreateUserMessage([new TextBlock(text)]);

    /// <summary>造一条上游 <c>declare module</c> 扩展出来的测试来源（§260／§261 同款）。</summary>
    /// <returns>保形的来源。</returns>
    private static OpaqueMessageSource Source() =>
        new("test", "{\"kind\":\"test\"}");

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

    /// <summary>装一整套驱动服务（与 §256／§259／§260／§261 同形）。</summary>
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

    /// <summary>上游 <c>:132</c> 的双调用脚本：下标 0 的 <c>first</c>、下标 1 的 <c>aborter</c>。</summary>
    /// <returns>适配器脚本的一趟。</returns>
    private static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> FirstThenAborterScript() =>
        Chunks(
            new BlockStartChunk(0, "tool-call"),
            new BlockEndChunk(0, new ToolCallBlock(new ToolCallId("c1"), "first", "{}")),
            new BlockStartChunk(1, "tool-call"),
            new BlockEndChunk(1, new ToolCallBlock(new ToolCallId("c2"), "aborter", "{}")),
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

    /// <summary>从一条消息里读出唯一的文本块内容。</summary>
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

    /// <summary>会话日志里"注入的"用户消息（来源不是 user）。</summary>
    /// <param name="stack">那一套。</param>
    /// <returns>这些消息的文本。</returns>
    private static List<string> InjectedTexts(DriverStack stack) =>
        [.. stack.Session.SnapshotEvents()
            .OfType<UserMessageEvent>()
            .Where(entry => entry.Message.Source.Kind != "user")
            .Select(entry => Text(entry.Message))];

    /// <summary>上游那条 <c>filter(...).map(event =&gt; event.type)</c> 的四类序列。</summary>
    /// <param name="stack">那一套。</param>
    /// <returns>类型名序列。</returns>
    private static List<string> SettleTypes(DriverStack stack) =>
        [.. stack.Session.SnapshotEvents()
            .Where(entry => entry switch
            {
                ToolResultEvent => true,
                StepEndEvent => true,
                TurnEndEvent => true,
                UserMessageEvent message => message.Message.Source.Kind != "user",
                _ => false,
            })
            .Select(entry => entry.Type)];

    /// <summary>
    /// 上游 <c>:82</c>：工具体里先 <c>inject</c> 再 <c>cancel</c>，而 post-execute 带回来的
    /// context 在回合中止后<b>停在 <c>NextStep</c></b>，直到另一次唤醒才落盘。
    /// </summary>
    /// <remarks>
    /// 上游两格：<c>['tool/result','step/end','turn/end']</c>、
    /// <c>nextStep == ['accepted result context after abort']</c>；二次唤醒后注入恰好一条。
    /// 本片补格见类头注。
    /// </remarks>
    [Fact]
    public async Task ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort()
    {
        var stack = await StartDriverAsync(
            ToolCallScript("c1", "aborter", "{}"), TextScript("after wake"));

        var executions = 0;
        RegisterTool(stack, "aborter", (_, _) =>
        {
            Interlocked.Increment(ref executions);
            stack.Agent.Inject(Messages.CreateUserMessage(
                [new TextBlock("accepted before abort")], Source()));
            stack.Agent.Cancel(new UserAgentCancel());
            return Task.FromResult<object?>("done");
        });

        var postCalls = 0;
        _ = stack.Ctx.On(ToolEvents.PostExecute, args =>
        {
            Interlocked.Increment(ref postCalls);
            var context = Messages.CreateUserMessage(
                [new TextBlock("accepted result context after abort")], Source());
            return new PostToolDecision.AcceptContent(null, [context]);
        });

        await SendAsync(stack, "go");

        // 正对照：这一次真的走到了派发与 post-execute，两条上下文不是凭空来的。
        Assert.Equal(1, Volatile.Read(ref executions));
        Assert.Equal(1, Volatile.Read(ref postCalls));
        var result = Assert.Single(stack.Session.SnapshotEvents().OfType<ToolResultEvent>());
        Assert.Equal("c1", result.Message.ToolCallId.Value);

        // 上游 `expect(...map(event => event.type)).toEqual(['tool/result','step/end','turn/end'])`。
        Assert.Equal(["tool/result", "step/end", "turn/end"], SettleTypes(stack));
        Assert.Empty(InjectedTexts(stack));

        // 上游 `expect(agent.inbox.nextStep.map(inboxText)).toEqual([...])`。
        // ⚠️ 恰好一条同时钉住「Cancel 清掉了 inject」与「之后才到的 context 留下了」。
        Assert.Equal(
            ["accepted result context after abort"],
            [.. stack.Agent.Inbox.NextStep.Select(Text)]);

        // 上游只判二次唤醒后的注入文本；本仓补终局原因、请求数与状态。
        var end = Assert.Single(stack.Session.SnapshotEvents().OfType<TurnEndEvent>());
        Assert.Equal(new AbortedTurnEnd(new UserAgentCancel()), end.Reason);
        Assert.Single(stack.Adapter.Requests);
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);

        await SendAsync(stack, "wake");

        // 上游二次唤醒后 `flatMap(...)` 恰好一条。
        Assert.Equal(["accepted result context after abort"], InjectedTexts(stack));
        Assert.Equal(2, stack.Adapter.Requests.Count);
        Assert.Contains(
            "accepted result context after abort",
            RequestText(stack.Adapter.Requests[1]),
            StringComparison.Ordinal);
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>
    /// 上游 <c>:132</c>：后一个调用中止整个批次时，两条 <c>tool/result</c> 都要记下来，
    /// 而只有第一条带回来的 context 仍然<b>不落盘</b>。
    /// </summary>
    /// <remarks>
    /// 上游两格：<c>['tool/result','tool/result','step/end','turn/end']</c>、
    /// 注入的 <c>user/message</c> 第一条 <c>toBeUndefined()</c>。本片补格见类头注。
    /// </remarks>
    [Fact]
    public async Task RecordsBothResultsButNoInjectedContextWhenALaterCallAbortsTheBatch()
    {
        var stack = await StartDriverAsync(FirstThenAborterScript());

        var firstExecutions = 0;
        var aborterExecutions = 0;
        RegisterTool(stack, "first", (_, _) =>
        {
            Interlocked.Increment(ref firstExecutions);
            return Task.FromResult<object?>("first done");
        });
        RegisterTool(stack, "aborter", (_, _) =>
        {
            Interlocked.Increment(ref aborterExecutions);
            stack.Agent.Cancel(new UserAgentCancel());
            return Task.FromResult<object?>("aborted");
        });

        var postCalls = 0;
        _ = stack.Ctx.On(ToolEvents.PostExecute, args =>
        {
            Interlocked.Increment(ref postCalls);
            var execution = Assert.IsType<ToolExecution>(args[0]);
            // 上游 `if (exec.callId !== ToolCallId('c1')) return next()`。
            if (execution.CallId.Value != "c1")
            {
                return ((Func<object?>)args[^1]!)();
            }

            var context = Messages.CreateUserMessage(
                [new TextBlock("accepted after first result")], Source());
            return new PostToolDecision.AcceptContent(null, [context]);
        });

        await SendAsync(stack, "go");

        // 正对照：两个工具体都真的跑过、post-execute 被调用两次。
        Assert.Equal(1, Volatile.Read(ref firstExecutions));
        Assert.Equal(1, Volatile.Read(ref aborterExecutions));
        Assert.Equal(2, Volatile.Read(ref postCalls));

        var results = stack.Session.SnapshotEvents().OfType<ToolResultEvent>().ToList();
        Assert.Equal(2, results.Count);
        Assert.Equal(["c1", "c2"], [.. results.Select(entry => entry.Message.ToolCallId.Value)]);

        // 上游 `expect(events.filter(...).map(...)).toEqual([...])`。
        Assert.Equal(
            ["tool/result", "tool/result", "step/end", "turn/end"], SettleTypes(stack));
        // 上游 `expect(events.flatMap(...)[0]).toBeUndefined()`。
        Assert.Empty(InjectedTexts(stack));

        // ⚠️ 正对照（上游 :206 同款观察面）：那条 context 真的被造出来并 splice 过。
        // 少了这一格，「post-execute 根本没返回 contexts」也全绿（第一轮 M4 实测）。
        // `Inbox.Clear()` 只改当前列表，不抹掉已经落盘的 splice 事件。
        var injectedSplices = stack.Session.SnapshotEvents()
            .OfType<AgentInboxSplicedEvent>()
            .Where(entry => entry.Inserted.Any(message => message.Source.Kind != "user"))
            .ToList();
        Assert.Single(injectedSplices);
        Assert.Equal(
            ["accepted after first result"],
            [.. injectedSplices[0].Inserted.Select(Text)]);

        // ⚠️ 补格（上游只判「没有注入」，没判 inbox）：本仓 c1 的 context 在
        // **Cancel 之前**就 splice 进 NextStep 了，于是被那次 Inbox.Clear() 一起清掉。
        // 与 T1「Cancel 之后才到 ⇒ 留下」正好互为对照：两片合起来钉住
        // 「context 到达时刻相对取消的先后」这一格，而不是只数日志里有没有。
        Assert.Empty(stack.Agent.Inbox.NextStep);
        var end = Assert.Single(stack.Session.SnapshotEvents().OfType<TurnEndEvent>());
        Assert.Equal(new AbortedTurnEnd(new UserAgentCancel()), end.Reason);
        Assert.Single(stack.Adapter.Requests);
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>
    /// 上游 <c>:187</c>：前步瀑布交回一个<b>空批次</b>时，回合仍要开、仍要关，
    /// 但一步都不跑、一次模型都不叫。
    /// </summary>
    /// <remarks>
    /// 上游四格：<c>requests == 0</c>、<c>['turn/start','turn/end']</c>、
    /// <c>turn/end.data == { turn: 1, reason: { kind: 'completed' } }</c>、
    /// <c>nextTurn == []</c>。本片补格见类头注。
    /// </remarks>
    [Fact]
    public async Task ClosesAnEmptyAdmittedBatchAsATurnWithoutAStep()
    {
        var stack = await StartDriverAsync(TextScript("must not run"));

        var preStepCalls = 0;
        _ = stack.Ctx.On(AgentEventNames.PreStep, args =>
        {
            Interlocked.Increment(ref preStepCalls);
            // 上游 `({ agent: subject }, next) => subject === agent ? { kind:'enter', messages: [] } : next()`。
            if (args[0] is AgentPreStepPayload payload && payload.Agent == stack.Agent)
            {
                return new EnterPreStep([]);
            }

            return ((Func<object?>)args[^1]!)();
        });

        await SendAsync(stack, "go");

        // 正对照：这道闸门真的被调用过，否则「零请求」是死断言。
        Assert.Equal(1, Volatile.Read(ref preStepCalls));

        // 上游 `expect(adapter.requests).toHaveLength(0)`。
        Assert.Empty(stack.Adapter.Requests);
        // 上游 `filter(turn/start|step/start|turn/end)`。
        Assert.Equal(
            ["turn/start", "turn/end"],
            [.. stack.Session.SnapshotEvents()
                .Where(entry => entry is TurnStartEvent or StepStartEvent or TurnEndEvent)
                .Select(entry => entry.Type)]);
        Assert.Empty(stack.Session.SnapshotEvents().OfType<StepStartEvent>());

        // 上游 `toEqual({ turn: 1, reason: { kind: 'completed' } })`。
        var end = Assert.Single(stack.Session.SnapshotEvents().OfType<TurnEndEvent>());
        Assert.Equal(1, end.Turn);
        Assert.IsType<CompletedTurnEnd>(end.Reason);
        Assert.Single(stack.Session.SnapshotEvents().OfType<TurnStartEvent>());

        Assert.Empty(stack.Agent.Inbox.NextTurn);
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
