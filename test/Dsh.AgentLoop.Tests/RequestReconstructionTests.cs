namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;

/// <summary>
/// 请求构建那半边：配置解析、适配器绑定、请求头四种理由、请求上下文去重、
/// 工具增删通知、请求派生（上游 <c>packages/core/agent-loop/src/agent.ts</c> 的 400–705 行）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一片只判"请求是怎么建出来的"，不判"模型回了什么"。</b>
/// 上游那个 <c>step()</c> 有两半：前半边建请求（<c>prepareRequest</c> ＋ <c>buildRequest</c>），
/// 后半边消费流（<c>AssistantStreamAttempt</c> ＋ 工具派发 ＋ request-error 重试）。
/// 这一片只落前半边，于是判据不需要知道任何 chunk 的形状——
/// 假 runner 站在缝的另一边把后半边接掉，它记下"建好的请求"就立刻收口。
/// </para>
/// <para>
/// <b>于是"一次唤醒 ＝ 一个回合 ＝ 一个请求"。</b> 上游那些"同一个回合里走三步"的判据
/// （<c>each step request within a turn append-extends…</c>）在这里落成"两个回合"的版本：
/// 前缀延伸这件事是 <c>buildRequest</c> 的属性，不需要真的消费三步才看得见。
/// 需要真实多步的那些留在下一片（§237）。
/// </para>
/// <para>
/// <b>⚠️ 判据只钉"事件在哪儿发生"。</b> 这一片最容易写成"最终结论对就好"的那些格子
/// （<c>request/header</c> 的理由、<c>request/context</c> 的条数）其实都有第二条能走到同一个
/// 结论的路：例如头那条，判"日志里只有一个头"在"每次都记一条头但被折叠覆盖"时也绿。
/// 所以理由与条数分开判，且每处都配一条"另一种走法会不一样"的对照。
/// </para>
/// </remarks>
public sealed class RequestReconstructionTests
{
    private static SessionId Sid(string value) => new(value);

    private static UserMessage Message(string text) =>
        Messages.CreateUserMessage([new TextBlock(text)]);

    /// <summary>装好的驱动器与它那一套服务。</summary>
    /// <param name="Ctx">上下文。</param>
    /// <param name="Agent">驱动器。</param>
    /// <param name="Session">它驱动的会话。</param>
    /// <param name="Requests">真的发到适配器的那份请求（每条一次）。</param>
    /// <param name="Llm">那个 llm 运行时。</param>
    /// <param name="Tools">工具运行时（只有装了它才非 <see langword="null"/>）。</param>
    private sealed record Stack(
        Context Ctx,
        ReactLoopAgent Agent,
        Session Session,
        List<GenerateOptions> Requests,
        LlmRuntime Llm,
        ToolRuntime? Tools);

    private static async Task<Stack> StartAsync(
        AgentOptions? options = null,
        IReadOnlyList<(string Provider, LlmAdapter Adapter)>? adapters = null,
        IReadOnlyList<SessionEvent>? seed = null,
        string sessionId = "request",
        bool withTools = false)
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
        if (withTools)
        {
            await ctx.Plugin(ToolRuntime.Plugin).AwaitAsync();
        }

        // ⚠️ 每条请求都经**一层记录包装**落到真适配器上。上游那些判据读的是
        // `mockAdapter.requests`，本仓读的是同一件事——但记录点放在"真的交给了适配器"那一刻，
        // 于是"请求建好了却没发出去"这种情形不会被记成"发过了"。
        var requests = new List<GenerateOptions>();
        var llm = new LlmRuntime(ctx);
        foreach (var (provider, adapter) in adapters ?? [("mock", new TextAdapter())])
        {
            _ = llm.RegisterAdapter([provider], new RecordingAdapter(adapter, requests));
        }

        var session = store.Create(
            id: Sid(sessionId),
            options: seed is null ? null : new CreateSessionOptions { Seed = seed });
        var agent = new ReactLoopAgent(
            ctx,
            session.Id,
            options ?? new AgentOptions { Provider = "mock", Model = "mock" },
            session,
            projections,
            new AgentLoopConfig(),
            llm,
            prompt);

        var tools = withTools
            ? Assert.IsType<ToolRuntime>(ctx.Get<ToolRuntime>(ToolRuntime.ServiceName))
            : null;
        return new Stack(ctx, agent, session, requests, llm, tools);
    }

    /// <summary>日志里所有请求头事件。</summary>
    private static List<RequestHeaderEvent> Headers(Session session) =>
        session.SnapshotEvents().OfType<RequestHeaderEvent>().ToList();

    /// <summary>日志里所有请求上下文事件。</summary>
    private static List<RequestContextEvent> Contexts(Session session) =>
        session.SnapshotEvents().OfType<RequestContextEvent>().ToList();

    /// <summary>日志里所有回合结束事件。</summary>
    private static List<TurnEndEvent> Endings(Session session) =>
        session.SnapshotEvents().OfType<TurnEndEvent>().ToList();

    /// <summary>日志里所有开发者角色消息事件（工具增删通知）。</summary>
    private static List<DeveloperMessageEvent> Developers(Session session) =>
        session.SnapshotEvents().OfType<DeveloperMessageEvent>().ToList();

    /// <summary>让驱动器跑完一次唤醒（＝一个回合）。</summary>
    /// <param name="stack">那一套。</param>
    /// <param name="text">这一趟说的话。</param>
    /// <returns>一个可等待的任务（驱动器已经开跑）。</returns>
    private static async Task WakeAsync(Stack stack, string text = "go")
    {
        stack.Agent.Followup(Message(text));
        await stack.Agent.WhenIdleAsync();
    }

    /// <summary>在 <c>agent/request</c> 瀑布里改写提议。</summary>
    /// <param name="ctx">上下文。</param>
    /// <param name="rewrite">收到（回合号、种子里解出来的配置），返回要换成什么；返回 <see langword="null"/> 表示不改。</param>
    private static void RewriteRequest(
        Context ctx,
        Func<long, LlmCallConfig, LlmCallConfig?> rewrite) =>
        _ = ctx.On(
            AgentEventNames.Request,
            args => RewriteRequestAsync(args, rewrite));

    private static async Task<object?> RewriteRequestAsync(
        object?[] args,
        Func<long, LlmCallConfig, LlmCallConfig?> rewrite)
    {
        var payload = Assert.IsType<AgentRequestPayload>(args[0]);
        var next = Assert.IsType<Func<object?>>(args[^1]);
        var seed = await AgentEvents.SettleAsync<LlmCallConfig>(next()).ConfigureAwait(false);
        return rewrite(payload.Turn, seed) ?? (object)seed;
    }

    /// <summary>在 <c>agent/pre-step</c> 瀑布里给某个回合起一串新序列。</summary>
    /// <param name="ctx">上下文。</param>
    /// <param name="turn">哪个回合。</param>
    private static void StartSeriesOnTurn(Context ctx, long turn) =>
        _ = ctx.On(
            AgentEventNames.PreStep,
            args => StartSeriesAsync(args, turn));

    private static async Task<object?> StartSeriesAsync(object?[] args, long turn)
    {
        var payload = Assert.IsType<AgentPreStepPayload>(args[0]);
        var next = Assert.IsType<Func<object?>>(args[^1]);
        var decision = await AgentEvents.SettleAsync<PreStepDecision>(next()).ConfigureAwait(false);
        return decision is EnterPreStep enter && payload.Turn == turn
            ? enter with { StartsRequestSeries = true }
            : decision;
    }

    [Fact]
    public async Task TheFirstRequestLogsOneInitialHeader()
    {
        var stack = await StartAsync();
        await WakeAsync(stack);

        var headers = Headers(stack.Session);
        Assert.Single(headers);
        Assert.Equal(RequestHeaderReason.Initial, headers[0].Reason);
        Assert.False(headers[0].StartsSeries);
        Assert.Equal("mock", headers[0].Header.Config.Provider);
        Assert.Equal("mock", headers[0].Header.Config.Model);
    }

    [Fact]
    public async Task ALaterTurnAppendExtendsThePreviousTurn()
    {
        var stack = await StartAsync();
        await WakeAsync(stack, "first");
        await WakeAsync(stack, "second");

        Assert.Equal(2, stack.Requests.Count);
        var first = stack.Requests[0];
        var second = stack.Requests[1];

        // 严格前缀延伸：第二个请求是第一个的**真前缀延伸**，不是"另起一份"。
        Assert.True(second.Messages.Count > first.Messages.Count);
        Assert.Equal(first.Messages, second.Messages.Take(first.Messages.Count));

        // 头没变 ⇒ 整段日志里只有最初那一个头，而且理由是 initial。
        var reasons = Headers(stack.Session).Select(header => header.Reason).ToList();
        Assert.Equal([RequestHeaderReason.Initial], reasons);
    }

    [Fact]
    public async Task StartsANewSeriesOnlyWhenTheAdmittedStepAsksForOne()
    {
        var stack = await StartAsync();
        StartSeriesOnTurn(stack.Ctx, turn: 2);

        await WakeAsync(stack, "first");
        await WakeAsync(stack, "second series");

        var reasons = Headers(stack.Session).Select(header => header.Reason).ToList();
        Assert.Equal([RequestHeaderReason.Initial, RequestHeaderReason.Series], reasons);

        // 起新序列**不影响**请求本身的前缀延伸：换的是"序列"这个标记，不是消息。
        var first = stack.Requests[0];
        var second = stack.Requests[1];
        Assert.True(second.Messages.Count > first.Messages.Count);
        Assert.Equal(first.Messages, second.Messages.Take(first.Messages.Count));
    }

    [Fact]
    public async Task RetainsTheSeriesDeclarationWhenTheRequestAlsoChangesItsHeader()
    {
        var stack = await StartAsync();
        StartSeriesOnTurn(stack.Ctx, turn: 2);
        RewriteRequest(stack.Ctx, (turn, config) =>
            turn == 2 ? config with { MaxTokens = 1024 } : null);

        await WakeAsync(stack, "first");
        await WakeAsync(stack, "second series");

        var headers = Headers(stack.Session);
        Assert.Equal(2, headers.Count);
        Assert.Equal(RequestHeaderReason.Initial, headers[0].Reason);
        Assert.Equal(RequestHeaderReason.Change, headers[1].Reason);

        // ⚠️ 这一格是本条判据的重点：头变了**而且**要起新序列时，两件事都要记下来。
        // 写成"若头变了就不看 startsSeries"会让这里变成 false，而日志看上去"少一个标记"
        // ——表面不换代，下一步的提示词接着上一段追加。
        Assert.True(headers[1].StartsSeries);
    }

    [Fact]
    public async Task LogsAnAdapterOwnedMaxTokensDefaultBeforeDispatch()
    {
        var adapter = new CapacityAdapter(new Dictionary<string, int>(), defaultMaxTokens: 256_000);
        var stack = await StartAsync(adapters: [("mock", adapter)]);
        await WakeAsync(stack);

        // 适配器自己物化了输出上限 ⇒ 请求带着它，头也记着它。
        var request = Assert.Single(stack.Requests);
        Assert.Equal(256_000, request.MaxTokens);

        var header = Assert.Single(Headers(stack.Session)).Header;
        Assert.Equal(256_000, header.Config.MaxTokens);
        Assert.NotNull(header.AdapterDefaults);
        Assert.True(header.AdapterDefaults.MaxTokens);
        Assert.False(header.AdapterDefaults.ReasoningEffort);
    }

    [Fact]
    public async Task RematerializesTheAdapterMaxTokensAfterAProviderSwitch()
    {
        var deepseek = new CapacityAdapter(new Dictionary<string, int>(), defaultMaxTokens: 256_000);
        var other = new CapacityAdapter(new Dictionary<string, int>(), defaultMaxTokens: 8_192);
        var stack = await StartAsync(
            options: new AgentOptions { Provider = "deepseek", Model = "deepseek-model" },
            adapters: [("deepseek", deepseek), ("other", other)]);
        RewriteRequest(stack.Ctx, (turn, config) => turn == 2
            ? config with { Provider = "other", Model = "other-model" }
            : null);

        await WakeAsync(stack, "first");
        await WakeAsync(stack, "second");

        // 第二次请求走的是**新路由自己的**默认值，不是把上一代那个 256000 带过去。
        Assert.Equal(256_000, stack.Requests[0].MaxTokens);
        Assert.Equal(8_192, stack.Requests[1].MaxTokens);

        var headers = Headers(stack.Session);
        Assert.Equal([256_000, 8_192], headers.Select(header => header.Header.Config.MaxTokens).ToList());
        Assert.All(headers, header => Assert.True(header.Header.AdapterDefaults?.MaxTokens));
    }

    [Fact]
    public async Task PreservesAnExplicitAgentMaxTokensAcrossAProviderSwitch()
    {
        var deepseek = new CapacityAdapter(new Dictionary<string, int>(), defaultMaxTokens: 256_000);
        var other = new CapacityAdapter(new Dictionary<string, int>(), defaultMaxTokens: 8_192);
        var stack = await StartAsync(
            options: new AgentOptions
            {
                Provider = "deepseek",
                Model = "deepseek-model",
                MaxTokens = 4_096,
            },
            adapters: [("deepseek", deepseek), ("other", other)]);
        RewriteRequest(stack.Ctx, (turn, config) => turn == 2
            ? config with { Provider = "other", Model = "other-model" }
            : null);

        await WakeAsync(stack, "first");
        await WakeAsync(stack, "second");

        // 调用方自己设的上限跨路由保留：适配器的 8192 与 256000 都不许盖掉它。
        Assert.Equal(4_096, stack.Requests[0].MaxTokens);
        Assert.Equal(4_096, stack.Requests[1].MaxTokens);

        var headers = Headers(stack.Session);
        Assert.Equal([4_096, 4_096], headers.Select(header => header.Header.Config.MaxTokens).ToList());
        Assert.All(headers, header => Assert.Null(header.Header.AdapterDefaults));
    }

    [Fact]
    public async Task SupportsPerTurnEffortChangesAndRestoresTheEffectiveValue()
    {
        var reasoning = new LlmModelReasoningInfo(
            [
                new LlmReasoningEffortInfo(new ReasoningEffortId("high"), "High"),
                new LlmReasoningEffortInfo(new ReasoningEffortId("max"), "Max"),
            ],
            new ReasoningEffortId("high"));
        var adapter = new CapacityAdapter(new Dictionary<string, int>(), reasoning: reasoning);
        var stack = await StartAsync(adapters: [("mock", adapter)]);
        RewriteRequest(stack.Ctx, (turn, config) => turn == 2
            ? config with { ReasoningEffort = new ReasoningEffortId("max") }
            : null);

        await WakeAsync(stack, "first");
        await WakeAsync(stack, "second");

        Assert.Equal(
            [new ReasoningEffortId("high"), new ReasoningEffortId("max")],
            stack.Requests.Select(request => request.ReasoningEffort).ToList());

        var headers = Headers(stack.Session);
        Assert.Equal(
            [new ReasoningEffortId("high"), new ReasoningEffortId("max")],
            headers.Select(header => header.Header.Config.ReasoningEffort).ToList());
        Assert.Equal(
            [RequestHeaderReason.Initial, RequestHeaderReason.Change],
            headers.Select(header => header.Reason).ToList());

        // 第一轮那一档是**适配器**物化的（调用方没给），第二轮是调用方给的。
        Assert.True(headers[0].Header.AdapterDefaults?.ReasoningEffort);
        Assert.Null(headers[1].Header.AdapterDefaults);
    }

    [Fact]
    public async Task AResumedInstanceLogsAResumeReasonAndInheritsTheSameModelEffort()
    {
        // 先跑一次，造出一份"已有头、且头里那一档是适配器物化的"日志。
        var reasoning = new LlmModelReasoningInfo(
            [
                new LlmReasoningEffortInfo(new ReasoningEffortId("high"), "High"),
                new LlmReasoningEffortInfo(new ReasoningEffortId("max"), "Max"),
            ],
            new ReasoningEffortId("high"));
        var first = await StartAsync(
            adapters: [("mock", new CapacityAdapter(new Dictionary<string, int>(), reasoning: reasoning))],
            sessionId: "resume-a");
        await WakeAsync(first, "first");
        var seed = first.Session.SnapshotEvents();

        // 在**同一份日志**上起第二个驱动器：它自己还没记过头 ⇒ 走"续跑"那一支。
        var resumed = await StartAsync(
            adapters: [("mock", new CapacityAdapter(new Dictionary<string, int>(), reasoning: reasoning))],
            seed: seed,
            sessionId: "resume-b");
        await WakeAsync(resumed, "resumed");

        var headers = Headers(resumed.Session);
        Assert.Equal(RequestHeaderReason.Initial, headers[0].Reason);
        Assert.Equal(RequestHeaderReason.Resume, headers[^1].Reason);

        // 同一代模型 ⇒ 继承那个**不是适配器物化**的强度（这里没有 ⇒ 重新物化成 high）。
        Assert.Equal(
            new ReasoningEffortId("high"),
            resumed.Requests[0].ReasoningEffort);
    }

    [Fact]
    public async Task ResumedInstancesInheritTheEffortOnlyForTheSameModel()
    {
        // 上游那段循环：同一份日志、两代模型各起一个续跑实例 ——
        // 同一代模型继承日志里那个强度，换一代就落回**新适配器**的默认值。
        // 抄字面量：`[['mock', 'max'], ['replacement', 'high']]`。
        var reasoning = new LlmModelReasoningInfo(
            [
                new LlmReasoningEffortInfo(new ReasoningEffortId("high"), "High"),
                new LlmReasoningEffortInfo(new ReasoningEffortId("max"), "Max"),
            ],
            new ReasoningEffortId("high"));

        // 第一个实例：强度是**调用方**给的（不是适配器物化的），于是它能被继承。
        var first = await StartAsync(
            options: new AgentOptions
            {
                Provider = "mock",
                Model = "mock",
                ReasoningEffort = new ReasoningEffortId("max"),
            },
            adapters: [("mock", new CapacityAdapter(new Dictionary<string, int>(), reasoning: reasoning))],
            sessionId: "effort-a");
        await WakeAsync(first, "first");
        var seed = first.Session.SnapshotEvents();
        Assert.Null(Assert.Single(Headers(first.Session)).Header.AdapterDefaults);

        foreach (var (model, effort) in new[]
                 {
                     ("mock", "max"),
                     ("replacement", "high"),
                 })
        {
            var resumed = await StartAsync(
                options: new AgentOptions { Provider = "mock", Model = model },
                adapters: [("mock", new CapacityAdapter(new Dictionary<string, int>(), reasoning: reasoning))],
                seed: seed,
                sessionId: $"effort-{model}");
            await WakeAsync(resumed, "resumed");

            Assert.Equal(
                new ReasoningEffortId(effort),
                resumed.Requests[0].ReasoningEffort);
            Assert.Equal(RequestHeaderReason.Resume, Headers(resumed.Session)[^1].Reason);
        }
    }

    [Fact]
    public async Task AnAgentWithoutProviderOrModelFailsWithAClearError()
    {
        var stack = await StartAsync(options: new AgentOptions());
        await WakeAsync(stack);

        Assert.Empty(stack.Requests);
        var ending = Assert.IsType<ErrorTurnEnd>(Assert.Single(Endings(stack.Session)).Reason);

        // 上游那句话是 `has no provider/model: set AgentOptions.provider and AgentOptions.model …`
        Assert.Contains("has no provider/model", ending.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheRequestWaterfallCanSupplyTheModelForAModellessAgent()
    {
        var stack = await StartAsync(options: new AgentOptions());
        RewriteRequest(stack.Ctx, (_, _) => new LlmCallConfig { Provider = "mock", Model = "mock" });

        await WakeAsync(stack);

        var request = Assert.Single(stack.Requests);
        Assert.Equal("mock", request.Provider);
        Assert.Equal("mock", request.Model);
        Assert.Single(Headers(stack.Session));
    }

    [Fact]
    public async Task AnUnregisteredRouteIsToleratedByThePreparation()
    {
        // 没有注册任何适配器 ⇒ 那条路由"没有适配器"。上游那句是
        // `if (!(error instanceof LlmError) || error.code !== 'NO_ADAPTER') throw error`：
        // 中间件可以替它服务，所以驱动器不许把整步判死。
        var stack = await StartAsync(options: new AgentOptions { Provider = "listener", Model = "virtual" });

        // ⚠️ 这一格现在真的把"中间件替它服务"接上了：`llm/stream` 监听器**不调 next**，
        // 自己交一条流。于是这个判据同时钉住两件事——准备阶段容忍了 NO_ADAPTER，
        // 而且那次派发真的走到了 waterfall（适配器一个都没有）。
        var served = new List<GenerateOptions>();
        _ = stack.Ctx.On(LlmRuntime.StreamEvent, args =>
        {
            served.Add((GenerateOptions)args[0]!);
            return VirtualResponse();
        });

        await WakeAsync(stack);

        // 请求建出来了，头也记的是**提议本身**（不是空配置、不是失败）。
        var request = Assert.Single(served);
        Assert.Equal("listener", request.Provider);
        var header = Assert.Single(Headers(stack.Session)).Header;
        Assert.Equal("listener", header.Config.Provider);
        Assert.Equal("virtual", header.Config.Model);
        Assert.Single(Endings(stack.Session));
        Assert.IsNotType<ErrorTurnEnd>(Endings(stack.Session)[0].Reason);

        static async IAsyncEnumerable<StreamChunk> VirtualResponse()
        {
            yield return new TextDeltaChunk(0, "virtual");
            yield return new FinishChunk(StopFinish.Instance);
            await Task.CompletedTask.ConfigureAwait(false);
        }
    }

    [Fact]
    public async Task RecordsCapacityOnceAndSkipsItWhileTheRouteIsUnchanged()
    {
        var adapter = new CapacityAdapter(new Dictionary<string, int> { ["mock"] = 128_000 });
        var stack = await StartAsync(adapters: [("mock", adapter)]);

        await WakeAsync(stack, "first");
        await WakeAsync(stack, "second");

        var contexts = Contexts(stack.Session);
        Assert.Single(contexts);
        Assert.Equal("mock", contexts[0].Context.Provider);
        Assert.Equal("mock", contexts[0].Context.Model);
        Assert.Equal(128_000, contexts[0].Context.ContextWindow);

        // 只记日志：它**不许**进表面（进去了就会被当成一条要发给模型的消息）。
        // ⚠️ 这一格用反射判**类型**，不用 `is`：`is` 在这里会被编译器判成"恒假"（CS0184），
        // 而那正是要钉住的事实——它不是一个表面事件，所以它在类型上就到不了请求里。
        Assert.False(typeof(CitingSurfaceSessionEvent).IsAssignableFrom(typeof(RequestContextEvent)));
    }

    [Fact]
    public async Task RecordsASecondCapacityWhenTheRouteChanges()
    {
        var adapter = new CapacityAdapter(new Dictionary<string, int>
        {
            ["small"] = 64_000,
            ["large"] = 256_000,
        });
        var stack = await StartAsync(
            options: new AgentOptions { Provider = "mock", Model = "small" },
            adapters: [("mock", adapter)]);
        RewriteRequest(stack.Ctx, (turn, config) => turn == 2
            ? config with { Provider = "mock", Model = "large" }
            : null);

        await WakeAsync(stack, "first");
        await WakeAsync(stack, "second");

        Assert.Equal(
            [64_000L, 256_000L],
            Contexts(stack.Session).Select(context => context.Context.ContextWindow).ToList());
    }

    [Fact]
    public async Task RecordsAndDeduplicatesARouteWhoseAdapterAdvertisesNoCapacity()
    {
        // 一条"什么都不声明"的适配器：没有容量也要**记一条**，否则"没容量"与"还没问过"分不清。
        var stack = await StartAsync(adapters: [("mock", new CapacityAdapter(new Dictionary<string, int>()))]);

        await WakeAsync(stack, "first");
        await WakeAsync(stack, "second");

        var contexts = Contexts(stack.Session);
        Assert.Single(contexts);
        Assert.Equal("mock", contexts[0].Context.Provider);
        Assert.Equal("mock", contexts[0].Context.Model);
        Assert.Null(contexts[0].Context.ContextWindow);
    }

    [Fact]
    public async Task ClearsAPreviousCapacityWhenTheNextRouteAdvertisesNone()
    {
        var adapter = new CapacityAdapter(new Dictionary<string, int> { ["known"] = 64_000 });
        var stack = await StartAsync(
            options: new AgentOptions { Provider = "mock", Model = "known" },
            adapters: [("mock", adapter)]);
        RewriteRequest(stack.Ctx, (turn, config) => turn == 2
            ? config with { Provider = "mock", Model = "unknown" }
            : null);

        await WakeAsync(stack, "first");
        await WakeAsync(stack, "second");

        // 第二条必须**再记一次**（路由变了），而且它的容量是缺席——
        // 不是把旧的 64000 留着。留着会让"这条路由能装多少"变成上一代的事实。
        var contexts = Contexts(stack.Session);
        Assert.Equal(2, contexts.Count);
        Assert.Equal(64_000, contexts[0].Context.ContextWindow);
        Assert.Equal("unknown", contexts[1].Context.Model);
        Assert.Null(contexts[1].Context.ContextWindow);
    }

    [Fact]
    public async Task TheRequestIsDispatchedAfterTheStepIsOpened()
    {
        var stack = await StartAsync();
        await WakeAsync(stack);

        // 顺序是 `step/start` → 建请求 → 派发。上游那句的理由是：
        // 一次请求失败时，日志里已经有"这一步开了"，于是读者看得见"哪一步发的请求没成功"，
        // 而不是"这一步根本没发生"。
        var events = stack.Session.SnapshotEvents().ToList();
        var stepIndex = events.FindIndex(evt => evt is StepStartEvent);
        var headerIndex = events.FindIndex(evt => evt is RequestHeaderEvent);
        Assert.True(stepIndex >= 0);
        Assert.True(headerIndex >= 0);
        Assert.True(stepIndex < headerIndex);
        Assert.Single(stack.Requests);
    }

    [Fact]
    public async Task TheRequestCarriesTheDerivedHistoryAndTheSessionIdentity()
    {
        var stack = await StartAsync();
        await WakeAsync(stack);

        var request = Assert.Single(stack.Requests);
        Assert.Contains(request.Messages, message => message.Role == MessageRoles.User);
        Assert.Equal(stack.Session.Id.Value, request.SessionId);
        Assert.False(request.Signal.IsCancellationRequested);
    }

    [Fact]
    public async Task TheRequestCarriesTheToolHistory()
    {
        var stack = await StartAsync();
        await WakeAsync(stack);

        var request = Assert.Single(stack.Requests);
        Assert.NotNull(request.ToolHistory);
    }

    [Fact]
    public async Task AnInjectDuringTheRequestWaterfallJoinsTheNextRequest()
    {
        // 上游（`an inject() during the agent/request waterfall joins the NEXT request`）：
        // 瀑布期间插进来的话**不**改这一次请求——请求的内容是**步/开始**那个边界上派生的，
        // 而那条消息要到下一次派生才在日志里。
        var stack = await StartAsync();
        var injected = false;
        _ = stack.Ctx.On(AgentEventNames.Request, args =>
        {
            if (!injected)
            {
                injected = true;
                stack.Agent.Followup(Message("injected mid-request"));
            }

            var next = Assert.IsType<Func<object?>>(args[^1]);
            return next();
        });

        await WakeAsync(stack, "first");
        var firstMessages = stack.Requests[0].Messages
            .SelectMany(message => message.Content.OfType<TextBlock>())
            .Select(block => block.Text)
            .ToList();
        Assert.DoesNotContain("injected mid-request", firstMessages);

        await WakeAsync(stack, "second");
        var secondMessages = stack.Requests[1].Messages
            .SelectMany(message => message.Content.OfType<TextBlock>())
            .Select(block => block.Text)
            .ToList();
        Assert.Contains("injected mid-request", secondMessages);
    }

    [Fact]
    public async Task LogsAdditionsBoundToTheNewHeaderAndRemovalsWithoutOne()
    {
        var stack = await StartAsync(withTools: true);
        var search = Register(stack, "search");
        await WakeAsync(stack, "first");
        Assert.Empty(Developers(stack.Session));

        Register(stack, "fetch");
        await WakeAsync(stack, "second");

        var headers = Headers(stack.Session);
        var addition = Assert.Single(Developers(stack.Session));

        // 新增：挂在**新头**的序号上（它说的是"新头里的哪一条"）。
        Assert.Equal(SurfaceOp.Append, addition.SurfaceOp);
        Assert.Equal(2, addition.Turn);
        Assert.Equal(1, addition.Step);
        Assert.Equal(headers[1].Seq, addition.HeaderSeq);
        Assert.Equal(MessageRoles.Developer, addition.Message.Role);
        Assert.Equal(
            [new ToolAdditionBlock("fetch")],
            addition.Message.Content);

        search();
        await WakeAsync(stack, "third");

        // 移除：**不挂**头序号（它说的是"旧头里少的那一条"）。
        var removal = Developers(stack.Session)[1];
        Assert.Null(removal.HeaderSeq);
        Assert.Equal([new ToolRemovalBlock("search")], removal.Message.Content);

        // 什么都没变的那一趟不再记第二条。
        await WakeAsync(stack, "fourth");
        Assert.Equal(2, Developers(stack.Session).Count);

        // 工具历史：每条请求都带着**当时**的更新条数，最后一条与日志里的一致。
        Assert.Equal(
            [0, 1, 2, 2],
            stack.Requests.Select(request => request.ToolHistory!.Updates.Count).ToList());
        Assert.Equal(
            [["search"], ["fetch", "search"], ["fetch"], ["fetch"]],
            stack.Requests.Select(ToolNames).ToList());
        Assert.Equal(
            stack.Session.ToolHistory().Updates.Count,
            stack.Requests[^1].ToolHistory!.Updates.Count);
    }

    [Fact]
    public async Task TheToolHistoryUpdateIdentitiesComeFromTheLoggedDeveloperMessages()
    {
        // ⚠️ **上游同一处还判了 `developerContent(request) == []`，那一条不在这里。**
        // 它判的是"适配器收到的那一份"——`projectToolUpdates` 在没有更新模式的路上
        // 把开发者消息摘掉、把 `deferLoading` 剥掉。那一步发生在 **dispatch**（`Dsh.Llm`），
        // 已经在 `ContentProjectionTests` 里判过；本片只判到"派生请求"这一层，
        // 于是这里改判**工具历史里的更新身份**：每一条更新引用的是日志里那条
        // 开发者消息的身份（第 17 行那段文档说的 "ordered update identities"）。
        var stack = await StartAsync(withTools: true);
        Register(stack, "search");
        await WakeAsync(stack, "first");
        Register(stack, "fetch");
        await WakeAsync(stack, "second");
        var search = Register(stack, "extra");
        await WakeAsync(stack, "third");
        search();

        var developers = Developers(stack.Session);
        Assert.Equal(2, developers.Count);

        var history = stack.Requests[^1].ToolHistory;
        Assert.NotNull(history);
        Assert.Equal(developers.Count, history.Updates.Count);
        for (var index = 0; index < developers.Count; index++)
        {
            Assert.Equal(developers[index].Message.Id, history.Updates[index].MessageId);
        }

        // 更新记录带的是**新增**（移除不产生定义，它只让名字从活动表里消失）。
        Assert.Equal(
            ["fetch"],
            history.Updates[0].Additions.Select(schema => schema.Name).ToList());
    }

    /// <summary>
    /// 上游 <c>:773</c>：往已冻结的请求内容里塞一条消息会**响亮地**抛进这一步，
    /// 而不是被静默吞掉；模型一次都没被调用、回合以 <c>error</c> 收口、日志里没有助手结算。
    /// </summary>
    /// <remarks>
    /// <b>形状差（<c>C075</c>）：</b>上游 <c>options.messages.push(...)</c> 靠
    /// <c>deepFreeze</c> 抛 <c>TypeError</c>（文案匹配 <c>not extensible|frozen|read only|readonly</c>）。
    /// 本仓 <c>GenerateOptions</c> 是 <c>init</c>-only 记录、<c>Session.DeriveMessages()</c>
    /// 交回固定长度数组 ⇒ 就地 <c>Add</c> 抛的是 <c>NotSupportedException</c>。
    /// 按「改钉等价后果、不新增差异号」：不抄上游的正则，改钉「抛了、零请求、
    /// <c>ErrorTurnEnd</c> 且错误文案非空／码是 <c>UNKNOWN</c>」。
    /// <b>裸夹具正对照</b>单独起一个不挂监听器的 stack，钉同一趟是 <c>CompletedTurnEnd</c>
    /// ＋一条请求，免得「监听器根本没被调用」也全绿。
    /// </remarks>
    [Fact]
    public async Task AMutationOfTheFrozenRequestContentFailsLoudlyIntoTheStep()
    {
        var stack = await StartAsync();
        var attempted = 0;
        var seenCounts = new List<int>();

        _ = stack.Ctx.On(LlmRuntime.StreamEvent, args =>
        {
            var options = Assert.IsType<GenerateOptions>(args[0]);
            seenCounts.Add(options.Messages.Count);
            Interlocked.Increment(ref attempted);

            // 上游那句 push 在本仓的等价动作：固定长度数组不许就地追加。
            // 如果哪天生产把它换成可变 List，这一行不再抛、下面的 next() 会被调用，
            // 于是「零请求 + ErrorTurnEnd」一起翻红 ⇒ 判据有牙齿。
            ((IList<Message>)(object)options.Messages).Add(Message("sneaky"));
            return ((Func<object?>)args[^1]!)();
        });

        await WakeAsync(stack);

        Assert.Equal(1, Volatile.Read(ref attempted));
        Assert.Single(seenCounts);
        Assert.Empty(stack.Requests);

        var ending = Assert.IsType<ErrorTurnEnd>(Assert.Single(Endings(stack.Session)).Reason);
        Assert.False(string.IsNullOrWhiteSpace(ending.Error.Message));
        Assert.Equal(LlmErrorCodes.Unknown, ending.Error.Code);

        // 补格（上游没断过的那一半）：没有助手结算、回合真的收敛。
        Assert.Empty(stack.Session.SnapshotEvents().OfType<AssistantMessageEvent>());
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
        Assert.Single(stack.Session.SnapshotEvents().OfType<TurnStartEvent>());
        Assert.Single(stack.Session.SnapshotEvents().OfType<TurnEndEvent>());

        // 正对照：不挂这个监听器时，同一趟是正常完成而不是错误收口。
        var clean = await StartAsync();
        await WakeAsync(clean);
        Assert.Single(clean.Requests);
        Assert.IsType<CompletedTurnEnd>(Assert.Single(Endings(clean.Session)).Reason);
    }

    /// <summary>
    /// 上游 <c>:797</c>：用第一代的完整日志做 seed 起第二个实例，锚在 <c>resume</c>
    /// 快照上并保持缓存对齐 —— 只落两条头、第二条理由是 <c>resume</c>、
    /// 首条消息逐字相同、系统节点不重造、第二趟请求是第一趟的真前缀延伸。
    /// </summary>
    /// <remarks>
    /// <b>判重：</b>既有 <c>AResumedInstanceLogsAResumeReasonAndInheritsTheSameModelEffort</c>
    /// 只判了「理由 resume」与「强度继承」两格；本片钉上游另外四格：
    /// <c>toHaveLength(2)</c>、<c>messages[0]</c> 逐字、<c>system/message</c> 恰好一条、
    /// <c>expectPrefixExtension</c>。
    /// <b>形状差：</b><c>Message</c> 是 record，但 <c>Content</c> 是容器字段、
    /// 记录相等按引用比 ⇒ 两个不同会话派生出来的消息不能直接 <c>Assert.Equal</c>；
    /// 改钉 <see cref="RequestShape"/> 把消息逐字段压成文本序列再比（§275 同款等价物）。
    /// seed 真被第二代读过用「<c>Seq</c>／<c>Type</c> 前缀逐位相等」正对照钉住。
    /// </remarks>
    [Fact]
    public async Task AFreshInstanceOverASeedLogStaysByteAlignedWithItsPredecessor()
    {
        var first = await StartAsync(sessionId: "gen1");
        await WakeAsync(first, "first");
        var seed = first.Session.SnapshotEvents().ToList();
        Assert.True(seed.Count > 0);

        var second = await StartAsync(sessionId: "gen2", seed: seed);
        await WakeAsync(second, "second");

        var headers = Headers(second.Session);
        Assert.Equal(2, headers.Count);
        Assert.Equal(RequestHeaderReason.Initial, headers[0].Reason);
        Assert.Equal(RequestHeaderReason.Resume, headers[1].Reason);

        var firstShape = RequestShape(first.Requests[0]);
        var secondShape = RequestShape(second.Requests[0]);

        // 上游 `adapter2.requests[0].messages[0]` 与 `adapter.requests[0].messages[0]` 的 toEqual。
        Assert.Equal(MessageShape(first.Requests[0].Messages[0]), MessageShape(second.Requests[0].Messages[0]));

        // 上游 `expectPrefixExtension`：第二趟请求是**真**前缀延伸，不是另起一份。
        Assert.True(secondShape.Count > firstShape.Count);
        Assert.Equal(firstShape, secondShape.Take(firstShape.Count).ToList());

        // 上游 `filter(system/message)).toHaveLength(1)`：系统节点没被重造。
        Assert.Single(second.Session.SnapshotEvents().OfType<SystemMessageEvent>());

        // 正对照：seed 真的进了第二代的日志，不是「空 seed 恰好也绿」。
        var secondLog = second.Session.SnapshotEvents().ToList();
        Assert.True(secondLog.Count > seed.Count);
        Assert.Equal(
            seed.Select(entry => entry.Seq.Value).ToList(),
            secondLog.Take(seed.Count).Select(entry => entry.Seq.Value).ToList());
        Assert.Equal(
            seed.Select(entry => entry.Type).ToList(),
            secondLog.Take(seed.Count).Select(entry => entry.Type).ToList());
        Assert.Single(second.Requests);
    }

    /// <summary>
    /// 上游 <c>:826</c>：委派监听器拿 <c>next()</c> 交回的 seed 就地改写不了它，
    /// 会话自己的 header 折叠保持 log-true —— 两回合只落一条 <c>initial</c> 头、
    /// 两趟请求都不带 <c>temperature</c>。
    /// </summary>
    /// <remarks>
    /// <b>形状差（<c>C075</c>）：</b>上游 <c>Object.isFrozen(config)</c> 与
    /// 「<c>config.temperature = 0.9</c> 抛 <c>TypeError</c>」在本仓编译期就不可能
    /// （<c>LlmCallConfig</c> 全 <c>init</c>-only）⇒ 结构恒真，不能拿来当判据。
    /// 改钉等价后果的三格有牙齿的观察面：① 瀑布 <c>next()</c> 交回的 seed 与
    /// 日志头的 <c>Config</c> 逐字段相等；② 两回合只有一条 <c>initial</c> 头；
    /// ③ 两趟请求的采样温度都缺省。
    /// <b>正对照</b>另起一个 stack，让 <c>RewriteRequest</c> **返回**带 0.9 的副本，
    /// 证明「瀑布确实能改请求，只是不能就地改」—— 否则三条断言会绿得有理。
    /// </remarks>
    [Fact]
    public async Task ADelegatingListenerCannotMutateTheSeedSoTheFoldStaysLogTrue()
    {
        var stack = await StartAsync();
        var observed = new List<LlmCallConfig>();
        var delegated = 0;

        _ = stack.Ctx.On(AgentEventNames.Request, DelegatingAsync);

        await WakeAsync(stack, "first");
        await WakeAsync(stack, "second");

        Assert.Equal(2, Volatile.Read(ref delegated));
        Assert.Equal(2, observed.Count);

        var header = Assert.Single(Headers(stack.Session)).Header;
        Assert.Equal(RequestHeaderReason.Initial, Assert.Single(Headers(stack.Session)).Reason);
        foreach (var seed in observed)
        {
            Assert.Equal(header.Config, seed);
        }

        Assert.Equal(2, stack.Requests.Count);
        Assert.Null(stack.Requests[0].Temperature);
        Assert.Null(stack.Requests[1].Temperature);

        // 正对照：同一个瀑布**返回**改写副本时，请求真的带上 0.9。
        var changed = await StartAsync();
        RewriteRequest(changed.Ctx, (_, config) => config with { Temperature = 0.9 });
        await WakeAsync(changed);
        Assert.Equal(0.9d, Assert.Single(changed.Requests).Temperature ?? -1);

        async Task<object?> DelegatingAsync(object?[] args)
        {
            _ = Assert.IsType<AgentRequestPayload>(args[0]);
            var next = Assert.IsType<Func<object?>>(args[^1]);
            var seed = await AgentEvents.SettleAsync<LlmCallConfig>(next()).ConfigureAwait(false);
            observed.Add(seed);

            // 上游那次「就地赋值 0.9」在本仓只能写成造副本；不返回它，
            // 于是请求与日志都不许出现 0.9。
            _ = seed with { Temperature = 0.9 };
            Interlocked.Increment(ref delegated);
            return seed;
        }
    }

    /// <summary>
    /// 上游 <c>request-freeze.spec.ts:46</c>：已经派发出去的请求是那一趟的定长快照，
    /// 会话继续增长、甚至调用方事后改动自己那份列表都不许倒灌进旧请求；
    /// 下一趟请求是新的数组，但前缀仍是同一批消息实例。
    /// </summary>
    /// <remarks>
    /// <b>形状差（<c>C075</c>）：</b>上游靠 <c>deepFreeze</c> 与
    /// <c>Object.isFrozen(userEvent)</c> 判「只有消息被冻结、事件包装器仍是活的」；
    /// 本仓 <c>GenerateOptions</c> 是 <c>init</c>-only 记录、
    /// <c>Session.DeriveMessages()</c> 交回固定长度数组 ⇒ 冻结是结构恒真，
    /// 按「改钉等价后果、不新增差异号」改钉逐字不变／逐趟独立／身份采纳／定长四格。
    /// <b>裸夹具正对照</b>：第二趟真的把新消息带进请求，否则「旧请求没变」绿得有理。
    /// </remarks>
    [Fact]
    public async Task ADispatchedRequestStaysAFrozenSnapshotWhileTheSessionGrows()
    {
        var stack = await StartAsync();
        await WakeAsync(stack, "first");
        var first = Assert.Single(stack.Requests);
        var held = RequestShape(first);
        Assert.True(held.Count > 0);

        // 上游 :95／:96 —— 请求里那批派生消息就是会话表面派生出来的同一批实例。
        var derived = stack.Session.DeriveMessages();
        Assert.NotEmpty(derived);
        Assert.Same(derived[0], first.Messages[0]);
        Assert.Equal(MessageShape(derived[0]), MessageShape(first.Messages[0]));

        await WakeAsync(stack, "second");
        Assert.Equal(2, stack.Requests.Count);
        var second = stack.Requests[1];

        // 上游 :106／:107／:108 —— 每趟请求是新的定长快照，但前缀消息仍是同一个实例。
        Assert.NotSame(first.Messages, second.Messages);
        Assert.Same(first.Messages[0], second.Messages[0]);
        Assert.True(second.Messages.Count > first.Messages.Count);

        // 上游 :103／:121 —— 旧请求在会话继续增长之后逐字不变。
        Assert.Equal(held, RequestShape(first));
        Assert.Equal(MessageShape(first.Messages[0]), MessageShape(second.Messages[0]));

        // 正对照：这一趟真的把新消息带进请求了，不是「什么都没发生」。
        Assert.Contains("text:second", RequestShape(second));
        Assert.DoesNotContain("text:second", held);

        // 补格：请求的消息容器是定长的，就地追加会抛（C075 的等价后果）。
        Assert.Throws<NotSupportedException>(
            () => ((IList<Message>)(object)first.Messages).Add(Message("sneaky")));
        Assert.Equal(2, Endings(stack.Session).Count);
        Assert.All(Endings(stack.Session), entry => Assert.IsType<CompletedTurnEnd>(entry.Reason));
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>
    /// 上游 <c>request-freeze.spec.ts:162</c>：每趟请求带自己那一份本地
    /// <c>tools</c>／<c>stop</c>，日志里只落一条 <c>request/header</c>，
    /// 而且**日志头与调用方那一份容器脱钩** —— 调用方事后改自己的列表不许倒灌进日志。
    /// </summary>
    /// <remarks>
    /// <b>形状差（<c>C075</c>）：</b>上游 <c>request.stop!.push('mutate')</c> 抛
    /// <c>TypeError</c>，以及 <c>requestHeader()!.tools !== requests[0]!.tools</c>
    /// 在本仓都不成立（<c>Stop</c> 是 <c>IReadOnlyList</c>、请求与折叠头共享同一份）。
    /// 改钉真正有牙齿的等价后果：<c>SessionEventSnapshot.CopyHeader</c> 在 append 时
    /// 把 <c>Config.Stop</c>／<c>Tools</c> 换成新容器，于是改调用方那一份红不了日志。
    /// </remarks>
    [Fact]
    public async Task EachTurnGetsItsOwnLocalHeaderWhileTheLogHeaderIsDetached()
    {
        var stack = await StartAsync(withTools: true);
        _ = Register(stack, "nested");
        var localStops = new List<List<string>>();
        RewriteRequest(stack.Ctx, (_, config) =>
        {
            var stop = new List<string> { "stop" };
            localStops.Add(stop);
            return config with { Stop = stop };
        });

        await WakeAsync(stack, "first");
        await WakeAsync(stack, "second");

        Assert.Equal(2, stack.Requests.Count);
        Assert.Equal(2, localStops.Count);
        Assert.NotSame(localStops[0], localStops[1]);
        Assert.Equal(new[] { "stop" }, stack.Requests[0].Stop!.ToArray());
        Assert.Equal(new[] { "stop" }, stack.Requests[1].Stop!.ToArray());

        var header = Assert.Single(Headers(stack.Session));
        Assert.Equal(RequestHeaderReason.Initial, header.Reason);
        var loggedStop = header.Header.Config.Stop!;
        Assert.Equal(new[] { "stop" }, loggedStop.ToArray());
        Assert.NotNull(header.Header.Tools);
        Assert.Equal(
            ToolNames(stack.Requests[0]),
            header.Header.Tools!.Select(schema => schema.Name).ToList());
        Assert.Equal(ToolNames(stack.Requests[0]), ToolNames(stack.Requests[1]));

        // 上游 :202／:203 的等价后果：日志头不是调用方那一份。
        Assert.NotSame(localStops[0], loggedStop);

        // 有牙齿：改调用方那一份，日志头不许跟着变（否则 Capture 没脱钩）。
        localStops[0].Add("mutate");
        Assert.Equal(new[] { "stop" }, loggedStop.ToArray());
        Assert.Equal(new[] { "stop" }, header.Header.Config.Stop!.ToArray());
        Assert.Equal(2, Endings(stack.Session).Count);
    }

    /// <summary>
    /// 上游 <c>request-freeze.spec.ts:206</c>：请求在派发时被冻结，但
    /// <c>signal</c> 仍是**活的** —— 派发那一刻未取消，之后 <c>cancel</c>
    /// 能被同一个信号观察到，并且回合以 <c>aborted</c> 收口。
    /// </summary>
    /// <remarks>
    /// <b>形状差（<c>C075</c>）：</b><c>Object.isFrozen(request) === true</c> 与
    /// <c>Object.isFrozen(request.signal) === false</c> 在本仓都是结构恒真／恒假，
    /// 改钉「<c>CanBeCanceled</c> ＋ 派发后 <c>IsCancellationRequested</c> 由假变真」
    /// 这一对有时间顺序的观察面。<b>位置</b>由一个挂在适配器里的 TCS 闸门钉住：
    /// 断言发生在真的交给适配器之后、回合收敛之前。
    /// </remarks>
    [Fact]
    public async Task ADispatchedRequestKeepsItsSignalLiveAndObservesCancellationAfterDispatch()
    {
        var entered = new TaskCompletionSource<GenerateOptions>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var stack = await StartAsync(adapters: [("mock", new HangingAdapter(entered))]);

        stack.Agent.Followup(Message("go"));
        var request = await WaitBoundedAsync(entered.Task);
        var idle = stack.Agent.WhenIdleAsync();

        Assert.True(request.Signal.CanBeCanceled);
        Assert.False(request.Signal.IsCancellationRequested);
        Assert.False(idle.IsCompleted, "派发之后适配器还挂着，活动不该已经收敛");

        stack.Agent.Cancel(new UserAgentCancel());
        Assert.True(request.Signal.IsCancellationRequested);

        await WaitBoundedAsync(idle);
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
        Assert.Equal(
            new AbortedTurnEnd(new UserAgentCancel()),
            Assert.Single(Endings(stack.Session)).Reason);

        // 正对照：不取消时同一条链上信号一直是活的、回合正常完成。
        var clean = await StartAsync();
        await WakeAsync(clean);
        Assert.False(Assert.Single(clean.Requests).Signal.IsCancellationRequested);
        Assert.IsType<CompletedTurnEnd>(Assert.Single(Endings(clean.Session)).Reason);
    }

    /// <summary>挂住首趟请求、只把「已经派发」这一刻交给判据的适配器。</summary>
    private sealed class HangingAdapter(TaskCompletionSource<GenerateOptions> entered) : LlmAdapter
    {
        public override async IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options)
        {
            entered.TrySetResult(options);
            await Task.Delay(Timeout.InfiniteTimeSpan, options.Signal).ConfigureAwait(false);
            yield return new TextDeltaChunk(0, "never");
        }
    }

    /// <summary>有界等待：超时就红，别把「挂住」当成「慢」（§276／§286 同款）。</summary>
    private static async Task WaitBoundedAsync(Task pending)
    {
        var winner = await Task.WhenAny(pending, Task.Delay(TimeSpan.FromSeconds(5)))
            .ConfigureAwait(false);
        Assert.Same(pending, winner);
        await pending.ConfigureAwait(false);
    }

    /// <summary>有界等待并取值。</summary>
    private static async Task<T> WaitBoundedAsync<T>(Task<T> pending)
    {
        var winner = await Task.WhenAny(pending, Task.Delay(TimeSpan.FromSeconds(5)))
            .ConfigureAwait(false);
        Assert.Same(pending, winner);
        return await pending.ConfigureAwait(false);
    }

    /// <summary>把一条消息逐字段压成文本序列（record 的容器字段不能按引用比）。</summary>
    private static List<string> MessageShape(IRequestMessage message)
    {
        var record = Assert.IsAssignableFrom<Message>(message);
        return
        [
            record.Role,
            .. record.Content.Select(static block =>
                block is TextBlock text ? "text:" + text.Text : block.GetType().Name),
        ];
    }

    /// <summary>把一整趟请求的消息逐字段压成扁平文本序列。</summary>
    private static List<string> RequestShape(GenerateOptions request) =>
        request.Messages.SelectMany(MessageShape).ToList();

    /// <summary>注册一个"回显"工具，返回撤销句柄。</summary>
    /// <param name="stack">那一套。</param>
    /// <param name="name">工具名。</param>
    /// <returns>撤销这个注册。</returns>
    private static Action Register(Stack stack, string name)
    {
        var tools = Assert.IsType<ToolRuntime>(stack.Tools);
        return tools.Register(
            DefineTool.Create(new DefineToolOptions
            {
                Name = name,
                Description = $"{name} tool",
                Parameters = new Dictionary<string, object?>(StringComparer.Ordinal),
                Output = new ToolOutputSpec(
                    new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" },
                    (_, _) => [new TextBlock("done")]),
                Execute = (_, _) => Task.FromResult<object?>(null),
            }),
            stack.Ctx);
    }

    /// <summary>这条请求声明了哪些工具（按声明顺序）。</summary>
    /// <param name="request">发出去的那份请求。</param>
    /// <returns>工具名。</returns>
    private static List<string> ToolNames(GenerateOptions request) =>
        (request.Tools ?? []).Select(schema => schema.Name).ToList();

    /// <summary>一条只会说一句话的适配器（默认那条路由用）。</summary>
    /// <remarks>
    /// <b>它必须吐一个真 chunk，不能是空流。</b> 空流在这条链上意味着"模型什么都没说"，
    /// 而那与本片要判的东西（请求怎么建、发到哪）无关——一条空消息会先被
    /// <c>assistant/message</c> 的校验拒掉，于是观察面变成"结算失败"而不是"请求长什么样"。
    /// </remarks>
    private class TextAdapter : LlmAdapter
    {
        /// <inheritdoc />
        public override async IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options)
        {
            yield return new TextDeltaChunk(0, "ok");
            yield return new FinishChunk(StopFinish.Instance);
            await Task.CompletedTask.ConfigureAwait(false);
        }
    }

    /// <summary>把每次真的交给适配器的请求记下来，其余全部原样交给内层。</summary>
    /// <remarks>
    /// <b>记录点在"派发"那一刻，不在"建好"那一刻。</b> 上游判据读的是
    /// <c>mockAdapter.requests</c>；本仓照抄那个位置，于是"请求建好了却没发出去"
    /// （例如被前步否决、或者被中间件短路）不会被记成"发过了"。
    /// <c>PrepareCallAsync</c> 也要包：绑定过的那一代走的正是它交回来的流。
    /// </remarks>
    private sealed class RecordingAdapter(LlmAdapter inner, List<GenerateOptions> requests) : LlmAdapter
    {
        /// <inheritdoc />
        public override LlmProviderInfo ProviderInfo(string provider) => inner.ProviderInfo(provider);

        /// <inheritdoc />
        public override ResolvedRetryPolicy? ProviderRetryPolicy(string provider) =>
            inner.ProviderRetryPolicy(provider);

        /// <inheritdoc />
        public override Task<IReadOnlyList<LlmModelInfo>> ListModelsAsync(string provider) =>
            inner.ListModelsAsync(provider);

        /// <inheritdoc />
        public override Task<LlmResolvedModelInfo> ResolveModelAsync(
            string provider,
            string model,
            CancellationToken signal = default) =>
            inner.ResolveModelAsync(provider, model, signal);

        /// <inheritdoc />
        public override async Task<PreparedAdapterCall> PrepareCallAsync(
            string provider,
            string model,
            CancellationToken signal = default)
        {
            var prepared = await inner.PrepareCallAsync(provider, model, signal).ConfigureAwait(false);
            return new PreparedAdapterCall(
                prepared.Model,
                options => Record(prepared.StreamAsync(options), options));
        }

        /// <inheritdoc />
        public override IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options) =>
            Record(inner.StreamAsync(options), options);

        private async IAsyncEnumerable<StreamChunk> Record(
            IAsyncEnumerable<StreamChunk> stream,
            GenerateOptions options)
        {
            requests.Add(options);
            await foreach (var chunk in stream.ConfigureAwait(false))
            {
                yield return chunk;
            }
        }
    }

    /// <summary>一条宣称自己有多少容量的适配器（按模型查表）。</summary>
    /// <remarks>
    /// <b>容量是**按模型**的，不是按适配器的。</b> 上游那个 <c>capacityAdapter({small: 64_000,
    /// large: 256_000})</c> 就是这个形状：同一条路由的两个模型容量不同，
    /// 于是"路由变了要不要重量一次"这件事才有意义。写成"整个适配器一个数"
    /// 会让那条判据恒绿（怎么做都"变了"）。
    /// </remarks>
    private sealed class CapacityAdapter : TextAdapter
    {
        private readonly IReadOnlyDictionary<string, int> _windows;
        private readonly int? _defaultMaxTokens;
        private readonly LlmModelReasoningInfo? _reasoning;

        /// <summary>构造一个适配器。</summary>
        /// <param name="windows">模型 id 到上下文窗口。</param>
        /// <param name="defaultMaxTokens">它自己物化的输出上限。</param>
        /// <param name="reasoning">它声明的推理强度。</param>
        public CapacityAdapter(
            IReadOnlyDictionary<string, int> windows,
            int? defaultMaxTokens = null,
            LlmModelReasoningInfo? reasoning = null)
        {
            _windows = windows;
            _defaultMaxTokens = defaultMaxTokens;
            _reasoning = reasoning;
        }

        /// <inheritdoc />
        public override Task<LlmResolvedModelInfo> ResolveModelAsync(
            string provider,
            string model,
            CancellationToken signal = default) =>
            Task.FromResult(new LlmResolvedModelInfo
            {
                Provider = provider,
                Id = model,
                Name = model,
                Context = _windows.TryGetValue(model, out var window) ? new LlmModelContext(window) : null,
                DefaultMaxTokens = _defaultMaxTokens,
                Reasoning = _reasoning,
            });

        // 流由 TextAdapter 提供：这一片判的是「请求怎么建」，不是「模型回了什么」。
    }

    /// <summary>
    /// 上游 <c>request-reconstruction.spec.ts:856</c> THEOREM 的一趟样本：
    /// 那一趟派发的请求、它自己的 <c>step/start</c>、结算之前的日志前缀、
    /// 结算的序号、以及这一趟的用户原话。
    /// </summary>
    private sealed record TheoremCase(
        GenerateOptions Request,
        StepStartEvent StepStart,
        IReadOnlyList<SessionEvent> Prefix,
        long SettlementSeq,
        string LastUserText);

    /// <summary>
    /// 上游 THEOREM 的夹具：三个回合各派发一趟请求，第二回合起
    /// <c>agent/request</c> 瀑布把调用配置改成
    /// <c>temperature: 0.5 / maxTokens: 99 / stop: ['&lt;END&gt;']</c>。
    /// </summary>
    /// <remarks>
    /// <b>为什么不用工具调用来凑三趟：</b>上游第一回合用工具调用产生两步，
    /// 本仓一个回合一步的默认适配器给不出「同回合两步」而不引入第二套假适配器；
    /// 定理本身只要求「三趟请求 × 三个 <c>step/start</c> × 三段可独立重建的日志前缀」，
    /// 三个回合各一步同样满足，且每趟前缀都严格增长 ⇒ 不是同一份 seed 重建三遍。
    /// </remarks>
    private static async Task<(Stack Stack, List<TheoremCase> Cases, List<SessionEvent> Log)> TheoremAsync()
    {
        var stack = await StartAsync();
        var texts = new[] { "go", "again", "third" };
        await WakeAsync(stack, texts[0]);

        RewriteRequest(stack.Ctx, (turn, config) => turn >= 2
            ? config with { Temperature = 0.5, MaxTokens = 99, Stop = new[] { "<END>" } }
            : null);

        await WakeAsync(stack, texts[1]);
        await WakeAsync(stack, texts[2]);

        var log = stack.Session.SnapshotEvents().ToList();
        var stepStarts = log.OfType<StepStartEvent>().ToList();
        Assert.Equal(3, stack.Requests.Count);
        Assert.Equal(3, stepStarts.Count);

        var cases = new List<TheoremCase>();
        for (var index = 0; index < stack.Requests.Count; index++)
        {
            var stepStart = stepStarts[index];
            var settlement = log.FirstOrDefault(entry =>
                (entry is AssistantMessageEvent message
                    && message.Turn == stepStart.Turn
                    && message.Step == stepStart.Step)
                || (entry is AssistantAttemptEvent attempt
                    && attempt.Turn == stepStart.Turn
                    && attempt.Step == stepStart.Step));
            Assert.NotNull(settlement);
            var seq = settlement!.Seq.Value;

            // 上游 `events.slice(0, settlement.seq)`：结算之前的那一段日志，
            // 恰好是这一趟请求在 step/start 那个边界上派生时看得见的全部事件。
            var prefix = log.TakeWhile(entry => entry.Seq.Value < seq).ToList();
            Assert.NotEmpty(prefix);
            cases.Add(new TheoremCase(stack.Requests[index], stepStart, prefix, seq, texts[index]));
        }

        return (stack, cases, log);
    }

    /// <summary>把一份派生历史逐字段压成文本序列（与 <see cref="RequestShape"/> 同一口径）。</summary>
    private static List<string> DerivedShape(Session session) =>
        session.DeriveMessages().SelectMany(MessageShape).ToList();

    /// <summary>
    /// 上游 <c>:856</c> THEOREM 的 messages 半边：每一趟请求都能从它自己
    /// 结算之前的日志前缀、用一个全新的 <c>Session</c> 逐字重建出来。
    /// </summary>
    /// <remarks>
    /// <b>形状差：</b>上游 <c>structuredClone(events.slice(0, settlement.seq))</c>
    /// ⇒ 本仓 <c>Session.Create(id, seed)</c> 的构造期 <c>Capture</c> 脱钩；
    /// 上游 <c>toEqual</c> 深比较 ⇒ <see cref="RequestShape"/> 逐字段压到内容块一级
    /// （<c>Message</c> 是 record，容器字段按引用比，不能直接 <c>Assert.Equal</c>）。
    /// </remarks>
    [Fact]
    public async Task EveryRequestMessagesRebuildByteEqualFromItsOwnLogPrefix()
    {
        var (_, cases, _) = await TheoremAsync();

        Assert.Equal(3, cases.Count);
        var lengths = new List<int>();
        foreach (var entry in cases)
        {
            var rebuilt = await StartAsync(seed: entry.Prefix, sessionId: "rebuild");
            var expected = RequestShape(entry.Request);
            Assert.NotEmpty(expected);
            Assert.Equal(expected, DerivedShape(rebuilt.Session));
            lengths.Add(entry.Prefix.Count);

            // 正对照：这一趟自己的用户输入真的在派生历史里，
            // 否则「两份空序列相等」会绿得有理。
            Assert.Contains("text:" + entry.LastUserText, expected);
        }

        // 位置判据：三段前缀逐趟增长，不是同一份 seed 被重建三遍。
        Assert.True(lengths[0] < lengths[1]);
        Assert.True(lengths[1] < lengths[2]);
    }

    /// <summary>
    /// 上游 <c>:856</c> THEOREM 的 header 半边：每一趟请求的调用配置与工具声明，
    /// 都逐字等于 <c>foldRequestHeader(日志前缀)</c> 交回的那一份头；
    /// 系统提示词不占请求的 <c>system</c> 槽位。
    /// </summary>
    /// <remarks>
    /// <b>正对照：</b>瀑布改写真的把第二、三趟的头改了（温度 0.5、上限 99、
    /// 停止串 <c>&lt;END&gt;</c>），否则「每趟都等于同一个缺省头」绿得有理。
    /// </remarks>
    [Fact]
    public async Task EveryRequestHeaderRebuildsByteEqualFromItsOwnLogPrefix()
    {
        var (_, cases, _) = await TheoremAsync();

        var temperatures = new List<double?>();
        foreach (var entry in cases)
        {
            var header = Assert.IsType<EpochHeader>(SessionRequestHeader.Fold(entry.Prefix));
            Assert.Equal(header.Config.Provider, entry.Request.Provider);
            Assert.Equal(header.Config.Model, entry.Request.Model);
            Assert.Equal(header.Config.ReasoningEffort, entry.Request.ReasoningEffort);
            Assert.Equal(header.Config.Temperature, entry.Request.Temperature);
            Assert.Equal(header.Config.MaxTokens, entry.Request.MaxTokens);
            Assert.Equal(
                header.Config.Stop?.ToArray() ?? Array.Empty<string>(),
                entry.Request.Stop?.ToArray() ?? Array.Empty<string>());
            Assert.Equal(
                header.Tools is null
                    ? new List<string>()
                    : header.Tools.Select(tool => tool.Name).ToList(),
                ToolNames(entry.Request));

            // 上游 `expect(request.system).toBeUndefined()`。
            Assert.Null(entry.Request.System);
            temperatures.Add(entry.Request.Temperature);
        }

        Assert.Null(temperatures[0]);
        Assert.Equal(0.5d, temperatures[1] ?? -1);
        Assert.Equal(0.5d, temperatures[2] ?? -1);
        Assert.Equal(99, cases[1].Request.MaxTokens ?? -1);
        Assert.Equal(new[] { "<END>" }, cases[1].Request.Stop?.ToArray() ?? Array.Empty<string>());
    }

    /// <summary>
    /// 上游 <c>:856</c> THEOREM 的位置半边：恰好三趟请求、三个 <c>step/start</c>、
    /// 三条助手结算，每趟请求绑在自己那一步的 <c>(turn, step)</c> 上，
    /// 且结算一定在步开始之后。
    /// </summary>
    [Fact]
    public async Task EachOfTheThreeDispatchesIsBoundToItsOwnStepBoundary()
    {
        var (stack, cases, log) = await TheoremAsync();

        Assert.Equal(3, stack.Requests.Count);
        Assert.Equal(3, log.OfType<StepStartEvent>().Count());
        Assert.Equal(3, log.OfType<AssistantMessageEvent>().Count());
        Assert.Equal(3, Endings(stack.Session).Count);
        Assert.All(Endings(stack.Session), ending => Assert.IsType<CompletedTurnEnd>(ending.Reason));

        var turns = new List<long>();
        var settlements = new List<long>();
        foreach (var entry in cases)
        {
            var settlement = Assert.Single(
                log.OfType<AssistantMessageEvent>(),
                message => message.Turn == entry.StepStart.Turn && message.Step == entry.StepStart.Step);
            Assert.True(entry.StepStart.Seq.Value < settlement.Seq.Value);
            Assert.Equal(entry.SettlementSeq, settlement.Seq.Value);
            Assert.Contains("text:" + entry.LastUserText, RequestShape(entry.Request));
            Assert.Equal(stack.Session.Id.Value, entry.Request.SessionId);
            turns.Add(entry.StepStart.Turn);
            settlements.Add(settlement.Seq.Value);
        }

        Assert.Equal(new long[] { 1, 2, 3 }, turns);
        Assert.True(settlements[0] < settlements[1]);
        Assert.True(settlements[1] < settlements[2]);
    }
}
