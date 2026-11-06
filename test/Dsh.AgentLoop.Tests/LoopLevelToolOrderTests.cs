namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;

/// <summary>
/// 循环层的规范工具顺序三条
/// （上游 <c>packages/core/agent-loop/tests/tool-order.spec.ts</c> 的
/// <c>:70</c>／<c>:90</c>／<c>:98</c>，三条一比一）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：按 §198 换族。</b> §266 余账里 <c>contract-regressions.spec.ts</c>
/// 累计落 <b>19</b>、余 <b>21</b>。重新逐 <c>describe</c> 量过：这 21 条分散在
/// <b>9</b> 个 <c>describe</c>，每个最多 2 条（族 D 余 <c>:206</c>／<c>:259</c>、
/// <c>turn numbering</c> 2 条、其余各 1 条），结构性挡住 10 条
/// （<c>:914</c>／<c>:942</c>／<c>:971</c> pre-commit validation failure、
/// <c>:1284</c>／<c>:1336</c>／<c>:1477</c> 的 <c>system-prompt/assemble</c> 异步窗口
/// <c>C246</c>、<c>:1431</c> 同族覆盖、<c>:1137</c> §255 同族、<c>:1043</c> §265 按格排除）。
/// ⚠️ **顺手核出一处账本漏项**：<c>:456</c>（model-less agent 由
/// <c>agent/request</c> 瀑布补上 provider/model）其实已由
/// <c>RequestReconstructionTests.TheRequestWaterfallCanSupplyTheModelForAModellessAgent</c>
/// 落过（判 <c>Provider == "mock"</c>／<c>Model == "mock"</c>／一条 header），
/// 此前余账把它算进「余」是判重漏项 ⇒ 按 §198 重量修正为<b>累计落 20、余 20</b>；
/// 只在本片注明，不改写历史表格（§175）。
/// 「支线凑不成一族就换族」⇒ 取 <c>tool-order.spec.ts</c>（<b>4</b> 条、1 个
/// <c>describe</c>）里的三条：<b>默认规范顺序／配置 <c>toolOrder</c>／配置错误收成
/// no-step 回合</b>，覆盖同一条规则的默认、配置与失败三条路。
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复，逐一点名：</b>
/// ① <c>Dsh.SystemPrompt.Tests/ToolOrderTests.cs</c> 三条判的是
/// <b><c>SystemPrompt</c> 装配层</b>的 <c>ToolOrder.Validate</c>／<c>Apply</c>
/// （字典序、<c>&lt;unlisted-tools&gt;</c> 插入位置、空配置与空表分开），
/// **不经过循环、不落 <c>request/header</c>、不交给适配器**；
/// <c>SystemPromptScopeTests.AToolOrderEntryRestrictedAwayIsANormalAbsenceWhileATypoStillThrows</c>
/// 与 <c>RunCodeWireTests.RejectsTheAssemblyWhenToolOrderNamesANativeToolPtcNoLongerContributes</c>
/// 同样是装配层的校验抛错，判的是异常文案而不是「循环把它收成一个 no-step 回合」。
/// ② <c>RequestReconstructionTests</c> 判请求重建的 header 相等／工具历史，
/// 不判「工具注册顺序不得泄漏到下游」这一格。
/// ③ 全目录搜 <c>zulu</c>／<c>'zulu', 'alpha', 'mike'</c>／
/// <c>tool-order.spec.ts</c> <b>零命中</b>。
/// <b>「装配器判过」≠「接缝判过」</b>（§253／§262）：值要经过
/// <c>SystemPrompt.Assemble</c> → <c>RequestHeaderEvent</c> 落盘 →
/// <c>SessionRequestHeader.Fold</c> → <c>GenerateOptions.Tools</c> 四道。
/// </para>
/// <para>
/// <b>上游盲区／形状差异：</b>
/// ① 无插件装载层（<c>C264</c>）⇒ 直接 <c>new ReactLoopAgent(...)</c>；
/// <c>harness(adapter)</c>／<c>waitForIdle</c> ⇒ <c>StartAsync</c>／<c>WhenIdleAsync()</c>（§254）；
/// 显式 <c>store.Create(ctx, id)</c> 传 caller（§255）。
/// ② <c>foldRequestHeader(agent.session.snapshotEvents())</c> ⇒
/// <c>SessionRequestHeader.Fold(log)</c>（<c>EpochHeader?</c>），
/// <c>header?.tools?.map(tool =&gt; tool.name)</c> ⇒
/// <c>EpochHeader.Tools</c> 的 <c>ToolSchema.Name</c> 列表；
/// <c>adapter.requests[0]?.tools</c> ⇒ <c>GenerateOptions.Tools</c>。
/// ③ <c>defineContentToolFixture({ parameters: {} })</c> 不校验 schema
/// vs 本仓 <c>DefineTool.Create</c> 校验 ⇒ 参数写合法空形状、补
/// <c>ToolOutputSpec</c>（§261 同款夹具写法等价物，不新增差异号）。
/// ④ <c>TOOL_ORDER_REST</c> ⇒ <c>PromptOrders.ToolOrderRest</c>；
/// <c>SystemPromptConfig.toolOrder</c> ⇒ <c>SystemPromptConfig.ToolOrder</c>；
/// <c>adapter.requests[0]?.sessionId</c> ⇒ <c>GenerateOptions.SessionId</c>（<c>C076</c> 裸字符串）。
/// ⑤ ⚠️ <c>expect(Object.isFrozen(adapter.requests[0])).toBe(true)</c> 在 C# 没有等价物：
/// 本仓 <c>GenerateOptions</c>／<c>ToolSchema</c> 是 <c>sealed record</c>、
/// 属性全为 <c>init</c>-only，构造后不可变由类型系统保证 ⇒ **夹具写法等价物，不新增差异号**；
/// 改钉等价后果「请求是从日志 header 重建的」——
/// <c>SessionRequestHeader.Fold</c> 的 tools 与 <c>GenerateOptions.Tools</c> 逐位一致。
/// ⑥ 上游 <c>harness</c> 的 <c>personaPrefix: 'stable base'</c> 是夹具固定文本、
/// 三条断言都不判它 ⇒ 本片不传，同为等价物。
/// </para>
/// <para>
/// <b>⚠️ 判据补格（上游没断过的那一半）：</b>
/// 三条都补请求次数、<c>request/header</c> 恰好一条（成功路径）、
/// <c>turn/end</c> 恰好一条、状态 Idle；
/// T1／T2 补 header 与 request 的 tools <b>逐位相等</b>（不只是各自等于字面量）、
/// <c>CompletedTurnEnd</c>；T3 上游只判「没有 X」的六格，
/// 补「request/header 真的缺席」（<c>Fold</c> 返回 null）、
/// <c>turn/start</c>／<c>turn/end</c> 各恰好一条、状态 Idle。
/// <b>断言写在动作的后果上；否定断言配正对照；零请求也可能是正确后果。</b>
/// </para>
/// </remarks>
public sealed class LoopLevelToolOrderTests
{
    private static SessionId Sid(string value) => new(value);

    private static UserMessage Message(string text) =>
        Messages.CreateUserMessage([new TextBlock(text)]);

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

    /// <summary>装一整套驱动服务（与 §261 同形，多一个可配的 <c>toolOrder</c>）。</summary>
    /// <param name="toolOrder">配置里的工具顺序；<c>null</c> 表示未配。</param>
    /// <param name="script">逐次消费的模型脚本。</param>
    /// <returns>装好的一套。</returns>
    private static async Task<DriverStack> StartAsync(
        IReadOnlyList<string>? toolOrder,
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

        var prompt = new SystemPrompt(ctx, new SystemPromptConfig { ToolOrder = toolOrder });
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

    /// <summary>上游 <c>registerNamed(ctx, name)</c> 的等价物。</summary>
    /// <param name="stack">那一套。</param>
    /// <param name="name">工具名。</param>
    private static void RegisterNamed(DriverStack stack, string name) =>
        _ = stack.Tools.Register(DefineTool.Create(new DefineToolOptions
        {
            Name = name,
            Description = $"the {name} tool",
            Parameters = new Dictionary<string, object?>(StringComparer.Ordinal),
            Output = new ToolOutputSpec(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" },
                (_, value) => [new TextBlock(value as string ?? string.Empty)]),
            Execute = (_, _) => Task.FromResult<object?>(name),
        }), stack.Ctx);

    /// <summary>按给定顺序注册工具、跑一趟纯文本回合。</summary>
    /// <param name="registrationOrder">工具的注册顺序（并发装载产物）。</param>
    /// <param name="toolOrder">配置里的顺序；<c>null</c> 表示未配。</param>
    /// <returns>跑完的一套。</returns>
    private static async Task<DriverStack> RunTurnAsync(
        string[] registrationOrder,
        IReadOnlyList<string>? toolOrder = null)
    {
        var stack = await StartAsync(toolOrder, TextScript("done"));
        foreach (var name in registrationOrder)
        {
            RegisterNamed(stack, name);
        }

        await SendAsync(stack, "go");
        return stack;
    }

    /// <summary>唤醒一次，并等它收敛。</summary>
    /// <param name="stack">那一套。</param>
    /// <param name="text">这一趟说的话。</param>
    private static async Task SendAsync(DriverStack stack, string text)
    {
        stack.Agent.Followup(Message(text));
        await stack.Agent.WhenIdleAsync();
    }

    /// <summary>上游 <c>foldRequestHeader(...).tools.map(name)</c> 的等价物。</summary>
    /// <param name="stack">那一套。</param>
    /// <returns>日志里最后一个请求头的工具名序列。</returns>
    private static List<string> HeaderTools(DriverStack stack) =>
        (SessionRequestHeader.Fold(stack.Session.SnapshotEvents().ToList())?.Tools
            ?? throw new InvalidOperationException("the log has no request/header"))
        .Select(tool => tool.Name)
        .ToList();

    /// <summary>上游 <c>adapter.requests[0].tools.map(name)</c> 的等价物。</summary>
    /// <param name="stack">那一套。</param>
    /// <returns>适配器收到的工具名序列。</returns>
    private static List<string> RequestTools(DriverStack stack) =>
        (Assert.Single(stack.Adapter.Requests).Tools ?? [])
        .Select(tool => tool.Name)
        .ToList();

    /// <summary>
    /// 上游 <c>:70</c>：<c>request/header</c> 与派发给适配器的请求都带
    /// <b>规范顺序</b>（名字字典序），不是工具插件的注册顺序。
    /// </summary>
    [Fact]
    public async Task LogsCanonicalToolOrderInTheHeaderAndTheDispatchedRequest()
    {
        var stack = await RunTurnAsync(["zulu", "alpha", "mike"]);

        // 上游 `expect(header?.tools?.map(tool => tool.name)).toEqual(['alpha','mike','zulu'])`。
        var expected = new List<string> { "alpha", "mike", "zulu" };
        Assert.Equal(expected, HeaderTools(stack));
        // 上游 `expect(adapter.requests[0]?.tools?.map(...)).toEqual([...])`。
        Assert.Equal(expected, RequestTools(stack));

        // 上游 `expect(adapter.requests[0]?.sessionId).toBe(agent.session.id)`。
        Assert.Equal(stack.Session.Id.Value, Assert.Single(stack.Adapter.Requests).SessionId);

        // 补格：请求是从日志 header 重建的（Object.isFrozen 的等价后果，见头注），
        // 一条 header、一条 turn/end、正常收口。
        Assert.Equal(HeaderTools(stack), RequestTools(stack));
        var log = stack.Session.SnapshotEvents().ToList();
        Assert.Single(log.OfType<RequestHeaderEvent>());
        Assert.IsType<CompletedTurnEnd>(Assert.Single(log.OfType<TurnEndEvent>()).Reason);
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>
    /// 上游 <c>:90</c>：配置里的 <c>toolOrder</c> 同时落在
    /// <c>request/header</c> 与派发的请求上（点名在前、其余按字典序补在 rest 位）。
    /// </summary>
    [Fact]
    public async Task HonorsAConfiguredToolOrderInTheHeaderAndTheDispatchedRequest()
    {
        var stack = await RunTurnAsync(
            ["alpha", "zulu", "mike"],
            ["zulu", PromptOrders.ToolOrderRest]);

        // 上游 `expect(header?.tools?.map(...)).toEqual(['zulu','alpha','mike'])`。
        var expected = new List<string> { "zulu", "alpha", "mike" };
        Assert.Equal(expected, HeaderTools(stack));
        Assert.Equal(expected, RequestTools(stack));

        // 补格：配置顺序没有把注册顺序（alpha, zulu, mike）泄漏给下游，
        // 且 header 与 request 同源、回合正常收口。
        Assert.Equal(HeaderTools(stack), RequestTools(stack));
        var log = stack.Session.SnapshotEvents().ToList();
        Assert.Single(log.OfType<RequestHeaderEvent>());
        Assert.IsType<CompletedTurnEnd>(Assert.Single(log.OfType<TurnEndEvent>()).Reason);
        Assert.Single(stack.Adapter.Requests);
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>
    /// 上游 <c>:98</c>：<c>toolOrder</c> 点名了未注册的工具时，
    /// 装配失败被收成一个 <b>no-step 回合</b>——零请求、无 header、无步边界。
    /// </summary>
    [Fact]
    public async Task ClosesANoStepTurnWhenToolOrderNamesAnUnregisteredTool()
    {
        var stack = await StartAsync(
            ["ghost", PromptOrders.ToolOrderRest],
            TextScript("never sent"));
        RegisterNamed(stack, "alpha");

        await SendAsync(stack, "go");

        // 上游五格：零请求、Fold 为 undefined、turn/start 与 turn/end 在、
        // step/start 与 step/end 都不在。
        Assert.Empty(stack.Adapter.Requests);
        Assert.Null(SessionRequestHeader.Fold(stack.Session.SnapshotEvents().ToList()));
        var log = stack.Session.SnapshotEvents().ToList();
        Assert.Single(log.OfType<TurnStartEvent>());
        Assert.Single(log.OfType<TurnEndEvent>());
        Assert.Empty(log.OfType<StepStartEvent>());
        Assert.Empty(log.OfType<StepEndEvent>());

        // 补格：回合真的收敛（不是挂住），且没有把 error 泄漏成一次模型调用。
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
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
    /// <returns>适配器脚本的一趟。</returns>
    private static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> Chunks(
        params StreamChunk[] chunks) =>
        _ => ScriptedAdapter.Yield(chunks);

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
