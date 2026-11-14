namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Ptc.Runtime;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;

/// <summary>
/// PTC 模式下模型直呼原生工具：工具体一次没跑，会话仍落一条 UNKNOWN_TOOL 结果
/// （上游 <c>packages/core/agent-loop/tests/tool-calls.spec.ts:909</c>，真入口三条）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：§425 按 §198 逐格判重后取「单元判据 ≠ 入口判据」那一格。</b>
/// 上游 <c>:909</c> 走 <c>ptcModeHarness(adapter)</c> → <c>ctx.agentLoop.create(...)</c>
/// → <c>followup</c> → <c>waitForIdle</c>，判两件事：<c>toolInvoked === false</c>
/// 与 <c>events(agent)</c> 里那条 <c>tool/result</c> 的
/// <c>{ name: 'ToolNotFoundError', code: 'UNKNOWN_TOOL' }</c>。
/// 本仓逐格点名为何全都不是等价物：①
/// <c>Dsh.Tools.Tests/ModelPresentationTests.DeniesAModelDirectCallUnderPtcWithTheRouteInTheMessage</c>
/// 只判 <c>ToolRuntime.ExecuteAsync</c> 的返回值，<b>既不判工具体没跑、也不落会话日志</b>；
/// ② <c>PerAgentPresentationTests</c> 一族判的是呈现表与派发表的形状，不经过
/// <c>ReactLoopAgent.DispatchToolCallsAsync</c>；③ <c>RunCodeAbortTests</c> 判的是
/// <b>预先中止</b>的折叠调用（<c>ABORTED_BEFORE_DISPATCH</c>），不是 <c>UNKNOWN_TOOL</c>；
/// ④ <c>Dsh.AgentLoop.Tests/ToolInterceptionContextsTests.DenyShortCircuitsDispatchIntoAnIsErrorResultTheModelSees</c>
/// 是 <c>native</c> 部署下策略门的 <c>deny</c>，错码与成因都不同。
/// ⇒ <b>「运行时判过 / 呈现表判过 / 取消路径判过」≠「循环真入口把拒绝落进会话」</b>。
/// </para>
/// <para>
/// <b>形状差（写明等价物、改钉等价后果、不新增差异号）：</b>
/// 上游 <c>ctx.plugin(ToolRuntime, { mode: 'ptc' })</c> ＋ <c>FakePtcRuntime</c>
/// ⇒ 本仓 <c>new ToolRuntime(ctx, new ToolRuntimeConfig(Mode: Ptc))</c> ＋
/// 一个只会返回空日志的 <c>PtcRuntime</c> 子类（<c>WireSchemas</c> 在 PTC 分支
/// <c>RequirePtcRuntime</c> 是硬依赖，不挂它装配就失败）；
/// <c>ctx.agentLoop.create</c> ⇒ 直接 <c>new ReactLoopAgent(...)</c>（§237 起的惯例，
/// <c>C264</c> 已有插件装载层但本片判的是循环落盘，不旁生装配差异）；
/// <c>waitForIdle</c> ⇒ <c>WhenIdleAsync()</c>（§254）；
/// <c>events(agent).find(e =&gt; e.type === 'tool/result')</c> ⇒
/// <c>Session.SnapshotEvents().OfType&lt;ToolResultEvent&gt;()</c>；
/// 上游夹具的 <c>file_path</c>／<c>content</c> 两个参数 ⇒ 本仓 <c>DefineTool.Create</c>
/// 要过作者 schema 校验，写成一个合法的 <c>text</c> 参数（§256 同款夹具写法形状差）。
/// </para>
/// <para>
/// <b>⚠️ 探针先于判据（§305）：</b> 临时 <c>_Probe425.cs</c> 实测两档，
/// PTC 档 <c>executions=0</c>、<c>header.tools=[run_code]</c>、<c>ToolResultEvent</c>
/// 一条且 <c>ToolResultError { Name = ToolNotFoundError, Code = UNKNOWN_TOOL, Reason =  }</c>、
/// <c>CompletedTurnEnd</c>、第二趟请求带着逐字拒绝文案；Native 档
/// <c>executions=1</c>、<c>header.tools=[write]</c>、结果 <c>written</c>。
/// 所以「折叠只 advertise run_code」与「工具体在 native 档真跑」是<b>同一条生产分支的两种后果</b>，
/// 不是两件独立的事。
/// </para>
/// <para>
/// <b>⚠️ 判据补格（上游没断过的那一半）：</b> 上游 <c>expect(toolInvoked).toBe(false)</c>
/// 是典型死断言 —— <b>把整条工具链废掉也全绿</b> ⇒ 每条都配 Native 档或第二趟请求的
/// 成功路径正对照；上游也没判位置、没判 <c>IsError</c>、没判拒绝文案被模型看见、
/// 没判 denied 之后回合仍 <c>completed</c>。三条按观察点分开，不把三档塞进一条。
/// </para>
/// </remarks>
public sealed class PtcDirectCallDenialTests
{
    private const string DenialText =
        "Error: unknown tool \"write\": only `run_code` is callable directly — "
        + "call `write` from inside a `run_code` program instead";

    private static SessionId Sid(string value) => new(value);

    private static UserMessage Message(string text) =>
        Messages.CreateUserMessage([new TextBlock(text)]);

    /// <summary>工具体执行次数；计数跨线程，用互锁。</summary>
    private sealed class Counter
    {
        private int _value;

        /// <summary>当前次数。</summary>
        public int Value => Volatile.Read(ref _value);

        /// <summary>记一次执行。</summary>
        public void Hit() => Interlocked.Increment(ref _value);
    }

    /// <summary>上游 <c>FakePtcRuntime</c> 的等价物：永不真跑。</summary>
    private sealed class FakePtc(Context ctx) : PtcRuntime(ctx)
    {
        /// <inheritdoc />
        public override string Language => "typescript";

        /// <inheritdoc />
        public override string Isolation => "fake";

        /// <inheritdoc />
        public override PtcRunSpec Resolve(PtcRunRequest request) =>
            new(
                request,
                request.Cwd ?? "/workspace",
                request.TimeoutMs.HasValue ? request.TimeoutMs.Value : 120_000);

        /// <inheritdoc />
        public override Task<PtcRunResult> RunAsync(PtcRunSpec spec) =>
            Task.FromResult(new PtcRunResult([]));
    }

    /// <summary>脚本化适配器（与 §260／§262 同形）。</summary>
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

    /// <summary>装好的一整套：只把 <c>Mode</c> 当变量，两档其余逐字相同。</summary>
    /// <param name="Ctx">上下文。</param>
    /// <param name="Agent">循环真入口。</param>
    /// <param name="Session">被驱动的会话。</param>
    /// <param name="Adapter">脚本化适配器。</param>
    /// <param name="Executions">工具体执行计数。</param>
    private sealed record Stack(
        Context Ctx,
        ReactLoopAgent Agent,
        Session Session,
        ScriptedAdapter Adapter,
        Counter Executions);

    /// <summary>装一整套驱动服务；<paramref name="mode"/> 是两档之间唯一的变量。</summary>
    /// <param name="mode">部署呈现模式。</param>
    /// <returns>装好的一套。</returns>
    private static async Task<Stack> StartAsync(ToolPresentationMode mode)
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
        var tools = new ToolRuntime(ctx, new ToolRuntimeConfig(Mode: mode));
        _ = new FakePtc(ctx);

        var executions = new Counter();
        _ = tools.At(ctx).Register(DefineTool.Create(new DefineToolOptions
        {
            Name = "write",
            Description = "Write a file.",
            Parameters = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["text"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" },
            },
            Output = new ToolOutputSpec(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" },
                (_, value) => [new TextBlock(value as string ?? string.Empty)]),
            Execute = (_, _) =>
            {
                executions.Hit();
                return Task.FromResult<object?>("written");
            },
        }));

        var adapter = new ScriptedAdapter([ToolCallScript(), TextScript("ok")]);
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

        return new Stack(ctx, agent, session, adapter, executions);
    }

    /// <summary>上游「不合规 provider 仍发出一次原生工具调用」的等价物。</summary>
    /// <returns>适配器脚本的一趟。</returns>
    private static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> ToolCallScript() =>
        Chunks(
            new BlockStartChunk(0, "tool-call"),
            new ToolCallDeltaChunk(0, new ToolCallId("call-1"), "write", "{\"text\":\"hello\"}"),
            new BlockEndChunk(0, new ToolCallBlock(new ToolCallId("call-1"), "write", "{\"text\":\"hello\"}")),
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

    /// <summary>请求头里真正 advertise 给模型的工具名（按源序）。</summary>
    /// <param name="stack">那一套。</param>
    /// <returns>工具名列表。</returns>
    private static List<string> HeaderTools(Stack stack)
    {
        var header = Assert.Single(stack.Session.SnapshotEvents().OfType<RequestHeaderEvent>());
        return [.. (header.Header.Tools ?? []).Select(tool => tool.Name)];
    }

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
    /// 工具体在 PTC 档零执行、在 Native 档真跑一次；两档的请求头逐位对比，
    /// 且两档都真的声明过工具调用、都跑完两趟、都收敛。
    /// </summary>
    /// <returns>判据的完成。</returns>
    [Fact]
    public async Task APTCDirectCallNeverRunsTheToolBodyWhileANativeOneDoes()
    {
        var ptc = await StartAsync(ToolPresentationMode.Ptc);
        await SendAsync(ptc, "write a file");
        var native = await StartAsync(ToolPresentationMode.Native);
        await SendAsync(native, "write a file");

        Assert.Equal(0, ptc.Executions.Value);
        Assert.Equal(1, native.Executions.Value);

        // 属性组合 ≠ 固定单点：两档都要跑完并逐位对比，只判 PTC 档会假绿。
        Assert.Equal(["run_code"], HeaderTools(ptc));
        Assert.Equal(["write"], HeaderTools(native));

        // 正对照：两档都真的声明过一次工具调用、都发出两趟请求、都正常收敛。
        foreach (var stack in new[] { ptc, native })
        {
            var log = stack.Session.SnapshotEvents().ToList();
            Assert.Single(log.OfType<ToolCallEvent>());
            Assert.Equal(2, stack.Adapter.Requests.Count);
            Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
            Assert.IsType<CompletedTurnEnd>(Assert.Single(log.OfType<TurnEndEvent>()).Reason);
        }

        // Native 档的结果逐字是工具体的输出 —— 折叠分支没有误伤它。
        var result = Assert.Single(native.Session.SnapshotEvents().OfType<ToolResultEvent>());
        Assert.False(result.Message.IsError);
        Assert.Null(result.Error);
        Assert.Equal("written", Assert.IsType<TextBlock>(Assert.Single(result.Message.Content)).Text);
    }

    /// <summary>
    /// PTC 档只落一条 <c>tool/result</c>：<c>ToolNotFoundError</c>／<c>UNKNOWN_TOOL</c>、
    /// <c>IsError</c>、拒绝文案逐字，且位置夹在 <c>tool/call</c> 与 <c>turn/end</c> 之间。
    /// </summary>
    /// <returns>判据的完成。</returns>
    [Fact]
    public async Task APTCDenialIsRecordedAsTheOnlyUnknownToolResult()
    {
        var stack = await StartAsync(ToolPresentationMode.Ptc);
        await SendAsync(stack, "write a file");

        var log = stack.Session.SnapshotEvents().ToList();

        // 正对照：模型确实声明过这次 write 调用，不是凭空凑出一条结果。
        var declared = Assert.Single(log
            .OfType<AssistantMessageEvent>()
            .SelectMany(entry => entry.Message.Content.OfType<ToolCallBlock>()));
        Assert.Equal("call-1", declared.Id.Value);
        Assert.Equal("write", declared.Name);

        var call = Assert.Single(log.OfType<ToolCallEvent>());
        Assert.Equal("call-1", call.CallId.Value);
        Assert.Equal("write", call.Name);

        var result = Assert.Single(log.OfType<ToolResultEvent>());
        Assert.Equal("call-1", result.Message.ToolCallId.Value);
        Assert.True(result.Message.IsError);

        var error = Assert.IsType<ToolResultError>(result.Error);
        Assert.Equal("ToolNotFoundError", error.Name);
        // ⚠️ 期望值只抄上游字面量，不读 `ToolNotFoundError.ErrorCode`：
        // 把 oracle 钉在生产常量上，等于「常量改了判据也跟着改」，是死断言。
        Assert.Equal("UNKNOWN_TOOL", error.Code);
        Assert.Equal(DenialText, Assert.IsType<TextBlock>(Assert.Single(result.Message.Content)).Text);

        // 位置也是判据：调用在结果之前，结果在唯一的 turn/end 之前。
        Assert.True(log.IndexOf(call) < log.IndexOf(result));
        Assert.True(log.IndexOf(result) < log.FindIndex(entry => entry is TurnEndEvent));
    }

    /// <summary>
    /// 被拒绝的回合仍 <c>completed</c>／Idle，第二趟请求真的带着拒绝文案，
    /// 并且模型第二趟的回复真进了日志 —— 少了这些正对照，「把整条工具链废掉」也全绿。
    /// </summary>
    /// <returns>判据的完成。</returns>
    [Fact]
    public async Task TheDeniedTurnSettlesAndTheModelSeesTheDenial()
    {
        var stack = await StartAsync(ToolPresentationMode.Ptc);
        await SendAsync(stack, "write a file");

        var log = stack.Session.SnapshotEvents().ToList();
        Assert.IsType<CompletedTurnEnd>(Assert.Single(log.OfType<TurnEndEvent>()).Reason);
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
        Assert.Equal(2, stack.Adapter.Requests.Count);

        // 模型看得见这一条拒绝（上游没判的那一半）。
        Assert.Contains(DenialText, RequestText(stack.Adapter.Requests[1]), StringComparison.Ordinal);

        // 正对照：第二趟模型真的回过话，且拒绝没有把折叠改写掉。
        var assistantTexts = log
            .OfType<AssistantMessageEvent>()
            .SelectMany(entry => entry.Message.Content.OfType<TextBlock>())
            .Select(block => block.Text)
            .ToList();
        Assert.Contains("ok", assistantTexts);
        Assert.Equal(["run_code"], HeaderTools(stack));
    }
}
