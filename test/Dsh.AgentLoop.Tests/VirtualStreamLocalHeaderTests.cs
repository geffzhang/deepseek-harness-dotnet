namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;

/// <summary>
/// 虚拟流档上的两趟局部请求头：没有适配器也跑得完、逐趟 tools／stop 各是自己的那一份、
/// 两档都只落一条与请求脱钩的头
/// （上游 <c>packages/core/agent-loop/tests/request-freeze.spec.ts</c> 的
/// <c>it.each([true, false])('freezes each local header with an adapter present: %s')</c>
/// <c>:162</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：按 §198 第二十次「旧判断被证伪后回头重判它压住的其它族」。</b>
/// 账本 34982／35172／35404／35652／35889／36087／36257 连写七次的
/// 「<c>:162</c> 的 <c>registered=true</c> 档已由
/// <c>RequestReconstructionTests.EachTurnGetsItsOwnLocalHeaderWhileTheLogHeaderIsDetached</c>
/// 落地，<c>registered=false</c> 虚拟流档独有观察点只剩 1 格」<b>说反了</b>。
/// 逐格核到判据文件：① 那条既有判据只跑 <b>true 档</b>（真适配器 ＋
/// <c>RewriteRequest</c>，两趟），从不跑 <c>registered=false</c>；
/// ② <c>RequestReconstructionTests.AnUnregisteredRouteIsToleratedByThePreparation</c>
/// 虽然用了「无适配器 ＋ <c>LlmRuntime.StreamEvent</c> 不调 <c>next()</c> 自己交一条流」
/// 这套<b>虚拟流夹具</b>，但它只跑<b>一趟</b>、只判「准备阶段容忍 <c>NO_ADAPTER</c>」＋
/// 头里 provider/model ＋一条非 <c>ErrorTurnEnd</c> 的终局；它不挂
/// <c>system-prompt/assemble</c>、不挂 <c>agent/request</c>、不跑第二趟、不数
/// <c>request/header</c>、不判头与请求脱钩、不判 <c>request.stop</c> 的引用相等。
/// ⇒ <b>「夹具同族 ≠ 观察点判过」</b>（§289 又一例）：把「虚拟流夹具出现过」
/// 当成「<c>:162</c> 的 false 档已落地」，正是 §198「零引用 ≠ 没落 ≠ 全落了」的形状。
/// </para>
/// <para>
/// <b>⚠️ 固定单点样本 ≠ 属性组合（§301 同款）。</b>
/// 上游 <c>:162</c> 是 <c>it.each([true, false])</c> 两档，两档<b>共同</b>判
/// 「errors 空／requests 恰好两趟／每趟 <c>request.tools</c> 是那一趟的 schemas／
/// 一条 <c>request/header</c>／头与请求两处不共享」，
/// 而 <c>!registered</c> 档<b>另外</b>判 <c>request.stop</c> 是那一份 stops。
/// 全仓没有任何一条判据跑过「虚拟流 ＋ 两趟」，更没有两档对比。
/// 上游这一条 <c>it</c> 按观察点拆成三条同族 <c>[Fact]</c>，<b>不虚增报数</b>
/// （§289／§291–§302 先例）。
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复，逐一点名：</b>
/// ① <c>EachTurnGetsItsOwnLocalHeaderWhileTheLogHeaderIsDetached</c> 判的是
/// <c>NotSame(localStops[0], loggedStop)</c>（<b>头与调用方局部</b>脱钩）与
/// 「改调用方那一份头不变」，<b>从不判</b>
/// <c>NotSame(loggedHeader.Tools, requests[0].Tools)</c>／
/// <c>NotSame(loggedHeader.Config.Stop, requests[0].Stop)</c>
/// （<b>头与派发出去的请求</b>脱钩）——同一条接缝 ≠ 同一格观察点（§299）；
/// ② <c>AnUnregisteredRouteIsToleratedByThePreparation</c> 是
/// <c>NO_ADAPTER</c> 容忍那一格，不跑两趟、不挂两个瀑布；
/// ③ <c>RequestReconstructionTests.TheFirstRequestLogsOneInitialHeader</c>／
/// <c>ADispatchedRequestStaysAFrozenSnapshotWhileTheSessionGrows</c> 是单趟的请求重建／冻结面；
/// ④ <c>Dsh.SystemPrompt.Tests/ToolOrderTests.cs</c> 是装配层单元判据，
/// 不落 <c>request/header</c>、不交给适配器 ⇒ <b>单元判据 ≠ 入口判据</b>。
/// </para>
/// <para>
/// <b>形状差（写明等价物、改钉等价后果、不新增号）：</b>
/// 上游 <c>harness(undefined)</c> ⇒ 本仓 <c>StartAsync(registered: false)</c>
/// 不注册任何适配器（<c>AnUnregisteredRouteIsToleratedByThePreparation</c> 同款）；
/// <c>ctx.on('llm/stream', (request, next) =&gt; registered ? next() : virtual)</c> ⇒
/// <c>Context.On(LlmRuntime.StreamEvent, ...)</c>，false 档<b>不调 next()</b>、
/// 自己交 <c>TextDeltaChunk("virtual") + StopFinish</c>；
/// <c>ctx.on('system-prompt/assemble', ...)</c> ⇒
/// <c>Context.On(SystemPrompt.AssembleEvent, ...)</c>（本仓装配瀑布是<b>同步</b>的，
/// <c>C246</c>，故先 <c>next()</c> 再改写是同一件事）；
/// <c>ctx.on('agent/request', ...)</c> ⇒ <c>Context.On(AgentEventNames.Request, ...)</c>
/// ＋ <c>AgentEvents.SettleAsync</c>（<c>RequestReconstructionTests.RewriteRequest</c> 同款）；
/// <c>toBe</c> ⇒ <c>Assert.Same</c>；<c>toEqual</c> 深比较 ⇒ 逐字段压成名字／字面量。
/// ⚠️ 上游 <c>expectFrozen(request)</c>／<c>expectFrozen(schemas[index])</c>／
/// <c>request.stop!.push('mutate')</c> 抛 <c>TypeError</c> 在本仓是 <c>init</c>-only
/// record 与只读集合上的<b>结构恒真</b>（§285–§288），照抄只会写成恒绿断言 ⇒
/// 改钉等价后果：逐趟独立的两份实例、逐字内容、
/// 以及「改派发请求那一份，日志头不许跟着变」这条有牙齿的脱钩格。
/// </para>
/// <para>
/// <b>⚠️ 补格（上游没断过的那半）：</b> 每条都补
/// 「两趟真的跑完」（<c>errors</c> 空 ＋请求恰好两趟 ＋两个 <c>CompletedTurnEnd</c> ＋ Idle）、
/// 落盘助手消息内容块逐字、用户消息逐字、一条 <c>request/header</c> 且理由是
/// <c>Initial</c>。<b>否定断言必配成功路径正对照</b>（§297／§302）：
/// 只判「虚拟流不会报错」时「整条循环被废掉、零趟请求」也全绿 ⇒
/// 两趟成功路径必须自己走过。
/// </para>
/// </remarks>
public sealed class VirtualStreamLocalHeaderTests
{
    private static SessionId Sid(string value) => new(value);

    private static UserMessage Message(string text) =>
        Messages.CreateUserMessage([new TextBlock(text)]);

    /// <summary>上游那一档 <c>nested</c> 工具声明的等价物。</summary>
    /// <returns>一份新的工具 schema。</returns>
    private static ToolSchema Nested() => new(
        "nested",
        "test",
        new Dictionary<string, object?>(StringComparer.Ordinal));

    /// <summary>装好的驱动器与它那一套记录。</summary>
    /// <param name="Ctx">上下文。</param>
    /// <param name="Agent">驱动器。</param>
    /// <param name="Session">它驱动的会话。</param>
    /// <param name="Requests">在 <c>llm/stream</c> 派发那一刻记下的请求。</param>
    /// <param name="Schemas">每趟装配瀑布交出去的那一份工具表。</param>
    /// <param name="Stops">每趟请求瀑布交出去的那一份停止词。</param>
    /// <param name="Errors">驱动器浮出来的错误。</param>
    /// <param name="Registered">这一档有没有注册真适配器。</param>
    private sealed record Stack(
        Context Ctx,
        ReactLoopAgent Agent,
        Session Session,
        List<GenerateOptions> Requests,
        List<List<ToolSchema>> Schemas,
        List<List<string>> Stops,
        List<Exception> Errors,
        bool Registered);

    /// <summary>
    /// 上游 <c>freezes each local header with an adapter present: %s</c> 的
    /// <c>false</c> 档：一个适配器都没有，<c>llm/stream</c> 监听器自己交流，
    /// 两趟都跑完一个平衡回合（上游 <c>:162</c> 的 <c>errors</c>／
    /// <c>toHaveLength(2)</c> 两格 ＋本仓补的正对照）。
    /// </summary>
    [Fact]
    public async Task AVirtualStreamServesTwoBalancedTurnsWithoutAnAdapter()
    {
        var stack = await StartAsync(registered: false, "virtual-two-turns");
        await WakeAsync(stack, "first");
        await WakeAsync(stack, "second");

        Assert.Empty(stack.Errors);
        Assert.Equal(2, stack.Requests.Count);
        Assert.Equal<IEnumerable<string>>(["first", "second"], UserTexts(stack));
        Assert.Equal<IEnumerable<string>>(["virtual", "virtual"], AssistantTexts(stack));
        Assert.Equal(2, Endings(stack).Count);
        Assert.All(Endings(stack), ending => Assert.IsType<CompletedTurnEnd>(ending.Reason));

        var header = Assert.Single(Headers(stack));
        Assert.Equal(RequestHeaderReason.Initial, header.Reason);
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>
    /// 上游 <c>:162</c> 的逐趟引用链：每趟 <c>request.tools</c> 是那一趟的
    /// <c>schemas[index]</c>、<c>request.stop</c> 是那一趟的 <c>stops[index]</c>
    /// （后一格只有 <c>!registered</c> 档判），而且两趟<b>各自一份</b>。
    /// </summary>
    [Fact]
    public async Task EachVirtualTurnKeepsItsOwnToolSchemaAndStopByReference()
    {
        var stack = await StartAsync(registered: false, "virtual-per-turn");
        await WakeAsync(stack, "first");
        await WakeAsync(stack, "second");

        // 正对照：引用链不能从空集合里凑出来。
        Assert.Empty(stack.Errors);
        Assert.Equal(2, stack.Requests.Count);
        Assert.Equal(2, stack.Schemas.Count);
        Assert.Equal(2, stack.Stops.Count);

        Assert.NotSame(stack.Schemas[0], stack.Schemas[1]);
        Assert.NotSame(stack.Stops[0], stack.Stops[1]);
        Assert.NotSame(stack.Requests[0].Tools, stack.Requests[1].Tools);
        Assert.NotSame(stack.Requests[0].Stop, stack.Requests[1].Stop);

        for (var index = 0; index < 2; index++)
        {
            Assert.Same(stack.Schemas[index], stack.Requests[index].Tools);
            Assert.Same(stack.Stops[index], stack.Requests[index].Stop);
            Assert.Equal<IEnumerable<string>>(["nested"], ToolNames(stack.Requests[index]));
            Assert.Equal<IEnumerable<string>>(["stop"], stack.Requests[index].Stop!.ToArray());
        }
    }

    /// <summary>
    /// 两档属性组合：不管有没有适配器，日志里都只落<b>一条</b> <c>Initial</c> 头，
    /// 头里的 tools／stop 逐字等于写死的 oracle，而且<b>不与派发出去的请求共享</b>；
    /// 改请求那一份，头不许跟着变。
    /// </summary>
    [Fact]
    public async Task BothAdapterModesLogOneDetachedInitialHeaderByteAligned()
    {
        var shapes = new List<string>();
        foreach (var registered in new[] { true, false })
        {
            var stack = await StartAsync(registered, $"headers-{registered}");
            await WakeAsync(stack, "first");
            await WakeAsync(stack, "second");

            Assert.Empty(stack.Errors);
            Assert.Equal(2, stack.Requests.Count);

            var headerEvent = Assert.Single(Headers(stack));
            var header = headerEvent.Header;
            var loggedTools = header.Tools
                ?? throw new InvalidOperationException("the logged header has no tools");
            var loggedStop = header.Config.Stop
                ?? throw new InvalidOperationException("the logged header has no stop");
            Assert.Equal(RequestHeaderReason.Initial, headerEvent.Reason);
            Assert.Equal("mock", header.Config.Provider);
            Assert.Equal("mock", header.Config.Model);
            Assert.Equal<IEnumerable<string>>(["nested"], loggedTools.Select(tool => tool.Name));
            Assert.Equal<IEnumerable<string>>(["stop"], loggedStop.ToArray());

            // 两档共用的形状：稍后逐位对撞，且另有一份写死的独立 oracle
            // （不是「两档一起错成同一个错值」也算绿，§301）。
            shapes.Add(string.Join("|", new object?[]
            {
                headerEvent.Reason,
                header.Config.Provider,
                header.Config.Model,
                string.Join(",", loggedTools.Select(tool => tool.Name)),
                string.Join(",", loggedStop),
                stack.Requests.Count,
                Headers(stack).Count,
            }));

            // 头与「派发出去的请求」脱钩：既有判据只判过头与「调用方局部」脱钩。
            Assert.NotSame(loggedTools, stack.Requests[0].Tools);
            Assert.NotSame(loggedStop, stack.Requests[0].Stop);

            // 有牙齿：改派发请求那一份，日志头不许跟着变。
            Assert.IsType<List<ToolSchema>>(stack.Requests[0].Tools!).Add(new ToolSchema(
                "mutated", "test", new Dictionary<string, object?>(StringComparer.Ordinal)));
            Assert.IsType<List<string>>(stack.Requests[0].Stop!).Add("mutate");
            Assert.Equal<IEnumerable<string>>(["nested"], loggedTools.Select(tool => tool.Name));
            Assert.Equal<IEnumerable<string>>(["stop"], loggedStop.ToArray());
        }

        Assert.Equal(shapes[0], shapes[1]);
        Assert.Equal("Initial|mock|mock|nested|stop|2|1", shapes[0]);
    }

    // ── 夹具 ────────────────────────────────────────────────────────────────

    /// <summary>装一整套驱动服务；两档的唯一变量是有没有注册真适配器。</summary>
    /// <param name="registered">上游 <c>it.each</c> 的那一档。</param>
    /// <param name="sessionId">会话 id（两档各自独立）。</param>
    /// <returns>装好的一套。</returns>
    private static async Task<Stack> StartAsync(bool registered, string sessionId)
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
        var llm = new LlmRuntime(ctx);
        if (registered)
        {
            _ = llm.RegisterAdapter(["mock"], new TwoTextAdapter());
        }

        var requests = new List<GenerateOptions>();
        var schemas = new List<List<ToolSchema>>();
        var stops = new List<List<string>>();
        var errors = new List<Exception>();

        // 上游 system-prompt/assemble：先 next() 拿装配，再塞一份**本趟新建**的 tools。
        _ = ctx.On(SystemPrompt.AssembleEvent, args => Assemble(args, schemas));

        // 上游 agent/request：先 next() 拿提议，再塞一份**本趟新建**的 stop。
        _ = ctx.On(AgentEventNames.Request, args => RewriteAsync(args, stops));

        // 上游 llm/stream：两档都在这里记请求；false 档不调 next()，自己交一条虚拟流。
        _ = ctx.On(LlmRuntime.StreamEvent, args => Dispatch(args, registered, requests, errors));

        _ = ctx.On(AgentEventNames.Error, args =>
        {
            errors.Add(((AgentErrorPayload)args[0]!).Error);
            return null;
        });

        var session = store.Create(ctx, Sid(sessionId));
        var agent = new ReactLoopAgent(
            ctx,
            session.Id,
            new AgentOptions { Provider = "mock", Model = "mock" },
            session,
            projections,
            new AgentLoopConfig(),
            llm,
            prompt);
        return new Stack(ctx, agent, session, requests, schemas, stops, errors, registered);
    }

    /// <summary>装配瀑布：每趟交一份新的工具表（上游 <c>schemas.push(tools)</c>）。</summary>
    /// <param name="args">事件参数。</param>
    /// <param name="schemas">按趟收集的工具表。</param>
    /// <returns>改写后的装配。</returns>
    private static object? Assemble(object?[] args, List<List<ToolSchema>> schemas)
    {
        var next = (Func<object?>)args[^1]!;
        var assembly = Assert.IsType<PromptAssembly>(next());
        var tools = new List<ToolSchema> { Nested() };
        schemas.Add(tools);
        return new PromptAssembly
        {
            Sections = assembly.Sections,
            Contexts = assembly.Contexts,
            Tools = tools,
            Variables = assembly.Variables,
        };
    }

    /// <summary>请求瀑布：每趟交一份新的停止词（上游 <c>stops.push(stop)</c>）。</summary>
    /// <param name="args">事件参数。</param>
    /// <param name="stops">按趟收集的停止词。</param>
    /// <returns>改写后的提议。</returns>
    private static async Task<object?> RewriteAsync(object?[] args, List<List<string>> stops)
    {
        var next = Assert.IsType<Func<object?>>(args[^1]);
        var seed = await AgentEvents.SettleAsync<LlmCallConfig>(next()).ConfigureAwait(false);
        var stop = new List<string> { "stop" };
        stops.Add(stop);
        return seed with { Stop = stop };
    }

    /// <summary>派发瀑布：记下请求；没适配器时自己交一条虚拟流。</summary>
    /// <param name="args">事件参数。</param>
    /// <param name="registered">这一档有没有真适配器。</param>
    /// <param name="requests">按趟收集的请求。</param>
    /// <param name="errors">错误收集器（监听器内不许抛）。</param>
    /// <returns>交给驱动器的流。</returns>
    private static object? Dispatch(
        object?[] args,
        bool registered,
        List<GenerateOptions> requests,
        List<Exception> errors)
    {
        _ = errors;
        requests.Add((GenerateOptions)args[0]!);
        if (registered)
        {
            return ((Func<object?>)args[^1]!)();
        }

        return Yield(
            new BlockStartChunk(0, "text"),
            new TextDeltaChunk(0, "virtual"),
            new BlockEndChunk(0, new TextBlock("virtual")),
            new FinishChunk(StopFinish.Instance));
    }

    /// <summary>让驱动器跑完一次唤醒（＝一个回合），并有界地等待。</summary>
    /// <param name="stack">那一套。</param>
    /// <param name="text">这一趟说的话。</param>
    /// <returns>可等待的任务。</returns>
    private static async Task WakeAsync(Stack stack, string text)
    {
        stack.Agent.Followup(Message(text));
        await WaitBoundedAsync(stack.Agent.WhenIdleAsync()).ConfigureAwait(false);
    }

    /// <summary>有界等待：超时就红，别把「挂住」当成「慢」（§276／§286／§287 同款）。</summary>
    /// <param name="pending">要等的任务。</param>
    /// <returns>可等待的任务。</returns>
    private static async Task WaitBoundedAsync(Task pending)
    {
        var won = await Task.WhenAny(pending, Task.Delay(TimeSpan.FromSeconds(20)))
            .ConfigureAwait(false);
        if (won != pending)
        {
            throw new TimeoutException("the agent never returned to idle");
        }

        await pending.ConfigureAwait(false);
    }

    /// <summary>日志里所有请求头事件。</summary>
    /// <param name="stack">那一套。</param>
    /// <returns>请求头事件列表。</returns>
    private static List<RequestHeaderEvent> Headers(Stack stack) =>
        stack.Session.SnapshotEvents().OfType<RequestHeaderEvent>().ToList();

    /// <summary>日志里所有回合结束事件。</summary>
    /// <param name="stack">那一套。</param>
    /// <returns>回合结束事件列表。</returns>
    private static List<TurnEndEvent> Endings(Stack stack) =>
        stack.Session.SnapshotEvents().OfType<TurnEndEvent>().ToList();

    /// <summary>落盘用户消息的文本块（逐字）。</summary>
    /// <param name="stack">那一套。</param>
    /// <returns>文本列表。</returns>
    private static List<string> UserTexts(Stack stack) =>
        [.. stack.Session.SnapshotEvents().OfType<UserMessageEvent>()
            .Select(entry => entry.Message.Content is [TextBlock { Text: var text }] ? text : "<非文本>")];

    /// <summary>落盘助手消息的文本块（逐字）。</summary>
    /// <param name="stack">那一套。</param>
    /// <returns>文本列表。</returns>
    private static List<string> AssistantTexts(Stack stack) =>
        [.. stack.Session.SnapshotEvents().OfType<AssistantMessageEvent>()
            .Select(entry => entry.Message.Content is [TextBlock { Text: var text }] ? text : "<非文本>")];

    /// <summary>这条请求声明了哪些工具（按声明顺序）。</summary>
    /// <param name="request">请求。</param>
    /// <returns>工具名。</returns>
    private static List<string> ToolNames(GenerateOptions request) =>
        (request.Tools ?? []).Select(schema => schema.Name).ToList();

    /// <summary>把一批 chunk 交出去，不引入额外的调度点。</summary>
    /// <param name="chunks">这批 chunk。</param>
    /// <returns>异步流。</returns>
    private static async IAsyncEnumerable<StreamChunk> Yield(params StreamChunk[] chunks)
    {
        foreach (var chunk in chunks)
        {
            yield return chunk;
        }

        await Task.CompletedTask;
    }

    /// <summary>上游 <c>MockAdapter([textResponse('one'), textResponse('two')])</c> 的等价物。</summary>
    private sealed class TwoTextAdapter : LlmAdapter
    {
        private int _calls;

        /// <inheritdoc />
        public override IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options)
        {
            var text = Interlocked.Increment(ref _calls) == 1 ? "one" : "two";
            return Yield(
                new BlockStartChunk(0, "text"),
                new TextDeltaChunk(0, text),
                new BlockEndChunk(0, new TextBlock(text)),
                new FinishChunk(StopFinish.Instance));
        }
    }
}
