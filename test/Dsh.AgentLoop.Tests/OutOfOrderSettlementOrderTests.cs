namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;

/// <summary>
/// 乱序结算下，<c>pre</c>／<c>post</c> 监听器与附加上下文仍按模型调用序
/// （上游 <c>tool-calls.spec.ts:360</c> 与 <c>:383</c>，真入口三条）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：§427 按 §198 重判 §426 尾「只剩 `:360`」的判词。</b>
/// ① `:383` 此前记为「已落」（<c>AppendsEachCallsContextsOnlyAfterAllToolResults</c>），
/// 但那条夹具的 <c>Execute</c> 直接 <c>Task.FromResult("echoed")</c> —— **顺序结算**；
/// 上游标题是 <b>not settlement order</b>，用 <c>release('2'); release('1')</c> 造乱序。
/// 顺序结算下「按完成序收集上下文」也会产出 <c>['ctx-c1','ctx-c2']</c> ⇒ 典型假绿，
/// 「不是结算序」这一半本仓没判过。
/// ② `:360` 的 <c>post</c> 数组与 `:230` 同源（<c>CommitReadyAsync</c> 同一个
/// <c>while(committed &lt; …)</c> 里 <c>FinalizeAsync</c> 与 <c>AppendToolResult</c> 共用一个游标，
/// <c>CommitsToolResultInModelOrderEvenWhenALaterCallSettlesFirst</c> 已用 gated 乱序判过提交序）；
/// 真正的独立观察点是 <b><c>pre</c> 数组</b>（<c>StartCallAsync</c> 的启动游标）、
/// 监听器拿到的身份，以及「两条数组都等于模型声明序」这个独立 oracle。
/// ③ 两格共用同一个真入口 gated 世界 ⇒ 按 §198「收一族要把同批候选全数过完」合成一片。
/// </para>
/// <para>
/// <b>⚠️ 夹具不能复用 <c>ToolCallSchedulerTests.Setup.Gated</c>：</b> 那是
/// <c>new ToolCallScheduler(FakeSeam, …)</c> 的<b>假接缝世界</b>，里面没有
/// <c>pre</c>／<c>post</c> 瀑布（§198「单元判据 ≠ 入口判据」）。本片沿用
/// <c>ToolInterceptionContextsTests.StartDriverAsync</c> 的真 <c>ToolRuntime</c> ＋
/// <c>ReactLoopAgent</c> 装配，工具体内挂异步 TCS 闸门，并显式声明
/// <c>IsConcurrencySafe = _ =&gt; true</c>（不声明会被判独占、第一条挂住后面就不启动）。
/// </para>
/// <para>
/// <b>⚠️ 造情形手段必须有牙齿（§305）：</b> TCS 走
/// <c>RunContinuationsAsynchronously</c> 时连续 <c>SetResult()</c> 的 continuation
/// 顺序不确定 —— 探针首版「顺序释放」跑出 <c>completed=[3,1,2]</c>、
/// 「乱序释放两条」跑出 <c>[1,2]</c>。所以每次<b>只放行一条、等它真的跑完再放下一条</b>，
/// 并在每条判据里先断言 <c>Completed</c> 逐位等于释放序，证明世界真的乱序；
/// 少了这一格，「按完成序收集」的实现可以碰巧全绿。
/// </para>
/// <para>
/// <b>形状差（写明等价物、不新增差异号）：</b> 上游 <c>gatedParallelTool('p')</c>
/// ⇒ 本仓 <c>DefineToolOptions.Execute</c> 内 TCS ＋ <c>IsConcurrencySafe</c>；
/// <c>until(() =&gt; gated.started.length === N)</c> ⇒ 有界 <c>Until</c> 等启动计数；
/// <c>waitForIdle</c> ⇒ <c>WhenIdleAsync()</c>（§254）；
/// <c>events(agent)</c> ⇒ <c>Session.SnapshotEvents()</c>；
/// 上游 <c>harness(adapter, 2)</c> 的 cap ⇒ 本仓默认 cap 足够，不照抄数字；
/// 参数写成合法的 <c>{"id":"1"}</c>（§256 同款 schema 校验形状差）。
/// </para>
/// <para>
/// <b>⚠️ 判据补格：</b> 上游只判两条／三条数组文本，没有「完成序真的反了」的读数、
/// 没有监听器身份与模型声明序的独立 oracle、没有顺序释放世界的正对照、
/// 没有下一趟请求与终局 ⇒ 三条判据各自配正对照，且乱序档与顺序档<b>各自跑完并逐位对比</b>
/// （§198「属性组合 ≠ 固定单点」）。
/// </para>
/// </remarks>
public sealed class OutOfOrderSettlementOrderTests
{
    private static SessionId Sid(string value) => new(value);

    private static UserMessage Message(string text) =>
        Messages.CreateUserMessage([new TextBlock(text)]);

    /// <summary>脚本化适配器（与 §260／§262／§425／§426 同形）。</summary>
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

    /// <summary>一个跑完的世界：四张观察表 + 落盘日志 + 驱动器。</summary>
    /// <param name="Pre">前步监听器看到的调用序。</param>
    /// <param name="Post">后步监听器看到的调用序。</param>
    /// <param name="Started">工具体进入闸门的顺序（按参数 id）。</param>
    /// <param name="Completed">工具体真正跑完的顺序（按参数 id）。</param>
    /// <param name="Log">会话事件快照。</param>
    /// <param name="Adapter">脚本化适配器。</param>
    /// <param name="Agent">循环真入口。</param>
    /// <param name="Session">被驱动的会话。</param>
    private sealed record World(
        List<string> Pre,
        List<string> Post,
        List<string> Started,
        List<string> Completed,
        List<SessionEvent> Log,
        ScriptedAdapter Adapter,
        ReactLoopAgent Agent,
        Session Session);

    /// <summary>
    /// 装真入口并跑一个 gated 世界；<paramref name="releaseOrder"/> 是逐条放行顺序，
    /// <paramref name="contexts"/> 决定 post 监听器要不要注入附加上下文。
    /// </summary>
    /// <param name="count">这一批的模型调用条数。</param>
    /// <param name="releaseOrder">按参数 id 的放行顺序。</param>
    /// <param name="contexts">是否注入 <c>ctx-{callId}</c> 上下文。</param>
    /// <returns>跑完的世界。</returns>
    private static async Task<World> RunAsync(int count, string[] releaseOrder, bool contexts)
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

        var gates = new Dictionary<string, TaskCompletionSource>(StringComparer.Ordinal);
        for (var i = 1; i <= count; i++)
        {
            gates[i.ToString(System.Globalization.CultureInfo.InvariantCulture)] =
                new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        var started = new List<string>();
        var completed = new List<string>();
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
            IsConcurrencySafe = _ => true,
            Execute = async (args, _) =>
            {
                var id = (string)((IReadOnlyDictionary<string, object?>)args!)["id"]!;
                lock (started)
                {
                    started.Add(id);
                }

                await gates[id].Task.ConfigureAwait(false);
                lock (completed)
                {
                    completed.Add(id);
                }

                return (object?)("done-" + id);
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

            return ((Func<object?>)args[^1]!)();
        });
        _ = ctx.On(ToolEvents.PostExecute, args =>
        {
            var exec = Assert.IsType<ToolExecution>(args[0]);
            lock (post)
            {
                post.Add(exec.CallId.Value);
            }

            return contexts
                ? PostToolDecisions.Accept(
                [
                    Messages.CreateUserMessage(
                        [new TextBlock($"ctx-{exec.CallId.Value}")],
                        new OpaqueMessageSource("p", "{\"kind\":\"p\"}")),
                ])
                : ((Func<object?>)args[^1]!)();
        });

        var adapter = new ScriptedAdapter([Calls(count), TextScript("done")]);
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

        agent.Followup(Message("go"));
        await Until(
            () =>
            {
                lock (started)
                {
                    return started.Count == count;
                }
            },
            "每条工具体都应进入闸门");

        // ⚠️ 逐条放行并等该条真的完成：连续 SetResult 的 continuation 顺序不确定，
        // 不这么等「释放序」不等于「完成序」，乱序世界会假绿。
        foreach (var id in releaseOrder)
        {
            gates[id].SetResult();
            await Until(
                () =>
                {
                    lock (completed)
                    {
                        return completed.Contains(id, StringComparer.Ordinal);
                    }
                },
                $"{id} 应完成");
        }

        await agent.WhenIdleAsync();

        return new World(
            pre,
            post,
            started,
            completed,
            session.SnapshotEvents().ToList(),
            adapter,
            agent,
            session);
    }

    /// <summary>有界等待；超时就响亮失败，不许无限挂住。</summary>
    /// <param name="condition">条件。</param>
    /// <param name="what">超时消息。</param>
    /// <returns>判据的完成。</returns>
    private static async Task Until(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
            {
                throw new TimeoutException(what);
            }

            await Task.Delay(5).ConfigureAwait(false);
        }
    }

    /// <summary>上游 <c>multiCall</c> N 条的等价物。</summary>
    /// <param name="count">调用条数。</param>
    /// <returns>适配器脚本的一趟。</returns>
    private static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> Calls(int count)
    {
        var chunks = new List<StreamChunk>();
        for (var i = 0; i < count; i++)
        {
            var id = (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var args = "{\"id\":\"" + id + "\"}";
            chunks.Add(new BlockStartChunk(i, "tool-call"));
            chunks.Add(new ToolCallDeltaChunk(i, new ToolCallId("c" + id), "p", args));
            chunks.Add(new BlockEndChunk(i, new ToolCallBlock(new ToolCallId("c" + id), "p", args)));
        }

        chunks.Add(new UsageChunk(new TokenUsage(10, 5)));
        chunks.Add(new FinishChunk(ToolCallsFinish.Instance));
        return Chunks([.. chunks]);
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

    /// <summary>会话里按落盘序的模型调用 id（独立 oracle）。</summary>
    /// <param name="world">那个世界。</param>
    /// <returns>调用 id 列表。</returns>
    private static List<string> DeclaredCallIds(World world) =>
        [.. world.Log
            .OfType<AssistantMessageEvent>()
            .SelectMany(entry => entry.Message.Content.OfType<ToolCallBlock>())
            .Select(block => block.Id.Value)];

    /// <summary>工具结果的 callId 列表。</summary>
    /// <param name="world">那个世界。</param>
    /// <returns>调用 id 列表。</returns>
    private static List<string> ResultCallIds(World world) =>
        [.. world.Log.OfType<ToolResultEvent>().Select(entry => entry.Message.ToolCallId.Value)];

    /// <summary>注入的附加上下文文本（按落盘序）。</summary>
    /// <param name="world">那个世界。</param>
    /// <returns>文本列表。</returns>
    private static List<string> ContextTexts(World world) =>
        [.. world.Log
            .OfType<UserMessageEvent>()
            .Where(entry => entry.Message.Source.Kind != "user")
            .Select(entry => Assert.IsType<TextBlock>(Assert.Single(entry.Message.Content)).Text)];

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
    /// 三条调用按 3→2→1 乱序结算时，<c>pre</c>／<c>post</c> 仍各自逐位等于模型声明序，
    /// 三条结果也按模型序；先判完成序真的是 <c>[3,2,1]</c>，证明世界没有假绿。
    /// </summary>
    /// <returns>判据的完成。</returns>
    [Fact]
    public async Task PreAndPostExecuteObserveModelOrderWhenSettlementIsReversed()
    {
        var world = await RunAsync(count: 3, ["3", "2", "1"], contexts: false);

        Assert.Equal(["1", "2", "3"], world.Started);
        Assert.Equal(["3", "2", "1"], world.Completed);
        Assert.Equal(["c1", "c2", "c3"], world.Pre);
        Assert.Equal(["c1", "c2", "c3"], world.Post);

        var declared = DeclaredCallIds(world);
        Assert.Equal(["c1", "c2", "c3"], declared);
        // 独立 oracle：两条监听器数组都与模型声明序逐位相等，而不是彼此抄一遍。
        Assert.Equal(declared, world.Pre);
        Assert.Equal(declared, world.Post);
        Assert.Equal(declared, ResultCallIds(world));

        Assert.Equal(3, world.Log.OfType<ToolCallEvent>().Count());
        Assert.Equal(2, world.Adapter.Requests.Count);
        Assert.Equal(AgentStatus.Idle, world.Agent.Status);
        Assert.IsType<CompletedTurnEnd>(Assert.Single(world.Log.OfType<TurnEndEvent>()).Reason);
    }

    /// <summary>
    /// 两条调用按 2→1 乱序结算时，附加上下文仍是 <c>['ctx-c1','ctx-c2']</c>（不是结算序），
    /// 且位置在最后一条 <c>tool/result</c> 之后；顺序释放世界作正对照。
    /// </summary>
    /// <returns>判据的完成。</returns>
    [Fact]
    public async Task AdditionalContextsKeepModelOrderNotSettlementOrder()
    {
        var reversed = await RunAsync(count: 2, ["2", "1"], contexts: true);
        Assert.Equal(["2", "1"], reversed.Completed);

        Assert.Equal(["ctx-c1", "ctx-c2"], ContextTexts(reversed));
        Assert.Equal(["c1", "c2"], ResultCallIds(reversed));

        var injected = reversed.Log.OfType<UserMessageEvent>()
            .First(entry => entry.Message.Source.Kind != "user");
        var lastResult = reversed.Log.FindLastIndex(entry => entry is ToolResultEvent);
        Assert.True(lastResult < reversed.Log.IndexOf(injected));

        // 正对照：顺序释放也得到同样的文本与位置，但完成序确实不同。
        var ordered = await RunAsync(count: 2, ["1", "2"], contexts: true);
        Assert.Equal(["1", "2"], ordered.Completed);
        Assert.Equal(["ctx-c1", "ctx-c2"], ContextTexts(ordered));
        Assert.Equal(["c1", "c2"], ResultCallIds(ordered));
        Assert.Equal(ContextTexts(reversed), ContextTexts(ordered));
    }

    /// <summary>
    /// 乱序档与顺序档各自跑完并逐位对比三条数组与结果，下一趟请求按模型序带着
    /// 三条工具结果与三条上下文，回合都 <c>completed</c>／Idle —— 少了两档对比，
    /// 「按完成序收集」的实现可以碰巧全绿。
    /// </summary>
    /// <returns>判据的完成。</returns>
    [Fact]
    public async Task BothReleaseOrdersSettleAlikeAndTheNextRequestSeesModelOrder()
    {
        var reversed = await RunAsync(count: 3, ["3", "2", "1"], contexts: true);
        var ordered = await RunAsync(count: 3, ["1", "2", "3"], contexts: true);

        Assert.Equal(["3", "2", "1"], reversed.Completed);
        Assert.Equal(["1", "2", "3"], ordered.Completed);

        foreach (var world in new[] { reversed, ordered })
        {
            Assert.Equal(["c1", "c2", "c3"], world.Pre);
            Assert.Equal(["c1", "c2", "c3"], world.Post);
            Assert.Equal(["c1", "c2", "c3"], ResultCallIds(world));
            Assert.Equal(["ctx-c1", "ctx-c2", "ctx-c3"], ContextTexts(world));
            Assert.Equal(2, world.Adapter.Requests.Count);
            Assert.Equal(AgentStatus.Idle, world.Agent.Status);
            Assert.IsType<CompletedTurnEnd>(Assert.Single(world.Log.OfType<TurnEndEvent>()).Reason);

            var text = RequestText(world.Adapter.Requests[1]);
            var positions = new[]
            {
                "done-1", "done-2", "done-3", "ctx-c1", "ctx-c2", "ctx-c3",
            }
            .Select(token => text.IndexOf(token, StringComparison.Ordinal))
            .ToList();
            Assert.All(positions, position => Assert.True(position >= 0));
            Assert.All(
                positions.Zip(positions.Skip(1)),
                pair => Assert.True(pair.First < pair.Second));
        }

        // 两档形状逐位一致：完成序不同，但落盘与监听器的模型序不许跟着变。
        Assert.Equal(ordered.Pre, reversed.Pre);
        Assert.Equal(ordered.Post, reversed.Post);
        Assert.Equal(ResultCallIds(ordered), ResultCallIds(reversed));
        Assert.Equal(ContextTexts(ordered), ContextTexts(reversed));
    }
}
