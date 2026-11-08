namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;

/// <summary>
/// 任意工具注册顺序都产生同一份规范顺序的请求头
/// （上游 <c>packages/core/agent-loop/tests/tool-order.spec.ts</c> 的
/// <c>describe('loop-level canonical tool order')</c> <c>:82</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：按 §198「凑不成一族就换族」＋ 第十八次回头重判。</b>
/// §300 之后主线 <c>contract-regressions</c> 余 <b>3</b>：
/// <c>:750</c> 是编译期 <c>switch</c> 窄化（本仓由 <c>switch</c> 表达式穷尽性
/// 结构恒真）、<c>:1043</c> 与 §294 <c>DisposalTwoStateContractTests</c> 同族
/// （<c>turn/start</c>／<c>turn/end</c> 各一条、disposed 终局、请求一趟已逐格判过）、
/// <c>:1137</c> 的 <c>boundaryCounts</c> 四格＋<c>stepEndIdx &lt; turnEndIdx</c>＋
/// completed＋loop survives 已由 <c>BoundaryObserverContainmentTests</c> 的
/// step/start／turn/start／turn/end 三观察点与 §255 的 step/end 观察点整族判过
/// ⇒ 三条都凑不出独立观察点，按 §198 换族。
/// 账本 30036／30037 与 §271 把 <c>tool-order.spec.ts</c> 的 <c>:82</c> 判成
/// 「只剩一条，凑不成一族」—— 这正是 §291 反复证伪过的
/// <b>「只余一格 ≠ 凑不成一族」</b>：判据单位是观察点，不是 <c>it</c> 行数。
/// </para>
/// <para>
/// <b>⚠️ 逐格判重发现两处硬证据：</b>
/// ① <c>LoopLevelToolOrderTests.RunTurnAsync(string[] registrationOrder, ...)</c>
/// 的夹具**本来就收注册顺序参数**，但 §266 收的三条
/// （<c>:70</c> 用 <c>["zulu","alpha","mike"]</c>、<c>:90</c> 用
/// <c>["alpha","zulu","mike"]</c>、<c>:98</c> 用 <c>["alpha"]</c>）
/// **各只用一档**，全仓没有「两档独立跑完再对比」的判据
/// （§198「夹具里出现过 cap ≠ cap 被判过」的又一例）。
/// ② 上游 <c>:82</c> 判的是
/// <c>runTurn(['alpha','mike','zulu'])</c> 与
/// <c>runTurn(['zulu','mike','alpha'])</c> 两档：
/// 第一档注册顺序**恰好就是字典序**，所以任何「按注册顺序原样输出」的实现
/// 都能让 <c>:70</c> 那种单档判据绿；只有跑第二档并逐位相等才暴露
/// 「结果与注册顺序无关」这一格。⇒ <b>固定单点样本 ≠ 属性组合</b>。
/// 三条按观察点拆，<b>不虚增报数</b>（§289／§291–§300 先例）。
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复，逐一点名：</b>
/// ① <c>LoopLevelToolOrderTests.LogsCanonicalToolOrderInTheHeaderAndTheDispatchedRequest</c>
/// 只用 <c>["zulu","alpha","mike"]</c> 一档，判头与请求各一次，从不比较两档；
/// ② <c>...HonorsAConfiguredToolOrderInTheHeaderAndTheDispatchedRequest</c>
/// 走配置 <c>toolOrder</c> 分支，不是「未配置时的规范顺序」；
/// ③ <c>Dsh.SystemPrompt.Tests/ToolOrderTests.cs</c> 三条是<b>装配层</b>的
/// <c>ToolOrder.Validate</c>／<c>Apply</c> 单元判据，不落 <c>request/header</c>、
/// 不交给适配器，也不跑两档；④ <c>RequestReconstructionTests</c> 判请求重建的
/// header 相等／工具历史，不判「注册顺序不得泄漏到下游」。
/// ⇒ 「一档 canonical 顺序判过」≠「两档收敛到同一结果判过」。
/// </para>
/// <para>
/// <b>形状差（写明等价物、改钉等价后果、不新增号）：</b>
/// 上游 <c>runTurn(registrationOrder)</c> ⇒ 本仓 <c>StartAsync</c> ＋
/// 按序 <c>RegisterNamed</c>（§266 同款）；<c>foldRequestHeader(...)</c> ⇒
/// <c>SessionRequestHeader.Fold(log)</c>；<c>header?.tools?.map(tool =&gt; tool.name)</c> ⇒
/// <c>EpochHeader.Tools</c> 的 <c>ToolSchema.Name</c> 列表；
/// <c>Object.isFrozen</c> 在 <c>:82</c> 里没有断言，等价后果改钉
/// 「头与请求逐位相等、请求恰好一趟、一条 <c>request/header</c>」；
/// <c>harness(adapter)</c> ⇒ 直接 <c>new ReactLoopAgent(...)</c>（<c>C264</c>）。
/// 均为夹具写法等价物／等价后果，<c>diff_register.py check</c> 不新增号。
/// </para>
/// <para>
/// <b>⚠️ 补格（上游没断过的那半）：</b> 上游 <c>:82</c> 只有两行
/// <c>toEqual</c>。本片每条都补「注册顺序真的按传参发生」（<c>Registered</c>
/// 逐字记录，否则两档其实一样也绿）、请求 tools 与头 tools 逐位相等、
/// <c>UserTexts == ['go']</c>、助手消息内容块逐字 <c>done</c>、
/// 一条 <c>request/header</c>、<c>CompletedTurnEnd</c>、请求恰好一趟、Idle。
/// <b>断言写在动作后果上；否定断言配正对照；成功／默认路径要走过。</b>
/// </para>
/// </remarks>
public sealed class RegistrationOrderInvarianceTests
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
    /// <param name="Registered">这一档真实的工具注册顺序（正对照）。</param>
    private sealed record DriverStack(
        Context Ctx,
        ReactLoopAgent Agent,
        Session Session,
        ScriptedAdapter Adapter,
        ToolRuntime Tools,
        List<string> Registered);

    /// <summary>装一整套驱动服务（与 §266／§299 同形）。</summary>
    /// <param name="sessionId">会话 id。</param>
    /// <param name="script">逐次消费的模型脚本。</param>
    /// <returns>装好的一套。</returns>
    private static async Task<DriverStack> StartAsync(
        string sessionId,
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

        // ⚠️ 顺序不能换：ToolRuntime.Plugin 依赖 SystemPrompt 先在 ctx 上提供的服务（§299）。
        var prompt = new SystemPrompt(ctx, new SystemPromptConfig());
        await ctx.Plugin(ToolRuntime.Plugin).AwaitAsync();
        var tools = Assert.IsType<ToolRuntime>(ctx.Get<ToolRuntime>(ToolRuntime.ServiceName));
        var adapter = new ScriptedAdapter(script);
        var llm = new LlmRuntime(ctx);
        _ = llm.RegisterAdapter(["mock"], adapter);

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
        return new DriverStack(ctx, agent, session, adapter, tools, []);
    }

    /// <summary>上游 <c>registerNamed(ctx, name)</c> 的等价物。</summary>
    /// <param name="stack">那一套。</param>
    /// <param name="name">工具名。</param>
    private static void RegisterNamed(DriverStack stack, string name)
    {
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
        stack.Registered.Add(name);
    }

    /// <summary>按给定顺序注册工具、跑一趟纯文本回合。</summary>
    /// <param name="sessionId">会话 id。</param>
    /// <param name="registrationOrder">工具的注册顺序。</param>
    /// <returns>跑完的一套。</returns>
    private static async Task<DriverStack> RunTurnAsync(
        string sessionId,
        string[] registrationOrder)
    {
        var stack = await StartAsync(sessionId, TextScript("done"));
        foreach (var name in registrationOrder)
        {
            RegisterNamed(stack, name);
        }

        stack.Agent.Followup(Message("go"));
        await stack.Agent.WhenIdleAsync();
        return stack;
    }

    /// <summary>上游 <c>textResponse(text)</c> 的等价物。</summary>
    /// <param name="text">这一趟说的话。</param>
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

    /// <summary>上游 <c>foldRequestHeader(...).tools.map(name)</c> 的等价物。</summary>
    /// <param name="stack">那一套。</param>
    /// <returns>日志里最后一个请求头的工具名序列。</returns>
    private static List<string> HeaderTools(DriverStack stack) =>
        (SessionRequestHeader.Fold(stack.Session.SnapshotEvents().ToList())?.Tools
            ?? throw new InvalidOperationException("the log has no request/header tools"))
        .Select(tool => tool.Name)
        .ToList();

    /// <summary>上游 <c>adapter.requests[0].tools.map(name)</c> 的等价物。</summary>
    /// <param name="stack">那一套。</param>
    /// <returns>适配器收到的工具名序列。</returns>
    private static List<string> RequestTools(DriverStack stack) =>
        (Assert.Single(stack.Adapter.Requests).Tools ?? [])
        .Select(tool => tool.Name)
        .ToList();

    /// <summary>会话日志里用户来源的消息文本。</summary>
    /// <param name="stack">那一套。</param>
    /// <returns>按落盘顺序的文本。</returns>
    private static List<string> UserTexts(DriverStack stack) =>
        [.. stack.Session.SnapshotEvents().OfType<UserMessageEvent>()
            .Where(entry => entry.Message.Source.Kind == "user")
            .Select(entry => Assert.IsType<TextBlock>(Assert.Single(entry.Message.Content)).Text)];

    /// <summary>每条判据共用的补格：这一档真的跑完了一个平衡回合。</summary>
    /// <param name="stack">那一套。</param>
    private static void AssertBalancedTurn(DriverStack stack)
    {
        Assert.Single(stack.Session.SnapshotEvents().OfType<RequestHeaderEvent>());
        Assert.IsType<CompletedTurnEnd>(
            Assert.Single(stack.Session.SnapshotEvents().OfType<TurnEndEvent>()).Reason);
        Assert.Equal(
            [new TextBlock("done")],
            Assert.IsType<AssistantMessage>(
                Assert.Single(stack.Session.SnapshotEvents().OfType<AssistantMessageEvent>()).Message)
                .Content);
        Assert.Equal(["go"], UserTexts(stack));
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>
    /// 上游第一格：注册顺序恰好是字典序的那一档，头与请求都逐字是规范顺序。
    /// </summary>
    [Fact]
    public async Task TheFirstRegistrationOrderStillLogsTheCanonicalToolOrder()
    {
        var stack = await RunTurnAsync("first", ["alpha", "mike", "zulu"]);

        // 正对照：注册顺序真的按传参发生，不是本来就空或恰好被别的路径排好了。
        Assert.Equal(["alpha", "mike", "zulu"], stack.Registered);
        Assert.Equal(["alpha", "mike", "zulu"], HeaderTools(stack));
        Assert.Equal(["alpha", "mike", "zulu"], RequestTools(stack));
        Assert.Equal(HeaderTools(stack), RequestTools(stack));
        AssertBalancedTurn(stack);
    }

    /// <summary>
    /// 上游第二格的绝对部分：注册顺序与字典序相反时，仍收敛到同一份规范顺序
    /// —— 这一档才能区分「排序」与「按注册顺序原样输出」。
    /// </summary>
    [Fact]
    public async Task ARegistrationOrderInReverseStillLogsTheSameCanonicalOrder()
    {
        var stack = await RunTurnAsync("second", ["zulu", "mike", "alpha"]);

        Assert.Equal(["zulu", "mike", "alpha"], stack.Registered);
        Assert.Equal(["alpha", "mike", "zulu"], HeaderTools(stack));
        Assert.Equal(["alpha", "mike", "zulu"], RequestTools(stack));
        Assert.Equal(HeaderTools(stack), RequestTools(stack));
        AssertBalancedTurn(stack);
    }

    /// <summary>
    /// 上游 <c>expect(names(second)).toEqual(names(first))</c>：
    /// 两个独立会话各自跑完，头与请求逐位相等且都等于字典序（独立 oracle）。
    /// </summary>
    [Fact]
    public async Task TwoIndependentRunsAgreeOnTheHeaderAndTheDispatchedRequest()
    {
        var first = await RunTurnAsync("first", ["alpha", "mike", "zulu"]);
        var second = await RunTurnAsync("second", ["zulu", "mike", "alpha"]);

        // 正对照：两档注册顺序确实不同，否则「相等」是空对空的假绿。
        Assert.Equal(["alpha", "mike", "zulu"], first.Registered);
        Assert.Equal(["zulu", "mike", "alpha"], second.Registered);
        // ⚠️ 逐位比，不能用 Assert.NotEqual(List, List)：那只是两个不同实例的
        // 引用不相等，两个内容一模一样的 List 也绿（结构恒真的假绿形状）。
        Assert.False(first.Registered.SequenceEqual(second.Registered), "两档注册顺序必须真的不同");

        // 上游 `names(second)).toEqual(names(first))`。
        Assert.Equal(HeaderTools(first), HeaderTools(second));
        Assert.Equal(RequestTools(first), RequestTools(second));
        // 独立 oracle：两档都逐字等于字典序，不是「一起错成同一个错值」。
        Assert.Equal(["alpha", "mike", "zulu"], HeaderTools(first));
        Assert.Equal(["alpha", "mike", "zulu"], HeaderTools(second));
        Assert.Equal(["alpha", "mike", "zulu"], RequestTools(first));
        Assert.Equal(["alpha", "mike", "zulu"], RequestTools(second));

        AssertBalancedTurn(first);
        AssertBalancedTurn(second);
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
