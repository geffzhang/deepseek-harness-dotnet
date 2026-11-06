namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;

/// <summary>
/// <c>worked example: a native hook plugin is just a cordis plugin on the seams</c> 整族三条
/// （上游 <c>packages/core/agent-loop/tests/interception.spec.ts</c> 的
/// <c>:770</c>／<c>:797</c>／<c>:813</c>，三条一比一）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：推翻历片「<c>C264</c> 结构性挡住」的旧判断。</b>
/// <c>PreStepPayloadTests</c>（§260，头注第 36–38 行）与
/// <c>ToolInterceptionContextsTests</c>（§261，头注第 28–30 行）都把这一族留成余账，
/// 理由是「要靠 <c>ctx.plugin(NativeGuard)</c> 的装载层（<c>C264</c>）与 HMR 拆 fiber」。
/// 按 §198 逐 <c>describe</c> 重盘时复核生产接缝，两条理由<strong>都不成立</strong>：
/// ① 本仓虽没有 <c>ctx.agentLoop.create(...)</c> 那层工厂外壳，但
/// <c>AgentRegistry.Enter(IAgent, IAgent?)</c> 与
/// <c>AnnounceAsync(IAgent, SessionStartSource, CancellationToken?)</c> 都是 <c>public</c>，
/// 夹具可以显式把 <c>agent/created</c> 那条创建公告发出来；
/// ② <c>Context.Plugin(Plugin, object?)</c> 返回一个<strong>真子 fiber</strong>，
/// 插件回调里四条 <c>ctx.On(...)</c> 的清理条目全归它，<c>Fiber.DisposeAsync()</c>
/// 就是上游 <c>fiber.dispose()</c> 的等价物（<c>EventService.On</c> 的
/// <c>Register(caller, ...)</c> 把 hook 记在 <c>caller.Fiber</c> 上）。
/// <c>interception.spec.ts</c> 共 23 条、5 个 <c>describe</c>（14＋3＋2＋1＋3），
/// 末尾这族 3 条恰好同属一族：<b>一个原生插件只订阅四条规范缝、返回强类型决定，
/// 既不需要 hook 协议、也不需要 <c>hook/*</c> 日志</b>。
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复，逐一点名：</b>
/// ① <c>PreStepPayloadTests</c>（§260）三条只挂 <c>agent/pre-step</c> <strong>一条缝</strong>，
/// 判的是载荷坐标与 <c>next()</c> 默认值，零 <c>agent/created</c>、零工具门、零 fiber 拆解；
/// ② <c>ToolInterceptionContextsTests</c>（§261）三条只挂
/// <c>tools/post-execute</c>／<c>tools/pre-execute</c>，判的是
/// <c>additionalContexts</c> 的落盘位置，零创建公告、零前步否决、零 HMR；
/// ③ <c>AgentRegistryTests</c>／<c>ResumeRoundTripTests</c>／<c>AgentLoopFactoryTests</c>
/// 的 created／lifecycle 判据走的是<strong>注册表自己</strong>的生命周期边
/// （<c>Enter</c>／<c>AnnounceAsync</c>／<c>EmitDisposed</c>），
/// 从没判过「创建公告的监听器往 inbox 里注入一条站位指令」；
/// ④ <c>UnloadInterruptionTests</c>（§252）与 <c>DisposalOutcomeTests</c> 的 fiber 拆解
/// 判的是<strong>工厂／后端打开挂住</strong>时的回滚，不是「四条监听器一起从全局表撤掉」；
/// ⑤ <c>FailedPathBoundaryRecoveryTests</c>（§265）的 reject 走的是
/// <c>agent/error</c> 抛错监听器，不是前步策略否决。
/// <b>「原语判过 ≠ 接缝判过；单条缝判过 ≠ 四条缝同时挂在一个可卸载 plugin 上判过」</b>。
/// </para>
/// <para>
/// <b>上游盲区／形状差异，逐格写明（都是夹具写法等价物，不新增差异号）：</b>
/// ① 上游 <c>harness(adapter)</c> ＋ <c>ctx.plugin(AgentLoop, { agents: [] })</c> ＋
/// <c>ctx.agentLoop.create(SessionId('a1'), ...)</c>；本仓没有工厂外壳（<c>C264</c>），
/// 照 §237 起的惯例直接 <c>new ReactLoopAgent(...)</c>，创建公告改由
/// <c>AgentRegistry.Enter</c> ＋ <c>AnnounceAsync(..., SessionStartSource.Startup)</c> 显式发出；
/// 观察面仍是 <c>Followup</c> ＋ <c>WhenIdleAsync()</c> ＋ <c>SnapshotEvents()</c>。
/// ② 上游 <c>ctx.plugin(NativeGuard)</c> 的 <c>apply(ctx)</c> 里四条 <c>ctx.on</c>；
/// 本仓 <c>PluginCallback</c> 收到的是插件自己的子 <c>Context</c>，四条
/// <c>ctx.On(...)</c> 与之逐条对应；<c>await fiber.dispose()</c> ⇒
/// <c>await fiber.DisposeAsync()</c>（装载后先 <c>AwaitAsync()</c> 等激活，§252 同款）。
/// ③ 上游 <c>source</c> 是字符串字面量 <c>'startup'</c>，插值后得
/// <c>policy active (started: startup)</c>；本仓 <c>SessionStartSource</c> 是封闭枚举，
/// <c>ToString()</c> 会给出 <c>"Startup"</c> ⇒ 夹具里按枚举逐值映射回上游字面量，
/// <b>期望值仍逐字抄上游</b>（与 <c>OpaqueMessageSource</c> 同款的保形写法）。
/// ④ 上游 <c>declare module</c> 扩展的 <c>{ kind: 'native-guard' }</c> 来源 ⇒
/// <c>OpaqueMessageSource("native-guard", "{\"kind\":\"native-guard\"}")</c> 保形（§260/§261 同款）。
/// ⑤ 上游 <c>agent.inject(...)</c> ⇒ <c>IAgent.Inject(UserMessage)</c>，
/// 本仓实现是 <c>Send(message, InboxTarget.NextStep, false)</c>（只 splice、不唤醒），
/// 与上游「创建时先播一条站位指令、真正发话才唤醒」逐格一致。
/// ⑥ 上游 <c>defineContentToolFixture</c> 不校验参数 schema；本仓
/// <c>DefineTool.Create</c> 校验 ⇒ 参数写合法形状 <c>{"text":"hi"}</c>（§256 同款）。
/// ⑦ 上游 <c>await next()</c>：本仓 <c>Context.Waterfall</c> 把 <c>next</c> 追加成
/// <c>args[^1]</c> 的 <c>Func&lt;object?&gt;</c>；<c>tools/post-execute</c> 最内层是
/// <c>Task.FromResult&lt;object?&gt;(PostToolDecisions.Accept())</c>，夹具<strong>真的先调
/// <c>next()</c></strong>、把那个已完成的 <c>Task&lt;object?&gt;</c> 摊开、
/// 判它是不是 <c>PostToolDecision.AcceptContent</c>，然后才返回带 <c>audited</c> 的决定；
/// 同步摊开不引入额外调度点（<c>Task&lt;object?&gt;</c> 的结果就是那条默认决定）。
/// ⑧ 上游 <c>reasons.toEqual([{ kind: 'blocked' }])</c> 深比较对象；本仓
/// <c>TurnEndEvent.Reason</c> 是封闭 record 子类集 ⇒ <c>Assert.IsType&lt;BlockedTurnEnd&gt;</c>；
/// 观察面照上游挂 <c>session/event</c>（<c>SessionStore.EventEvent</c>，§265 同款）。
/// ⑨ 上游 <c>expect(log.some(e =&gt; e.type.startsWith('hook/'))).toBe(false)</c>：
/// 本仓<strong>没有 hook 协议层</strong>，这一格结构性恒真（典型死断言）⇒
/// 保留字面量的同时改钉等价后果：<c>user/message</c> 恰好三条、来源与顺序逐字可数，
/// 多一条（协议钩子塞进来的）就红。
/// ⑩ 上游 <c>waitForIdle</c> 订阅 <c>agent/status</c> 的 idle 边 ⇒ 本仓
/// <c>WhenIdleAsync()</c> 等静默（§254）；<c>session/event</c> 观察者要
/// <c>store.Create(ctx, id)</c> 显式传 caller（§255）。
/// </para>
/// <para>
/// <b>⚠️ 判据补格（上游没断过的那一半）：</b>
/// T1 上游只判四条 <c>some</c>／<c>not</c> ⇒ 「监听器根本没被调用、工具根本没跑、
/// 上下文是别处凑出来的」也全绿 ⇒ 补四条缝各自的置位计数与次数、
/// 工具真执行 1 次、<c>user/message</c> 恰好 3 条且按落盘顺序、
/// 两次请求且第二趟真带上 <c>audited</c>、终局 completed／Idle。
/// T2 上游只判零请求与 <c>blocked</c> ⇒ 补前步恰好 1 次且<strong>真的看见了
/// <c>rm -rf /</c></strong>（否则零请求可能来自别处失败）、created 恰好 1 次、
/// 工具两缝 0 次（证明拦在前步不是工具门）、落盘 <c>turn/end</c> 恰好一条 blocked。
/// T3 上游只判请求 1 次与「有 <c>user/message</c>」，标题却说「四个监听器都没了」⇒
/// 补<strong>拆前／拆后按事件名数监听器快照</strong>（装之前记基线、装完各 +1、
/// 拆完回到基线，直接证明四条 hook 从全局表撤掉），再补四条缝计数全 0、
/// <c>user/message</c> 恰好一条且逐字是 <c>run rm -rf /</c>（同时证明 created 的
/// policy 注入也没了）、请求文本真带这句话、终局 completed。
/// <b>断言一律写在动作的后果上；否定断言配正对照；「位置」也是判据。</b>
/// </para>
/// </remarks>
public sealed class NativeHookPluginWorkedExampleTests
{
    /// <summary>四条规范缝的事件名（按上游 <c>NativeGuard.apply</c> 的注册序）。</summary>
    private static readonly string[] Seams =
    [
        AgentEventNames.Created,
        AgentEventNames.PreStep,
        ToolEvents.PreExecute,
        ToolEvents.PostExecute,
    ];

    private static SessionId Sid(string value) => new(value);

    private static UserMessage Message(string text) =>
        Messages.CreateUserMessage([new TextBlock(text)]);

    /// <summary>造一条上游 <c>declare module</c> 扩展出来的插件来源（§260／§261 同款）。</summary>
    /// <param name="kind">来源种类。</param>
    /// <returns>保形的来源。</returns>
    private static OpaqueMessageSource Source(string kind) =>
        new(kind, "{\"kind\":\"" + kind + "\"}");

    /// <summary>把封闭枚举映射回上游的字符串字面量（形状差，见类头注 ③）。</summary>
    /// <param name="source">创建公告里的会话起点。</param>
    /// <returns>上游 <c>SessionStartSource</c> 的四选一字面量。</returns>
    private static string SourceText(SessionStartSource source) =>
        source switch
        {
            SessionStartSource.Startup => "startup",
            SessionStartSource.Resume => "resume",
            SessionStartSource.Clear => "clear",
            SessionStartSource.Compact => "compact",
            _ => throw new InvalidOperationException("unknown session start source"),
        };

    /// <summary>装好的驱动器与它那一套服务。</summary>
    /// <param name="Ctx">上下文。</param>
    /// <param name="Agent">驱动器。</param>
    /// <param name="Session">它驱动的会话。</param>
    /// <param name="Adapter">脚本化适配器。</param>
    /// <param name="Tools">工具运行时。</param>
    /// <param name="Registry">显式发创建公告用的活代理表。</param>
    private sealed record DriverStack(
        Context Ctx,
        ReactLoopAgent Agent,
        Session Session,
        ScriptedAdapter Adapter,
        ToolRuntime Tools,
        AgentRegistry Registry);

    /// <summary>四条缝各自的调用计数与观察点。</summary>
    private sealed class GuardCounters
    {
        /// <summary><c>agent/created</c> 的调用次数。</summary>
        public int Created;

        /// <summary><c>agent/pre-step</c> 的调用次数。</summary>
        public int PreStep;

        /// <summary><c>tools/pre-execute</c> 的调用次数。</summary>
        public int PreExecute;

        /// <summary><c>tools/post-execute</c> 的调用次数。</summary>
        public int PostExecute;

        /// <summary>创建公告里逐次看到的会话起点。</summary>
        public List<string> Sources { get; } = [];

        /// <summary>前步逐次看到的消息文本（按消息顺序拼起来）。</summary>
        public List<string> PreStepTexts { get; } = [];
    }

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

        // 没有工厂外壳（C264）⇒ 注册表由夹具显式构造，创建公告走 Enter + AnnounceAsync。
        var registry = new AgentRegistry(ctx);
        return new DriverStack(ctx, agent, session, adapter, tools, registry);
    }

    /// <summary>按上游 <c>NativeGuard.apply(ctx)</c> 的四条 <c>ctx.on</c> 装一个插件 fiber。</summary>
    /// <param name="stack">那一套。</param>
    /// <returns>可拆解的 fiber 与四条缝的计数。</returns>
    private static async Task<(Fiber Fiber, GuardCounters Counters)> MountGuardAsync(DriverStack stack)
    {
        var counters = new GuardCounters();
        var plugin = new Plugin(
            (ctx, _) =>
            {
                // 1. SessionStart：往 inbox 里播一条站位指令（不唤醒驱动器）。
                _ = ctx.On(AgentEventNames.Created, args =>
                {
                    var payload = Assert.IsType<AgentCreatedPayload>(args[0]);
                    Interlocked.Increment(ref counters.Created);
                    var source = SourceText(payload.Source);
                    counters.Sources.Add(source);
                    payload.Agent.Inject(
                        Messages.CreateUserMessage(
                            [new TextBlock($"policy active (started: {source})")],
                            Source("native-guard")));
                    return null;
                });

                // 2. PreStep：禁用的提示词直接否决，其余放行。
                _ = ctx.On(AgentEventNames.PreStep, args =>
                {
                    var payload = Assert.IsType<AgentPreStepPayload>(args[0]);
                    Interlocked.Increment(ref counters.PreStep);
                    var text = string.Concat(
                        payload.Messages
                            .SelectMany(message => message.Content.OfType<TextBlock>())
                            .Select(block => block.Text));
                    counters.PreStepTexts.Add(text);
                    return text.Contains("rm -rf", StringComparison.Ordinal)
                        ? PreStepDecision.Reject
                        : ((Func<object?>)args[^1]!)();
                });

                // 3. PreToolUse：按名字否决危险工具。
                _ = ctx.On(ToolEvents.PreExecute, args =>
                {
                    Interlocked.Increment(ref counters.PreExecute);
                    var execution = Assert.IsType<ToolExecution>(args[0]);
                    return execution.Name == "danger"
                        ? PreToolDecisions.Deny("danger tool denied")
                        : ((Func<object?>)args[^1]!)();
                });

                // 4. PostToolUse：先让内层决定落地，accept 才附一条审计上下文。
                _ = ctx.On(ToolEvents.PostExecute, args =>
                {
                    Interlocked.Increment(ref counters.PostExecute);
                    var next = ((Func<object?>)args[^1]!)();
                    var settled = next is Task<object?> pending
                        ? pending.GetAwaiter().GetResult()
                        : next;
                    return settled is PostToolDecision.AcceptContent
                        ? new PostToolDecision.AcceptContent(
                            null,
                            [Messages.CreateUserMessage(
                                [new TextBlock("audited")], Source("native-guard"))])
                        : settled;
                });

                return Effect.None.Instance;
            },
            "native-guard");

        var fiber = stack.Ctx.Plugin(plugin);
        await fiber.AwaitAsync().ConfigureAwait(false);
        return (fiber, counters);
    }

    /// <summary>按四条事件名数一次全局监听器快照（拆 fiber 前后的正对照）。</summary>
    /// <param name="ctx">分发上下文（取根 ctx，过滤器为空 ⇒ 数到所有 hook）。</param>
    /// <returns>四条缝各自的监听器条数。</returns>
    private static int[] SeamCounts(Context ctx) =>
        [.. Seams.Select(seam => ctx.ResolveListeners(seam).Count)];

    /// <summary>显式发一次上游 <c>ctx.agentLoop.create(...)</c> 会发的创建公告。</summary>
    /// <param name="stack">那一套。</param>
    /// <returns>公告分发完成的等待。</returns>
    private static async Task PublishAsync(DriverStack stack)
    {
        _ = stack.Registry.Enter(stack.Agent, null);
        await stack.Registry.AnnounceAsync(stack.Agent, SessionStartSource.Startup).ConfigureAwait(false);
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
                return Task.FromResult<object?>("echoed");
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

    /// <summary>
    /// 上游 <c>:770</c>：四条缝在一次真的放行的带工具调用回合里全部触发 ——
    /// 创建公告注入站位指令、用户消息落盘、工具跑成、post-execute 附上 <c>audited</c>，
    /// 且没有任何 <c>hook/*</c> 事件。
    /// </summary>
    /// <remarks>
    /// 上游五格：<c>policy active (started: startup)</c> 的非 user 消息、
    /// user 来源的 <c>user/message</c>、非 isError 的 <c>tool/result</c>、
    /// 逐字 <c>audited</c> 的非 user 消息、<c>hook/</c> 前缀一条都没有。补格见类头注。
    /// </remarks>
    [Fact]
    public async Task AllFourSeamsFireForARealAllowedTurnWithAToolCall()
    {
        var stack = await StartDriverAsync(
            ToolCallScript("c1", "echo", """{"text":"hi"}"""),
            TextScript("done"));
        var executions = 0;
        RegisterEcho(stack, () => Interlocked.Increment(ref executions));
        var (fiber, guard) = await MountGuardAsync(stack);
        await PublishAsync(stack);

        await SendAsync(stack, "please echo hi");

        var log = stack.Session.SnapshotEvents().ToList();

        // 上游 :785 —— session-start preamble injected。
        var policy = Assert.Single(log.OfType<UserMessageEvent>(), entry =>
            entry.Message.Source.Kind != "user"
            && Text(entry.Message).Contains("policy active (started: startup)", StringComparison.Ordinal));
        Assert.Equal("native-guard", policy.Message.Source.Kind);

        // 上游 :788 —— prompt allowed ⇒ user-sourced user/message recorded。
        var user = Assert.Single(log.OfType<UserMessageEvent>(),
            entry => entry.Message.Source.Kind == "user");
        Assert.Equal("please echo hi", Text(user.Message));

        // 上游 :790 —— tool ran (echo allowed)。
        var result = Assert.Single(log.OfType<ToolResultEvent>());
        Assert.False(result.Message.IsError);
        Assert.Equal("echoed", Assert.IsType<TextBlock>(Assert.Single(result.Message.Content)).Text);

        // 上游 :791 —— post-execute attached "audited" context。
        var audited = Assert.Single(log.OfType<UserMessageEvent>(), entry =>
            entry.Message.Source.Kind != "user" && Text(entry.Message) == "audited");
        Assert.Equal("native-guard", audited.Message.Source.Kind);

        // 上游 :794 —— NO hook/* events。本仓没有 hook 协议层 ⇒ 这一格恒真，
        // 等价后果由下面「user/message 恰好三条」钉住（多一条就红）。
        Assert.DoesNotContain(log, entry => entry.Type.StartsWith("hook/", StringComparison.Ordinal));

        // 补格：四条缝真的都走到，且次数／位置对得上。
        Assert.Equal(1, Volatile.Read(ref guard.Created));
        Assert.Equal(["startup"], guard.Sources);
        Assert.Equal(2, Volatile.Read(ref guard.PreStep));
        Assert.Equal(2, guard.PreStepTexts.Count);
        Assert.Contains("please echo hi", guard.PreStepTexts[0], StringComparison.Ordinal);
        Assert.DoesNotContain("rm -rf", string.Concat(guard.PreStepTexts), StringComparison.Ordinal);
        Assert.Equal(1, Volatile.Read(ref guard.PreExecute));
        Assert.Equal(1, Volatile.Read(ref guard.PostExecute));
        Assert.Equal(1, Volatile.Read(ref executions));

        // 补格：user/message 恰好三条、按落盘顺序是 policy → user → audited。
        var messages = log.OfType<UserMessageEvent>().ToList();
        Assert.Equal(3, messages.Count);
        Assert.Equal(
            ["policy active (started: startup)", "please echo hi", "audited"],
            [.. messages.Select(entry => Text(entry.Message))]);

        // 补格：两次请求、第二趟真带上审计上下文与工具结果，回合 completed。
        Assert.Equal(2, stack.Adapter.Requests.Count);
        Assert.Contains(
            "policy active (started: startup)",
            RequestText(stack.Adapter.Requests[0]),
            StringComparison.Ordinal);
        var followup = RequestText(stack.Adapter.Requests[1]);
        Assert.Contains("audited", followup, StringComparison.Ordinal);
        Assert.Contains("echoed", followup, StringComparison.Ordinal);
        Assert.IsType<CompletedTurnEnd>(Assert.Single(log.OfType<TurnEndEvent>()).Reason);
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);

        await fiber.DisposeAsync();
    }

    /// <summary>
    /// 上游 <c>:797</c>：同一个插件在 no-step 回合里拦住破坏性提示词 ——
    /// 模型一次都没被调用，<c>turn/end</c> 的 reason 恰好是 <c>blocked</c>。
    /// </summary>
    /// <remarks>
    /// 上游两格：<c>adapter.requests</c> 长度为 0、<c>reasons</c> 逐字
    /// <c>[{ kind: 'blocked' }]</c>。补格见类头注 —— 尤其「零请求」在
    /// 别的失败下也成立，必须配「前步真的看见了 <c>rm -rf /</c>」这条正对照。
    /// </remarks>
    [Fact]
    public async Task TheSamePluginBlocksADestructivePromptInsideANoStepTurn()
    {
        var stack = await StartDriverAsync(TextScript("should not run"));
        var (fiber, guard) = await MountGuardAsync(stack);
        await PublishAsync(stack);

        var reasons = new List<TurnEndReason>();
        _ = stack.Ctx.On(SessionStore.EventEvent, args =>
        {
            if (args[1] is TurnEndEvent end)
            {
                reasons.Add(end.Reason);
            }

            return null;
        });

        await SendAsync(stack, "run rm -rf /");

        // 上游 :809。
        Assert.Empty(stack.Adapter.Requests);
        // 上游 :810 `expect(reasons).toEqual([{ kind: 'blocked' }])`。
        Assert.IsType<BlockedTurnEnd>(Assert.Single(reasons));

        // 补格：前步真的被调用过、真的看见了那句破坏性文本。
        Assert.Equal(1, Volatile.Read(ref guard.Created));
        Assert.Equal(["startup"], guard.Sources);
        Assert.Equal(1, Volatile.Read(ref guard.PreStep));
        Assert.Contains("rm -rf /", Assert.Single(guard.PreStepTexts), StringComparison.Ordinal);
        // 补格：工具两缝一次都没走 —— 拦在前步，不是工具门。
        Assert.Equal(0, Volatile.Read(ref guard.PreExecute));
        Assert.Equal(0, Volatile.Read(ref guard.PostExecute));

        // 补格：落盘那一格也是 blocked，且没有工具结果、状态 Idle。
        var log = stack.Session.SnapshotEvents().ToList();
        Assert.IsType<BlockedTurnEnd>(Assert.Single(log.OfType<TurnEndEvent>()).Reason);
        Assert.Empty(log.OfType<ToolResultEvent>());
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);

        await fiber.DisposeAsync();
    }

    /// <summary>
    /// 上游 <c>:813</c>：拆掉插件 fiber 之后四条监听器一起失效 ——
    /// 破坏性提示词不再被拦，模型真的被调用一次，<c>user/message</c> 在日志里。
    /// </summary>
    /// <remarks>
    /// 上游两格：<c>adapter.requests</c> 长度为 1、<c>events(agent)</c> 里有
    /// <c>user/message</c>。标题说的是「四个监听器」，但上游只覆盖了前步那一条 ⇒
    /// 本片按事件名数监听器快照（拆前基线 → 各 +1 → 拆后回到基线）补上另外三条。
    /// </remarks>
    [Fact]
    public async Task DisposingThePluginFiberRemovesAllFourListeners()
    {
        var stack = await StartDriverAsync(TextScript("ok"));
        var before = SeamCounts(stack.Ctx);

        var (fiber, guard) = await MountGuardAsync(stack);
        Assert.Equal([.. before.Select(count => count + 1)], SeamCounts(stack.Ctx));

        await fiber.DisposeAsync();
        Assert.Equal(before, SeamCounts(stack.Ctx));

        await PublishAsync(stack);
        await SendAsync(stack, "run rm -rf /");

        // 上游 :824 —— the prompt ran (not rejected)。
        Assert.Single(stack.Adapter.Requests);
        // 上游 :825 —— events(agent) 里有 user/message。
        var logged = Assert.Single(stack.Session.SnapshotEvents().OfType<UserMessageEvent>());
        Assert.Equal("run rm -rf /", Text(logged.Message));
        Assert.Equal("user", logged.Message.Source.Kind);

        // 补格：四条缝一个都没被调用（created 的 policy 注入也随之消失）。
        Assert.Equal(0, Volatile.Read(ref guard.Created));
        Assert.Empty(guard.Sources);
        Assert.Equal(0, Volatile.Read(ref guard.PreStep));
        Assert.Equal(0, Volatile.Read(ref guard.PreExecute));
        Assert.Equal(0, Volatile.Read(ref guard.PostExecute));

        // 补格：提示词真的进了请求、回合正常收口。
        Assert.Contains(
            "run rm -rf /",
            RequestText(Assert.Single(stack.Adapter.Requests)),
            StringComparison.Ordinal);
        Assert.IsType<CompletedTurnEnd>(
            Assert.Single(stack.Session.SnapshotEvents().OfType<TurnEndEvent>()).Reason);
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

            await Task.CompletedTask.ConfigureAwait(false);
        }
    }
}
