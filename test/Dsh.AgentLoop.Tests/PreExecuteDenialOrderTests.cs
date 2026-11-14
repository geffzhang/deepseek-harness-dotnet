namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;

/// <summary>
/// 同一批三条工具调用里，放行／策略拒绝／前步监听器抛错三档按模型序落盘
/// （上游 <c>packages/core/agent-loop/tests/tool-calls.spec.ts:411</c>，真入口三条）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：§426 按 §198 重判 §425 尾三格半空格。</b> `:725` 要拦「记录补偿结果」
/// 那一次写，但本仓 prepare 失败时<b>零 <c>tool/result</c></b>（§303 实测，
/// 补偿只在 resume／fork 边界）⇒ 这一刻没有落差，换落点；`:360` 要另造
/// gated 乱序结算世界判 <c>pre</c>／<c>post</c> 两条数组，与本片不同族、留下片；
/// `:411` 的<b>三档组合</b>最实：本仓逐格点名既有判据 ——
/// ① <c>ToolInterceptionContextsTests.DenyShortCircuitsDispatchIntoAnIsErrorResultTheModelSees</c>
/// 是<b>单档 deny</b>（一次调用、一条结果）；
/// ② <c>ToolResultPayloadTests.ForwardsAToolHarnessErrorOntoTheToolResultEvent</c>
/// 是<b>单档工具体抛错</b>；
/// ③ <c>ToolRuntimePipelineTests</c>／<c>ToolRuntimeStagedTests</c> 在工具运行时层判
/// <c>ToolExecutionResult</c>，不判三条 <c>tool/result</c> 的模型序、不判 <c>post</c>
/// 数组只到 c2、不判「只有 c1 真派发」。
/// ⇒ <b>「单档判过」≠「三档同一回合逐位对撞」</b>（§198「属性组合 ≠ 固定单点」）。
/// </para>
/// <para>
/// <b>形状差（写明等价物、改钉等价后果、不新增差异号）：</b>
/// 上游 <c>gatedParallelTool('p')</c> ＋ <c>until(() =&gt; gated.started.length === 1)</c>
/// ⇒ 本仓不需要闸门：c2 在 <c>pre-execute</c> 被 deny、c3 在 <c>pre-execute</c> 抛错，
/// 两条根本不会进派发，<c>WhenIdleAsync()</c> 即可等到收敛（造情形手段不同，观察面相同）；
/// 上游 <c>info: { name, code, reason }</c> ⇒ 本仓
/// <c>new ToolErrorInfo(Name, Code, Reason)</c> 一比一；
/// 上游 <c>post-execute</c> 的 <c>next()</c> ⇒ <c>((Func&lt;object?&gt;)args[^1]!)()</c>；
/// 上游 <c>events(agent)</c> ⇒ <c>Session.SnapshotEvents()</c>；
/// 夹具参数写成合法的 <c>{"id":"1"}</c>（§256 同款 schema 校验形状差）。
/// </para>
/// <para>
/// <b>⚠️ 探针先于判据（§305）：</b> 临时 <c>_Probe426.cs</c> 实测
/// <c>pre=[c1,c2,c3]</c>、<c>post=[c1,c2]</c>、<c>started=[1]</c>、两条请求、Idle、
/// 三条 <c>tool/result</c> 按模型序（c1 <c>completed</c>／<c>IsError=false</c>、
/// c2 <c>Error: blocked by policy</c> ＋ 结构化 <c>ToolResultError</c>、
/// c3 <c>Error: pre exploded</c> ＋ <c>Error=null</c>）、<c>CompletedTurnEnd</c>，
/// 第二趟请求带着三类文本。<b>deny 走 <c>StepKind.PostResult</c> 会进
/// <c>post-execute</c>，pre 抛错不会</b> —— 这正是上游 <c>post=['c1','c2']</c> 的成因。
/// </para>
/// <para>
/// <b>⚠️ 判据补格（上游没断过的那一半）：</b> 上游只判三档结果与两条数组，
/// <b>「把整条工具链废掉」也可能凑出形状</b> ⇒ 每条配正对照：助手确实声明过三条调用、
/// 三条 <c>tool/call</c> 真落盘、两趟请求、<c>completed</c>／Idle；第三条另配
/// 「撤掉注入后同一夹具三条都真跑」的独立世界。位置也是判据：每条 <c>tool/result</c>
/// 紧跟自己的 <c>tool/call</c>，且都在唯一的 <c>turn/end</c> 之前。
/// </para>
/// </remarks>
public sealed class PreExecuteDenialOrderTests
{
    private const string DenyText = "Error: blocked by policy";
    private const string ExplodedText = "Error: pre exploded";
    private const string SuccessText = "completed";

    private static SessionId Sid(string value) => new(value);

    private static UserMessage Message(string text) =>
        Messages.CreateUserMessage([new TextBlock(text)]);

    /// <summary>脚本化适配器（与 §260／§262／§425 同形）。</summary>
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
    }

    /// <summary>装好的一整套；三张观察表在收敛之后只读。</summary>
    /// <param name="Ctx">上下文。</param>
    /// <param name="Agent">循环真入口。</param>
    /// <param name="Session">被驱动的会话。</param>
    /// <param name="Adapter">脚本化适配器。</param>
    /// <param name="Pre">前步监听器看到的调用序。</param>
    /// <param name="Post">后步监听器看到的调用序。</param>
    /// <param name="Started">真正跑过工具体的参数 id。</param>
    private sealed record Stack(
        Context Ctx,
        ReactLoopAgent Agent,
        Session Session,
        ScriptedAdapter Adapter,
        List<string> Pre,
        List<string> Post,
        List<string> Started);

    /// <summary>
    /// 装一整套驱动服务；<paramref name="inject"/> 是「三档组合」与「成功路径正对照」
    /// 之间唯一的变量，两张监听器在两个世界里都在场、都在记账。
    /// </summary>
    /// <param name="inject">是否在 c2 上 deny、在 c3 上抛错。</param>
    /// <returns>装好的一套。</returns>
    private static async Task<Stack> StartAsync(bool inject)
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

        var started = new List<string>();
        _ = tools.At(ctx).Register(DefineTool.Create(new DefineToolOptions
        {
            Name = "p",
            Description = string.Empty,
            Parameters = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["id"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" },
            },
            Output = new ToolOutputSpec(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" },
                (_, value) => [new TextBlock(value as string ?? string.Empty)]),
            Execute = (args, _) =>
            {
                lock (started)
                {
                    started.Add((string)((IReadOnlyDictionary<string, object?>)args!)["id"]!);
                }

                return Task.FromResult<object?>(SuccessText);
            },
        }));

        var pre = new List<string>();
        var post = new List<string>();
        _ = ctx.On(ToolEvents.PreExecute, args =>
        {
            var exec = Assert.IsType<ToolExecution>(args[0]);
            lock (pre)
            {
                pre.Add(exec.CallId.Value);
            }

            if (inject && exec.CallId.Value == "c2")
            {
                return PreToolDecisions.Deny(
                    "blocked by policy",
                    new ToolErrorInfo(
                        "AutoReviewDeniedError",
                        "AUTO_REVIEW_DENIED",
                        "exact scope was not authorized"));
            }

            if (inject && exec.CallId.Value == "c3")
            {
                throw new InvalidOperationException("pre exploded");
            }

            return ((Func<object?>)args[^1]!)();
        });
        _ = ctx.On(ToolEvents.PostExecute, args =>
        {
            var exec = Assert.IsType<ToolExecution>(args[0]);
            lock (post)
            {
                post.Add(exec.CallId.Value);
            }

            return ((Func<object?>)args[^1]!)();
        });

        var adapter = new ScriptedAdapter([ThreeCalls(), TextScript("done")]);
        var llm = new LlmRuntime(ctx);
        _ = llm.RegisterAdapter(["mock"], adapter);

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

        return new Stack(ctx, agent, session, adapter, pre, post, started);
    }

    /// <summary>上游 <c>multiCall</c> 三条的等价物。</summary>
    /// <returns>适配器脚本的一趟。</returns>
    private static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> ThreeCalls() =>
        Chunks(
            new BlockStartChunk(0, "tool-call"),
            new ToolCallDeltaChunk(0, new ToolCallId("c1"), "p", "{\"id\":\"1\"}"),
            new BlockEndChunk(0, new ToolCallBlock(new ToolCallId("c1"), "p", "{\"id\":\"1\"}")),
            new BlockStartChunk(1, "tool-call"),
            new ToolCallDeltaChunk(1, new ToolCallId("c2"), "p", "{\"id\":\"2\"}"),
            new BlockEndChunk(1, new ToolCallBlock(new ToolCallId("c2"), "p", "{\"id\":\"2\"}")),
            new BlockStartChunk(2, "tool-call"),
            new ToolCallDeltaChunk(2, new ToolCallId("c3"), "p", "{\"id\":\"3\"}"),
            new BlockEndChunk(2, new ToolCallBlock(new ToolCallId("c3"), "p", "{\"id\":\"3\"}")),
            new UsageChunk(new TokenUsage(10, 5)),
            new FinishChunk(ToolCallsFinish.Instance));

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
    /// <returns>脚本的一趟。</returns>
    private static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> Chunks(
        params StreamChunk[] chunks) =>
        _ => Yield(chunks);

    private static async IAsyncEnumerable<StreamChunk> Yield(StreamChunk[] chunks)
    {
        foreach (var chunk in chunks)
        {
            yield return chunk;
        }

        await Task.CompletedTask;
    }

    /// <summary>唤醒一次，并等它收敛。</summary>
    /// <param name="stack">那一套。</param>
    /// <param name="text">这一趟说的话。</param>
    /// <returns>判据的完成。</returns>
    private static async Task SendAsync(Stack stack, string text)
    {
        stack.Agent.Followup(Message(text));
        await stack.Agent.WhenIdleAsync();
    }

    /// <summary>结果消息里唯一的文本块内容。</summary>
    /// <param name="result">那条工具结果。</param>
    /// <returns>文本。</returns>
    private static string Text(ToolResultEvent result) =>
        Assert.IsType<TextBlock>(Assert.Single(result.Message.Content)).Text;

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
    /// 三档只有 c1 真派发；<c>pre</c> 看到三条、<c>post</c> 只到 c2，
    /// 三条 <c>tool/result</c> 仍按模型序落盘。
    /// </summary>
    /// <returns>判据的完成。</returns>
    [Fact]
    public async Task DenyAndPreErrorStopDispatchButKeepAllThreeResultsInModelOrder()
    {
        var stack = await StartAsync(inject: true);
        await SendAsync(stack, "go");

        Assert.Equal(["1"], stack.Started);
        Assert.Equal(["c1", "c2", "c3"], stack.Pre);
        Assert.Equal(["c1", "c2"], stack.Post);

        var log = stack.Session.SnapshotEvents().ToList();
        var calls = log.OfType<ToolCallEvent>().ToList();
        var results = log.OfType<ToolResultEvent>().ToList();
        Assert.Equal(["c1", "c2", "c3"], [.. calls.Select(call => call.CallId.Value)]);
        Assert.Equal(["c1", "c2", "c3"], [.. results.Select(result => result.Message.ToolCallId.Value)]);

        // 正对照：三条调用确实由模型声明过，且回合真的跑完、没有把工具链掐掉。
        var declared = log
            .OfType<AssistantMessageEvent>()
            .SelectMany(entry => entry.Message.Content.OfType<ToolCallBlock>())
            .Select(block => block.Id.Value)
            .ToList();
        Assert.Equal(["c1", "c2", "c3"], declared);
        Assert.Equal(2, stack.Adapter.Requests.Count);
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
        Assert.IsType<CompletedTurnEnd>(Assert.Single(log.OfType<TurnEndEvent>()).Reason);
    }

    /// <summary>
    /// deny 的结构化错误逐字段落到第二条，pre 抛错只落成一条无身份的
    /// <c>isError</c> 结果；三条结果各自紧跟自己的 <c>tool/call</c>，都在 <c>turn/end</c> 之前。
    /// </summary>
    /// <returns>判据的完成。</returns>
    [Fact]
    public async Task ADenyCarriesItsStructuredErrorWhileAPreErrorDoesNot()
    {
        var stack = await StartAsync(inject: true);
        await SendAsync(stack, "go");

        var log = stack.Session.SnapshotEvents().ToList();
        var calls = log.OfType<ToolCallEvent>().ToList();
        var results = log.OfType<ToolResultEvent>().ToList();
        Assert.Equal(3, results.Count);

        // 第一档：正常派发，成功结果、无错误载荷。
        Assert.False(results[0].Message.IsError);
        Assert.Null(results[0].Error);
        Assert.Equal(SuccessText, Text(results[0]));

        // 第二档：deny 的理由与结构化身份都物化了（上游 `results[1].data.error` 三格）。
        Assert.True(results[1].Message.IsError);
        var deny = Assert.IsType<ToolResultError>(results[1].Error);
        Assert.Equal("AutoReviewDeniedError", deny.Name);
        Assert.Equal("AUTO_REVIEW_DENIED", deny.Code);
        Assert.Equal("exact scope was not authorized", deny.Reason);
        Assert.Equal(DenyText, Text(results[1]));

        // 第三档：pre 监听器抛的异常折成 `isError` 结果，但没有结构化身份。
        Assert.True(results[2].Message.IsError);
        Assert.Null(results[2].Error);
        Assert.Equal(ExplodedText, Text(results[2]));

        // 位置也是判据：每条结果紧跟自己的 tool/call，且都在唯一的 turn/end 之前。
        var endIndex = log.FindIndex(entry => entry is TurnEndEvent);
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(log.IndexOf(calls[i]) + 1, log.IndexOf(results[i]));
            Assert.True(log.IndexOf(results[i]) < endIndex);
        }
    }

    /// <summary>
    /// 第二趟请求按模型序带着三类文本；撤掉注入后同一套夹具三条都真跑、三条都成功 ——
    /// 少了这个独立世界的正对照，「把整条工具链废掉」也能凑出前两格的形状。
    /// </summary>
    /// <returns>判据的完成。</returns>
    [Fact]
    public async Task TheTurnSettlesAndTheModelSeesAllThreeOutcomes()
    {
        var injected = await StartAsync(inject: true);
        await SendAsync(injected, "go");

        var followup = RequestText(injected.Adapter.Requests[1]);
        var first = followup.IndexOf(SuccessText, StringComparison.Ordinal);
        var second = followup.IndexOf(DenyText, StringComparison.Ordinal);
        var third = followup.IndexOf(ExplodedText, StringComparison.Ordinal);
        Assert.True(first >= 0 && second > first && third > second);

        // 独立世界的成功路径正对照：同一套夹具，只是不注入两档失败。
        var clean = await StartAsync(inject: false);
        await SendAsync(clean, "go");

        Assert.Equal(["1", "2", "3"], clean.Started);
        Assert.Equal(["c1", "c2", "c3"], clean.Pre);
        Assert.Equal(["c1", "c2", "c3"], clean.Post);

        var cleanResults = clean.Session.SnapshotEvents().OfType<ToolResultEvent>().ToList();
        Assert.Equal(3, cleanResults.Count);
        foreach (var result in cleanResults)
        {
            Assert.False(result.Message.IsError);
            Assert.Null(result.Error);
            Assert.Equal(SuccessText, Text(result));
        }

        Assert.Equal(2, clean.Adapter.Requests.Count);
        Assert.Equal(AgentStatus.Idle, clean.Agent.Status);
        Assert.IsType<CompletedTurnEnd>(
            Assert.Single(clean.Session.SnapshotEvents().OfType<TurnEndEvent>()).Reason);
    }
}
