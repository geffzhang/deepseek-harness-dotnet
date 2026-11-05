namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;

/// <summary>
/// 工具调用落到 <c>tool/result</c> 会话事件上的四格载荷（上游
/// <c>packages/core/agent-loop/tests/coverage-edges.spec.ts</c> 的 <c>:54</c>／<c>:87</c>／
/// <c>:224</c>／<c>:373</c>，四条一比一）。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么换到这个 spec。</b> <c>loop.spec.ts</c> 余 4 条全是 A 组重入 send，靠
/// <c>await Promise.resolve()</c>／<c>queueMicrotask</c> 卡微任务时序，.NET 上照抄只会得到假缝；
/// <c>resume.spec.ts</c> 余 3 条维持结构性挡住（§255）。本仓头注从未点名过
/// <c>coverage-edges.spec.ts</c>，而它的这四条同属一族：<b>模型给出一次工具调用之后，
/// 参数原文、空参数、工具抛出的结构化错误、工具声明的呈现元数据，各自以什么形状进会话日志</b>。
/// 生产接缝集中在 <c>ToolCallScheduler.ParseArguments</c>／<c>ErrorOf</c>／<c>MetaOf</c> 与
/// <c>ToolRuntime</c> 的 <c>Output.PresentationMeta</c>，夹具与 §255 的 driver 完全同形。
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复，逐一点名：</b>
/// ① <c>ToolCallSchedulerTests</c> 的 <c>Details()</c> 读的是直接喂调度器时
/// <c>ToolExecutionResult</c> 的 <c>IsError</c>／<c>Name</c>／<c>Code</c>，<b>一次整条循环都没跑</b>
/// （§232 的先例），本片跑的是 <c>MockAdapter</c> → 驱动器 → 真 <c>ToolRuntime</c> → <c>Session.Append</c>；
/// ② <c>SessionEventSnapshotTests</c>／<c>SessionEventUnionTests</c>／<c>SessionEventValidationTests</c>
/// 手写 <c>new ToolResultEvent(...)</c> 判落盘快照、联合形状与校验，<b>不生产</b>这些载荷；
/// ③ <c>StepStreamingTests.RoundTripsToolCallsThroughTheScheduler</c> 只判一条成功工具的
/// <c>IsError == false</c>，不碰参数解析、错误身份与呈现元数据；
/// ④ <c>DefineToolTests</c>／<c>PtcRunBridgeTests</c> 在 <c>Dsh.Tools</c> 层判 <c>Meta</c>，
/// 不经过 <c>Dsh.AgentLoop</c> 的 <c>AppendToolResult</c>。
/// <b>「调度器判过 / 事件类型判过」≠「这条接缝判过」</b>（§253），中间少判一整类错法全绿。
/// </para>
/// <para>
/// <b>上游盲区／形状差异，逐格写明：</b> ① 上游 <c>harness(adapter)</c> 走
/// <c>ctx.plugin(AgentLoop, { agents: [] })</c> ＋ <c>ctx.agentLoop.create(...)</c>；本仓没有插件
/// 装载层（<c>C264</c>），与 §237 起的惯例一样直接 <c>new ReactLoopAgent(...)</c>，观察面仍是
/// <c>Followup</c> ＋ <c>WhenIdleAsync</c> ＋ <c>SnapshotEvents</c>。② 上游 <c>waitForIdle</c>
/// 订阅 <c>agent/status</c> 的 idle 边；本仓 <c>WhenIdleAsync()</c> 等静默，不是等一条边（§254）。
/// ③ <b>上游 <c>defineContentToolFixture</c> 不做参数 schema 校验</b>，于是 <c>:54</c> 的
/// <c>execute(args)</c> 能收到原始字符串并成功返回；本仓等价夹具是 <c>DefineTool.Create</c>，
/// 它按作者 schema 校验实参，非对象原文会被拒成一条 <c>isError</c> 结果 —— 这是<b>测试夹具写法
/// 的形状差，不是产品差异</b>（<c>ParseArguments</c> 的注释也明说"上游把原文交给工具，由工具自己的
/// schema 去拒"，本仓行为一致）。所以 T1 <b>不照抄「工具执行成功」</b>，改钉"交给工具运行时的
/// <c>ToolExecution.Arguments</c> 仍是原文"，这才是 <c>ParseArguments</c> 的直接后果。
/// ④ 上游 <c>toEqual({ presentation: 'diff-card' })</c> 深比较一个对象；本仓
/// <c>ToolResultEvent.Meta</c> 是 <c>JsonValues.TrySnapshot</c> 出来的
/// <c>Dictionary&lt;string, object?&gt;</c> ⇒ 逐键判且钉「只有一键」。
/// ⑤ 上游 <c>toEqual({ name: 'HarnessError', code: 'BOOM' })</c> 只有两键；本仓
/// <c>ToolResultError</c> 多一格可选 <c>Reason</c> ⇒ 钉成 <c>null</c> 才是等价物。
/// ⑥ <c>HarnessError.Name</c> 取 <c>GetType().Name</c>（上游 <c>new.target.name</c>）是既有
/// 产品决定，不是本片新增差异。
/// </para>
/// <para>
/// <b>⚠️ 判据补格（上游没判的那一半）：</b> T1 上游只判 <c>tool/call.data.arguments === 'not json'</c>
/// 与"有 <c>tool/result</c>"，而<b>「解析失败被偷偷换成空对象」也全绿</b>（<c>tool/call</c> 记的是
/// block 原文，根本不经过 <c>ParseArguments</c>）⇒ 补 <c>tools/pre-execute</c> 观察到的
/// <c>Arguments == "not json"</c> 与第二次请求真的发出。T2 上游只判"有 <c>tool/result</c>"，
/// 补「工具真的执行过一次且收到的是空字典」。T3 补 <c>Reason == null</c>、<c>tool/call.Name</c>
/// 与"工具失败之后循环仍发出第二次请求"（上游注释才说明这一趟是让回合收口用的）。
/// T4 补「投影器真的被调用一次且收到这次的规范值」、<c>Error == null</c> 与
/// <c>IsError == false</c>，避免"载荷是别处凑出来的"也全绿。
/// </para>
/// </remarks>
public sealed class ToolResultPayloadTests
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
    private sealed record DriverStack(
        Context Ctx,
        ReactLoopAgent Agent,
        Session Session,
        ScriptedAdapter Adapter,
        ToolRuntime Tools);

    /// <summary>装一整套驱动服务（与 §255 同形）。</summary>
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

    /// <summary>日志里所有事件的类型（按落盘顺序）。</summary>
    /// <param name="session">会话。</param>
    /// <returns>类型序列。</returns>
    private static List<string> Types(Session session) =>
        session.SnapshotEvents().Select(entry => entry.Type).ToList();

    /// <summary>注册一个第一方工具（显式传 caller，见 <c>C303</c>）。</summary>
    /// <param name="stack">那一套。</param>
    /// <param name="options">工具声明。</param>
    private static void Register(DriverStack stack, DefineToolOptions options) =>
        _ = stack.Tools.Register(DefineTool.Create(options), stack.Ctx);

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

    /// <summary>上游 <c>textResponse(text)</c> 的等价物：让工具调用之后那一趟收口。</summary>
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
    /// <returns>适配器脚本的一趟。</returns>
    private static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> Chunks(
        params StreamChunk[] chunks) =>
        _ => ScriptedAdapter.Yield(chunks);

    /// <summary>挂一个只读的 <c>tools/pre-execute</c> 观察者，记下这次执行收到的实参。</summary>
    /// <param name="stack">那一套。</param>
    /// <param name="seen">最后一次看到的 <c>Arguments</c>。</param>
    /// <param name="calls">观察者被调用的次数。</param>
    private static void ObserveArguments(DriverStack stack, Action<object?> seen, Action calls) =>
        _ = stack.Ctx.On(ToolEvents.PreExecute, args =>
        {
            if (args[0] is ToolExecution execution)
            {
                calls();
                seen(execution.Arguments);
            }

            return PreToolDecisions.Allow;
        });

    /// <summary>
    /// 上游 <c>:54</c>：非 JSON 的参数串原样过到工具运行时，循环不崩、仍产生一条结果。
    /// </summary>
    /// <remarks>
    /// <b>三格缺一不可。</b> ① <c>tool/call.Arguments == "not json"</c>（上游字面量）；
    /// ② 日志里有 <c>tool/result</c>（上游 <c>toBe(true)</c>）；③ 交给工具运行时的
    /// <c>Arguments</c> 仍是<b>原始字符串</b>（补格）。少了 ③，把
    /// <c>ParseArguments</c> 的 <c>catch</c> 换成"坏 JSON 当空对象"完全绿 —— 因为
    /// <c>tool/call</c> 记的是 block 原文，压根不经过解析。
    /// </remarks>
    [Fact]
    public async Task PassesThroughNonJsonArgumentsWithoutCrashing()
    {
        var stack = await StartDriverAsync(
            ToolCallScript("c1", "echo", "not json"),
            TextScript("done"));

        object? seen = null;
        var gates = 0;
        ObserveArguments(
            stack,
            value => Volatile.Write(ref seen, value),
            () => Interlocked.Increment(ref gates));

        Register(stack, new DefineToolOptions
        {
            Name = "echo",
            Description = string.Empty,
            Parameters = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["input"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" },
            },
            Output = new ToolOutputSpec(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" },
                (_, value) => [new TextBlock(value as string ?? string.Empty)]),
            Execute = (_, _) => Task.FromResult<object?>("unused"),
        });

        await SendAsync(stack, "use tool");

        // 上游 `expect(callEvent!.data.arguments).toBe('not json')`。
        var call = Assert.Single(stack.Session.SnapshotEvents().OfType<ToolCallEvent>());
        Assert.Equal("not json", call.Arguments);

        // 上游 `expect(agent.session.snapshotEvents().some(e => e.type === 'tool/result')).toBe(true)`。
        Assert.Contains(SessionEventTypes.ToolResult, Types(stack.Session));

        // 判据补格：原文真的到了工具运行时，而不是被替换成一个空对象。
        Assert.Equal(1, Volatile.Read(ref gates));
        Assert.Equal("not json", Volatile.Read(ref seen));

        // 判据补格："the loop did not crash" 的可观察面是第二次模型请求真的发出去了。
        Assert.Equal(2, stack.Adapter.Requests.Count);
    }

    /// <summary>上游 <c>:87</c>：空参数串当空对象交给工具，仍产生一条结果。</summary>
    /// <remarks>
    /// 上游只判"有 <c>tool/result</c>"这一格，<b>「工具收到 <c>null</c>／空串也照样有结果」
    /// 会全绿</b>。补「工具真的执行过一次」＋「收到的实参是空字典」两格，并用
    /// <c>IsError == false</c> 钉住这一趟是成功结论。
    /// </remarks>
    [Fact]
    public async Task UsesAnEmptyObjectWhenToolCallArgumentsAreEmpty()
    {
        var stack = await StartDriverAsync(
            ToolCallScript("c1", "noarg", string.Empty),
            TextScript("done"));

        object? seen = null;
        var gates = 0;
        var executions = 0;
        ObserveArguments(
            stack,
            value => Volatile.Write(ref seen, value),
            () => Interlocked.Increment(ref gates));

        Register(stack, new DefineToolOptions
        {
            Name = "noarg",
            Description = string.Empty,
            Parameters = new Dictionary<string, object?>(StringComparer.Ordinal),
            Output = new ToolOutputSpec(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" },
                (_, value) => [new TextBlock(value as string ?? string.Empty)]),
            Execute = (_, _) =>
            {
                Interlocked.Increment(ref executions);
                return Task.FromResult<object?>("ran with empty args");
            },
        });

        await SendAsync(stack, "use tool");

        // 上游 `expect(agent.session.snapshotEvents().some(e => e.type === 'tool/result')).toBe(true)`。
        var result = Assert.Single(stack.Session.SnapshotEvents().OfType<ToolResultEvent>());
        Assert.Equal(SessionEventTypes.ToolResult, result.Type);

        // 判据补格：空串被解析成空对象，工具真的跑了一次且结论成功。
        Assert.Equal(1, Volatile.Read(ref gates));
        Assert.Equal(1, Volatile.Read(ref executions));
        var arguments = Assert.IsAssignableFrom<IDictionary<string, object?>>(Volatile.Read(ref seen));
        Assert.Empty(arguments);
        Assert.False(result.Message.IsError);

        // 输入条件也钉住：这一趟模型的参数原文就是空串。
        Assert.Equal(string.Empty, Assert.Single(stack.Session.SnapshotEvents().OfType<ToolCallEvent>()).Arguments);
    }

    /// <summary>上游 <c>:224</c>：工具抛出的 <c>HarnessError</c> 落到 <c>tool/result</c> 事件上。</summary>
    /// <remarks>
    /// 上游两格：<c>data.message.isError === true</c> 与
    /// <c>data.error</c> 深等于 <c>{ name: 'HarnessError', code: 'BOOM' }</c>。本仓
    /// <c>ToolResultError</c> 多一格可选 <c>Reason</c> ⇒ 逐字判三格才是"对象只有两键"的等价物。
    /// 补格钉住「这条结果确实回答了那次调用」与「失败之后循环仍发出第二次请求」
    /// （上游注释：<i>"second turn (after the tool result is fed back) ends with plain text
    /// so the loop settles"</i>）。
    /// </remarks>
    [Fact]
    public async Task ForwardsAToolHarnessErrorOntoTheToolResultEvent()
    {
        var stack = await StartDriverAsync(
            ToolCallScript("c1", "boom", "{}"),
            TextScript("done"));

        Register(stack, new DefineToolOptions
        {
            Name = "boom",
            Description = string.Empty,
            Parameters = new Dictionary<string, object?>(StringComparer.Ordinal),
            Output = new ToolOutputSpec(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" },
                (_, value) => [new TextBlock(value as string ?? string.Empty)]),
            Execute = (_, _) => Task.FromException<object?>(new HarnessError("exploded", "BOOM")),
        });

        await SendAsync(stack, "go");

        var result = Assert.Single(stack.Session.SnapshotEvents().OfType<ToolResultEvent>());

        // 上游 `expect(toolResult?.type === 'tool/result' && toolResult.data.message.isError).toBe(true)`。
        Assert.True(result.Message.IsError);

        // 上游 `expect(...data.error).toEqual({ name: 'HarnessError', code: 'BOOM' })`。
        var error = Assert.IsType<ToolResultError>(result.Error);
        Assert.Equal("HarnessError", error.Name);
        Assert.Equal("BOOM", error.Code);
        Assert.Null(error.Reason);

        // 判据补格。
        Assert.Equal("boom", Assert.Single(stack.Session.SnapshotEvents().OfType<ToolCallEvent>()).Name);
        Assert.Equal(2, stack.Adapter.Requests.Count);
    }

    /// <summary>上游 <c>:373</c>：工具声明的 <c>presentationMeta</c> 落到 <c>tool/result</c> 的 <c>meta</c>。</summary>
    /// <remarks>
    /// 上游 <c>toEqual({ presentation: 'diff-card' })</c> 深比较；本仓 <c>Meta</c> 是
    /// <c>Dictionary&lt;string, object?&gt;</c> ⇒ 逐键判并钉「只有一键」。
    /// 补三格：投影器真被调用过、收到的是这次的规范值、这条成功结果不带错误身份。
    /// 少了第一格，「载荷是别处凑出来的」也全绿（§255 同形死断言）。
    /// <b>次数是 2 不是 1</b>：<c>ToolOutputDefinition</c> 的三个纯投影器按硬约定会在
    /// 「实时流式」与「会话日志重放」两条路上各跑一次（本仓该类型的注释逐字写明），
    /// 两次都收同一组入参与值；写成 1 会把正确实现判红。
    /// </remarks>
    [Fact]
    public async Task RecordsAPresentationMetaPayloadOnTheToolResultEvent()
    {
        var stack = await StartDriverAsync(
            ToolCallScript("c1", "meta-tool", "{}"),
            TextScript("done"));

        var projections = 0;
        object? projectedValue = null;
        Register(stack, new DefineToolOptions
        {
            Name = "meta-tool",
            Description = string.Empty,
            Parameters = new Dictionary<string, object?>(StringComparer.Ordinal),
            Output = new ToolOutputSpec(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" },
                (_, value) => [new TextBlock(value as string ?? string.Empty)],
                (_, value) =>
                {
                    Interlocked.Increment(ref projections);
                    Volatile.Write(ref projectedValue, value);
                    return new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["presentation"] = "diff-card",
                    };
                }),
            Execute = (_, _) => Task.FromResult<object?>("ran"),
        });

        await SendAsync(stack, "go");

        var result = Assert.Single(stack.Session.SnapshotEvents().OfType<ToolResultEvent>());

        // 上游 `expect(result?.type === 'tool/result' && result.data.meta).toEqual({ presentation: 'diff-card' })`。
        var meta = Assert.IsType<Dictionary<string, object?>>(result.Meta);
        Assert.Single(meta);
        Assert.Equal("diff-card", meta["presentation"]);

        // 判据补格：实时与重放两趟各投影一次，两次都收这次的规范值。
        Assert.Equal(2, Volatile.Read(ref projections));
        Assert.Equal("ran", Volatile.Read(ref projectedValue));
        Assert.Null(result.Error);
        Assert.False(result.Message.IsError);
    }

    /// <summary>逐次消费脚本的适配器（与 §255 同形）。</summary>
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
