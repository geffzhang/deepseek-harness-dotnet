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
/// 取消／拆解之后注入的上下文停在 durable splice、不跨批次泄漏、下一趟才落盘并抵达请求
/// （上游 <c>packages/core/agent-loop/tests/contract-regressions.spec.ts</c> 的
/// <c>describe('abort during tool execution ends the turn')</c> <c>:206</c>／<c>:259</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：第十六次「旧判断被证伪后回头重判它压住的其它族」。</b>
/// §261（<c>05-roadmap.md</c> 28116 与 <c>AbortedToolBatchContextsTests.cs</c> 类头注 ⑨）
/// 把这两条写成「<c>Promise.withResolvers</c>／<c>fiber.dispose()</c>／<c>exec.signal</c>
/// 那两条本片不取，留余账」；§267（29280）又把它们与 <c>:375</c> 捆成
/// 「三条要挂工具、两套 fiber 拆解夹具且跨 describe」。§294 已经用
/// 「<b>夹具重会被自己那片证伪</b>」推翻了 <c>:375</c>，却<b>没有回头重判它压住的
/// <c>:206</c>／<c>:259</c></b>。此后 §296／§297／§298 三张选片表一路判成
/// 「与 <c>AbortedToolBatchContextsTests</c> 高度重叠」「核心观察面已被当正对照判过」
/// 「<c>FirstThenAborterScript</c> 夹具同族」。逐格一撞，三句都说反了：
/// </para>
/// <para>
/// ① <b>§298 自己写下的「差别只在 <c>DisposedAgentCancel</c> 与落盘 splice 事件」
/// 恰恰是 <c>:206</c> 四格断言里的两格</b>：<c>turn/end.data.reason ==
/// {kind:'aborted',reason:{kind:'disposed'}}</c> 与
/// <c>snapshotEvents().flatMap(agent/inbox/spliced &amp;&amp; target==='next-step'
/// ? [inserted.map(inboxText)] : []).at(-1) == ['accepted result context during disposal']</c>。
/// 既有 <c>ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort</c> 判的是
/// <b>活 <c>Inbox.NextStep</c> 列表</b>与 <c>AbortedTurnEnd(UserAgentCancel)</c>，
/// 而 <c>:206</c> 判的是<b>已落盘的 splice 事件</b>与 <b>disposed 终局</b>；
/// 前者抹不掉历史、后者是「拆解不是失败」的另一条收口。按 §198「判重数到格」，
/// 「同一条接缝」≠「同一格观察点」。② <b>夹具同族 ≠ 观察点判过</b>（§289 先例）：
/// <c>:259</c> 的 <c>FirstThenAborterScript</c> 虽然就在 <c>AbortedToolBatchContextsTests</c>
/// 里，但 §261 三条<b>从不跑第二趟</b>；<c>:259</c> 的独有观察点是
/// 「先取消一个工具批次，再在 <b>turn 2</b> 的 <c>agent/pre-step</c> 里
/// <c>await next()</c> 追加 <c>new turn context</c>，第一条注入消息逐字是它，
/// 且 <c>requests[1]</c> 含它」。③ <b>「上游没断过的那半」</b>：<c>:259</c> 的
/// <c>aborter</c> 在<b>第一条</b>取消，于是 <c>second</c> 根本不执行 ——
/// §261 T2 是「后一条取消、两条都执行」，正好是同一条规则的另一半。
/// 三条按观察点拆，<b>不虚增报数</b>（§289／§291–§298 先例）。
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复，逐一点名：</b>
/// ① <c>AbortedToolBatchContextsTests.ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort</c>
/// 用 <c>UserAgentCancel</c>、工具体内<b>同步</b>取消、判活 <c>NextStep</c> 与二次唤醒后落盘；
/// ② <c>...RecordsBothResultsButNoInjectedContextWhenALaterCallAbortsTheBatch</c>
/// 是「后一条取消、两条结果都在、context 被 <c>Inbox.Clear()</c> 一起清掉」；
/// ③ <c>StagedPreStepInputTests</c> 三条用 TCS <b>挂住决策</b>，判的是
/// 决策挂住期间塞进 inbox 的 staged 输入，从不改写 decision 的 messages；
/// ④ <c>PreStepPayloadTests.AnEnterWithAdditionalMessagesRecordsSeparateSources</c>
/// 是<b>单趟</b> enter 加料、<b>直接构造</b> <c>new EnterPreStep([.. payload.Messages, extra])</c>，
/// 没走 <c>next()</c> 的默认内层、也不判「上一批次没有泄漏」；
/// ⑤ <c>ReactLoopAgentTests.APreStepListenerCanRewriteTheMessages</c> 是整批替换。
/// ⇒ 「post-execute context 停在 inbox 判过」「pre-step 加料判过」≠
/// 「拆解终局／落盘 splice 末条／跨批次不泄漏／<c>next()</c> 加料抵达第二趟请求」判过。
/// </para>
/// <para>
/// <b>形状差（写明等价物、改钉等价后果、不新增号）：</b>
/// 上游 <c>Promise.withResolvers</c> ＋ <c>exec.signal.addEventListener('abort', resolve)</c>
/// ⇒ <c>TaskCompletionSource</c> 的 <c>started</c> 闸门 ＋
/// <c>Task.Delay(Infinite, run.Signal.Token)</c> 捕 <c>OperationCanceledException</c>
/// 后工具体照常结算（§287／§294 同款）；<c>fiber.dispose()</c> ⇒
/// <c>Cancel(new DisposedAgentCancel())</c>（§258 已确认）；
/// <c>setTimeout(30)</c> ⇒ <c>WaitBoundedAsync</c> 有界等待（<c>Task.WhenAny</c> 判赢家）；
/// <c>disposeInjection()</c> ⇒ 一次性 <c>appended</c> 标志（只注入一次，
/// 与真注销在「后续回合不再加料」这一后果上等价）；
/// <c>await next()</c> ⇒ <c>AgentEvents.SettleAsync&lt;PreStepDecision&gt;(next())</c>；
/// <c>{...decision, messages:[...decision.messages, ctx]}</c> ⇒
/// <c>enter with { Messages = [.. enter.Messages, ctx] }</c>（保留
/// <c>StartsRequestSeries</c> 等其它字段，不整批换掉）；
/// <c>JSON.stringify(requests[1].messages).toContain</c> ⇒ <c>RequestText</c>
/// 拼文本块（<c>C295</c> 无等价物，改钉等价后果）；
/// <c>{kind:'test'}</c> 来源 ⇒ <c>OpaqueMessageSource("test", ...)</c>（§260／§261 同款）。
/// 均为夹具写法等价物／等价后果，<c>diff_register.py check</c> 不新增号。
/// </para>
/// <para>
/// <b>⚠️ 补格（上游没断过的那半）：</b> T1 补工具体恰好执行 1 次、
/// post-execute 恰好调用 1 次、<c>tool/result</c> 一条且 callId 是 <c>c1</c>、
/// 请求恰好一趟、状态 Idle —— 少了这些，「context 根本没被造出来」也全绿
/// （§261 第一轮 M4 实测）；并补「工具体 inject 先 splice、拆解后 post-execute
/// 再 splice」两条逐格 —— 上游 <c>.at(-1)</c> 钉的是末位那条，位置本身也是判据
/// （首跑实测写成 <c>Assert.Single</c> 是错的，按实测改成两条逐格）。
/// T2 补 <c>aborter</c> 执行 1 次／<c>second</c> 零次的正对照、
/// <c>turn/start</c>／<c>turn/end</c> 各一条、请求一趟、
/// <c>AbortedTurnEnd(UserAgentCancel)</c>、Idle。
/// T3 补监听器恰好调用 1 次（只在第二趟）、请求恰好两趟、
/// <b>第一趟请求不含 <c>new turn context</c></b>、两条 <c>turn/start</c>／<c>turn/end</c>、
/// 用户消息逐字、第二趟 <c>CompletedTurnEnd</c>、Idle。
/// <b>断言写在动作后果上；否定断言配正对照；成功／默认路径要走过。</b>
/// </para>
/// </remarks>
public sealed class InjectionDeferralAcrossTurnsTests
{
    private static SessionId Sid(string value) => new(value);

    private static UserMessage Message(string text) =>
        Messages.CreateUserMessage([new TextBlock(text)]);

    /// <summary>上游 <c>declare module</c> 扩展出来的测试来源（§260／§261 同款）。</summary>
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

    /// <summary>装一整套驱动服务（与 §261／§293 同形）。</summary>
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

        // ⚠️ 顺序不能换：ToolRuntime.Plugin 依赖 SystemPrompt 在 ctx 上提供的服务
        // （§261 StartDriverAsync 同形）。内联到 ReactLoopAgent 构造里会让
        // ctx.Get<ToolRuntime>(...) 返回 null。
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

    /// <summary>
    /// <c>:259</c> 的双调用脚本：<b>下标 0 的 <c>aborter</c> 先取消</b>，
    /// 下标 1 的 <c>second</c> 不许执行（与 §261 T2「后一条取消」正好相反）。
    /// </summary>
    /// <returns>适配器脚本的一趟。</returns>
    private static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> AborterThenSecondScript() =>
        Chunks(
            new BlockStartChunk(0, "tool-call"),
            new BlockEndChunk(0, new ToolCallBlock(new ToolCallId("c1"), "aborter", "{}")),
            new BlockStartChunk(1, "tool-call"),
            new BlockEndChunk(1, new ToolCallBlock(new ToolCallId("c2"), "second", "{}")),
            new FinishChunk(ToolCallsFinish.Instance));

    /// <summary>给定一批 chunk，逐字照上游 <c>MockAdapter</c> 的流式脚本。</summary>
    /// <param name="chunks">这一趟要交付的 chunk。</param>
    /// <returns>适配器脚本的一趟。</returns>
    private static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> Chunks(
        params StreamChunk[] chunks) =>
        _ => ScriptedAdapter.Yield(chunks);

    /// <summary>从一条消息里读出唯一的文本块内容。</summary>
    /// <param name="message">消息。</param>
    /// <returns>文本。</returns>
    private static string Text(UserMessage message) =>
        Assert.IsType<TextBlock>(Assert.Single(message.Content)).Text;

    /// <summary>会话日志里"注入的"用户消息文本（来源不是 user）。</summary>
    /// <param name="session">会话。</param>
    /// <returns>按落盘顺序的文本。</returns>
    private static List<string> InjectedTexts(Session session) =>
        [.. session.SnapshotEvents().OfType<UserMessageEvent>()
            .Where(entry => entry.Message.Source.Kind != "user")
            .Select(entry => Text(entry.Message))];

    /// <summary>会话日志里<b>用户来源</b>的消息文本（注入的 test 来源另见 <c>InjectedTexts</c>）。</summary>
    /// <param name="session">会话。</param>
    /// <returns>按落盘顺序的文本。</returns>
    private static List<string> UserTexts(Session session) =>
        [.. session.SnapshotEvents().OfType<UserMessageEvent>()
            .Where(entry => entry.Message.Source.Kind == "user")
            .Select(entry => Text(entry.Message))];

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

    /// <summary>有界等待：<c>Task.WhenAny</c> 判赢家，不许无限挂住。</summary>
    /// <param name="pending">要等的任务。</param>
    /// <param name="label">出问题时点名用。</param>
    private static async Task WaitBoundedAsync(Task pending, string label)
    {
        var winner = await Task.WhenAny(pending, Task.Delay(TimeSpan.FromSeconds(10)));
        Assert.True(ReferenceEquals(winner, pending), $"{label} 没有在有界时间内完成");
        await pending;
    }

    /// <summary>跑完 <c>:259</c> 的第一趟：第一条工具取消整个批次。</summary>
    /// <param name="stack">那一套。</param>
    /// <param name="aborterExecutions">aborter 执行次数。</param>
    /// <param name="secondExecutions">second 执行次数。</param>
    /// <returns>可等待的任务。</returns>
    private static async Task RunCancelledBatchAsync(
        DriverStack stack,
        Action<int>? aborterExecutions = null,
        Action<int>? secondExecutions = null)
    {
        var aborter = 0;
        var second = 0;
        RegisterTool(stack, "aborter", (_, _) =>
        {
            Interlocked.Increment(ref aborter);
            stack.Agent.Cancel(new UserAgentCancel());
            return Task.FromResult<object?>("done");
        });
        RegisterTool(stack, "second", (_, _) =>
        {
            Interlocked.Increment(ref second);
            return Task.FromResult<object?>("must not run");
        });

        stack.Agent.Followup(Message("leave an unmatched historical call"));
        await stack.Agent.WhenIdleAsync();
        aborterExecutions?.Invoke(Volatile.Read(ref aborter));
        secondExecutions?.Invoke(Volatile.Read(ref second));
    }

    /// <summary>上游 <c>:259</c> 的 <c>disposeInjection()</c> 等价物：只在 turn 2 加料一次。</summary>
    /// <param name="args">前步事件参数。</param>
    /// <param name="calls">监听器调用计数。</param>
    /// <param name="appended">是否已加料。</param>
    /// <returns>瀑布交回的决定。</returns>
    private static async Task<PreStepDecision> AppendOnSecondTurnAsync(
        object?[] args,
        StrongBox<int> calls,
        StrongBox<int> appended)
    {
        var payload = Assert.IsType<AgentPreStepPayload>(args[0]);
        var next = (Func<object?>)args[^1]!;
        var decision = await AgentEvents.SettleAsync<PreStepDecision>(next());
        Interlocked.Increment(ref calls.Value);

        if (payload.Turn != 2 || decision is not EnterPreStep enter
            || Interlocked.Exchange(ref appended.Value, 1) != 0)
        {
            return decision;
        }

        var injected = Messages.CreateUserMessage(
            [new TextBlock("new turn context")], Source());
        return enter with { Messages = [.. enter.Messages, injected] };
    }

    /// <summary>
    /// 上游 <c>:206</c>：拆解取消挂在工具执行里时，post-execute 带回来的
    /// context 停在<b>已落盘的 splice 事件</b>末条、不落盘、不再开第二个回合，
    /// 且终局是 <c>aborted/disposed</c>。
    /// </summary>
    [Fact]
    public async Task ADisposalCancellationParksTheResultContextInTheLastDurableSplice()
    {
        var stack = await StartAsync(ToolCallScript("c1", "waiter"));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var executions = 0;
        RegisterTool(stack, "waiter", async (_, run) =>
        {
            Interlocked.Increment(ref executions);
            stack.Agent.Inject(Messages.CreateUserMessage(
                [new TextBlock("accepted before disposal")], Source()));
            started.TrySetResult();
            try
            {
                // 上游 `signal.addEventListener('abort', resolve)` 的等价物。
                await Task.Delay(Timeout.InfiniteTimeSpan, run.Signal.Token);
            }
            catch (OperationCanceledException)
            {
                // 取消之后工具体照常结算，post-execute 才拿得到结果。
            }

            return "done";
        });

        var postCalls = 0;
        _ = stack.Ctx.On(ToolEvents.PostExecute, args =>
        {
            Interlocked.Increment(ref postCalls);
            var context = Messages.CreateUserMessage(
                [new TextBlock("accepted result context during disposal")], Source());
            return new PostToolDecision.AcceptContent(null, [context]);
        });

        stack.Agent.Followup(Message("go"));
        await WaitBoundedAsync(started.Task, "waiter 已进入工具执行");
        stack.Agent.Cancel(new DisposedAgentCancel());
        await stack.Agent.WhenIdleAsync();

        // 正对照：这一次真的走到了工具体与 post-execute，context 不是凭空来的。
        Assert.Equal(1, Volatile.Read(ref executions));
        Assert.Equal(1, Volatile.Read(ref postCalls));
        var result = Assert.Single(stack.Session.SnapshotEvents().OfType<ToolResultEvent>());
        Assert.Equal("c1", result.Message.ToolCallId.Value);
        Assert.Single(stack.Adapter.Requests);

        // 上游 `toEqual([])`：注入的 user/message 一条都没有。
        Assert.Empty(InjectedTexts(stack.Session));

        // 上游 `.at(-1)` 那格：落盘的 next-step splice 末条 inserted 逐字。
        var nextStepSplices = stack.Session.SnapshotEvents()
            .OfType<AgentInboxSplicedEvent>()
            .Where(entry => entry.Target == InboxTarget.NextStep && entry.Inserted.Count > 0)
            .ToList();
        // ⚠️ 首跑实测两条（不是一条）：工具体里的 inject 先 splice 一条，
        // 拆解之后才到的 post-execute context 再 splice 一条。上游 `.at(-1)`
        // 钉的正是「拆解之后才到的那条在末位」，位置本身就是判据。
        Assert.Equal(2, nextStepSplices.Count);
        Assert.Equal(
            ["accepted before disposal"],
            [.. nextStepSplices[0].Inserted.Select(Text)]);
        Assert.Equal(
            ["accepted result context during disposal"],
            [.. nextStepSplices[^1].Inserted.Select(Text)]);

        // 上游 `turn/start` 恰好一条、`turn/end` reason 是 aborted/disposed。
        Assert.Single(stack.Session.SnapshotEvents().OfType<TurnStartEvent>());
        Assert.Equal(
            [new AbortedTurnEnd(new DisposedAgentCancel())],
            Endings(stack.Session));
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>
    /// 上游 <c>:259</c> 前半：<b>第一条</b>工具就取消整个批次时，
    /// 第二条不执行、没有注入落盘，且不给后续回合留下任何注入上下文。
    /// </summary>
    [Fact]
    public async Task ACancelledToolBatchLeavesNoInjectedContextForTheFollowingTurn()
    {
        var stack = await StartAsync(AborterThenSecondScript(), TextScript("later turn"));
        var aborter = 0;
        var second = 0;
        await RunCancelledBatchAsync(
            stack,
            value => aborter = value,
            value => second = value);

        // 正对照与否定面：取消发生在第一条 ⇒ 第二条根本没被派发。
        Assert.Equal(1, aborter);
        Assert.Equal(0, second);
        Assert.Empty(InjectedTexts(stack.Session));
        Assert.Equal(["leave an unmatched historical call"], UserTexts(stack.Session));

        Assert.Single(stack.Session.SnapshotEvents().OfType<TurnStartEvent>());
        Assert.Equal([new AbortedTurnEnd(new UserAgentCancel())], Endings(stack.Session));
        Assert.Single(stack.Adapter.Requests);
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>
    /// 上游 <c>:259</c> 后半：取消批次之后的<b>第二趟</b>，
    /// <c>agent/pre-step</c> 先 <c>next()</c> 再追加的 <c>new turn context</c>
    /// 是第一条注入消息、只加料一次，且只出现在第二趟请求里。
    /// </summary>
    [Fact]
    public async Task ASecondTurnPreStepAppendReachesOnlyThatTurnsRequest()
    {
        var stack = await StartAsync(AborterThenSecondScript(), TextScript("later turn"));
        await RunCancelledBatchAsync(stack);

        var calls = new StrongBox<int>(0);
        var appended = new StrongBox<int>(0);
        _ = stack.Ctx.On(AgentEventNames.PreStep, args =>
            AppendOnSecondTurnAsync(args, calls, appended));

        stack.Agent.Followup(Message("start a text-only turn"));
        await stack.Agent.WhenIdleAsync();

        // 正对照：监听器只在第二趟被调用一次，且真的加过料。
        Assert.Equal(1, calls.Value);
        Assert.Equal(1, appended.Value);

        // 上游 `flatMap(...)[0].toEqual([{type:'text',text:'new turn context'}])`。
        var injected = stack.Session.SnapshotEvents().OfType<UserMessageEvent>()
            .Where(entry => entry.Message.Source.Kind != "user")
            .ToList();
        Assert.Equal(
            [new TextBlock("new turn context")],
            Assert.Single(injected).Message.Content);

        // 上游 `JSON.stringify(adapter.requests[1].messages).toContain('new turn context')`。
        Assert.Equal(2, stack.Adapter.Requests.Count);
        Assert.Contains("new turn context", RequestText(stack.Adapter.Requests[1]), StringComparison.Ordinal);
        Assert.DoesNotContain("new turn context", RequestText(stack.Adapter.Requests[0]), StringComparison.Ordinal);

        // 补格：两趟各自开一个平衡回合，用户消息逐字，第二趟 completed。
        Assert.Equal(
            ["leave an unmatched historical call", "start a text-only turn"],
            UserTexts(stack.Session));
        Assert.Equal(2, stack.Session.SnapshotEvents().OfType<TurnStartEvent>().Count());
        Assert.Equal(2, Endings(stack.Session).Count);
        Assert.IsType<CompletedTurnEnd>(Endings(stack.Session)[^1]);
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
