namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;

/// <summary>
/// 适配器注册 → 路由 → 请求 → 回复的入口契约（上游
/// <c>packages/core/agent-loop/tests/contract-regressions.spec.ts</c> 的
/// <c>describe('adapter registration, routing, and accepted-input ownership')</c>
/// <c>:429</c>／<c>:440</c>／<c>:456</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：第十五次「旧判断被证伪后回头重判它压住的其它族」。</b>
/// 按 §198 把 <c>contract-regressions.spec.ts</c> 的 <b>40 条 <c>it</c>／14 个
/// <c>describe</c></b> 逐格量过（1＋5＋1＋1＋2＋5＋2＋1＋1＋3＋1＋11＋1＋5＝40；
/// 账本 §294 写成「15 个 describe」并多添一个 <c>＋1</c> 得 41，是我按上游实文件重算后
/// 改记的一处旧账）。§297 之后余 <c>contract-regressions</c> <b>7</b>：
/// <c>:206</c>／<c>:259</c>／<c>:429</c>／<c>:750</c>／<c>:1043</c>／<c>:1137</c>／<c>:1239</c>。
/// 账本 34423／34966 两处选片表把这一族判成「<c>:429</c> 的 adapter 查重只剩单格」
/// 与「<c>:440</c> 的 <c>has no provider/model</c> 已由
/// <c>RequestReconstructionTests</c> 落过」。逐格一撞，两句都说反了：
/// </para>
/// <para>
/// ① <b><c>:429</c> 不是只剩单格</b>：它自己的三格（<c>toThrow('already registered')</c>／
/// <c>listProviders() == [{id:'m1',name:'m1'}]</c>／「原注册存活」）里，
/// <c>Dsh.Llm.Tests/RegistrationTests</c> 只在<b>单元层</b>判过「抛 <c>LlmError</c> ＋
/// <c>DuplicateAdapter</c> 码」与「<c>ListProviders().Select(p =&gt; p.Id)</c>」，
/// 从不判<b>错误文案逐字</b>、从不判 <c>Name</c>、更从不判
/// <b>失败尝试之后整条 loop 的路由仍指向原适配器</b>。
/// 账本那句「<c>already registered</c> 在 <c>AgentRegistryTests</c> 是 agent 查重、
/// 不是 adapter」漏看了同仓另有 <c>Dsh.Llm.Tests</c>，但即使算上它，
/// 仍是「<b>单元判据 ≠ 入口判据</b>」的第十五例。
/// ② <b><c>:440</c>／<c>:456</c> 只落了半格</b>：
/// <c>RequestReconstructionTests.AnAgentWithoutProviderOrModelFailsWithAClearError</c>
/// 只判 <c>toContain('has no provider/model')</c> 与零请求、<c>ErrorTurnEnd</c>，
/// 上游<b>第二格</b> <c>toContain('agent/request')</c> 从未判过；
/// <c>TheRequestWaterfallCanSupplyTheModelForAModellessAgent</c>
/// 只判 <c>request.Provider</c>／<c>request.Model</c>／<c>Assert.Single(Headers)</c>，
/// 上游的 <c>expect(adapter.requests).toHaveLength(1)</c> 与
/// <c>expect(deriveMessages().at(-1)?.content).toEqual([{type:'text',text:'routed'}])</c>
/// 也从未判过 —— 于是「瀑布补了配置但请求没发出／回复没落盘」照样全绿。
/// ③ 三条同属一个 <c>describe</c>，正好是「路由表的三种状态」：
/// 重复注册被拒而原条目不顶替／无模型时点名 <c>agent/request</c>／
/// 瀑布补上模型后回复逐字抵达派生历史。按观察点拆成三条 <c>[Fact]</c>，
/// <b>不虚增报数</b>（§289／§291–§297 先例）。
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复，逐一点名：</b>
/// ① <c>Dsh.Llm.Tests/RegistrationTests.RegisterAdapter_WhenAnotherAdapterOwnsTheRoute_ShouldReject</c>
/// 与 <c>..._WhenOneRouteConflicts_ShouldRegisterNone</c> 是<b>纯注册表单元</b>：
/// 没有 <c>Context</c> 上的会话服务、没有 <c>ReactLoopAgent</c>、没有一次
/// <c>StreamAsync</c>；② <c>Dsh.Llm.Tests/RegistrationTests.ListProviders_ShouldReturnRegisteredRoutesInRegistrationOrder</c>
/// 只比 <c>Id</c> 数组，不比 <c>Name</c> 也不比单条记录；
/// ③ <c>RequestReconstructionTests</c> 那两条上面已逐格写明缺的半格；
/// ④ <c>RequestReconstructionTests.AnUnregisteredRouteIsToleratedByThePreparation</c>
/// 判的是「<c>llm/stream</c> 监听器自己顶上、不发适配器」，不是「重复注册之后
/// 原注册仍被路由选中」。⇒ 「注册表判过」「配置判过」≠「入口路由判过」。
/// </para>
/// <para>
/// <b>形状差（写明等价物、改钉等价后果、不新增号）：</b>
/// 上游 <c>ctx.llm.registerAdapter(['m1'], adapter)</c> ⇒
/// <c>LlmRuntime.RegisterAdapter(["m1"], adapter)</c>；
/// <c>toThrow('already registered')</c> ⇒ <c>Assert.Throws&lt;LlmError&gt;</c> ＋
/// <c>Assert.Contains("already registered", ...)</c>（本仓文案是
/// <c>an adapter for provider "m1" is already registered</c>，逐字含上游字面量）；
/// <c>listProviders() == [{id:'m1',name:'m1'}]</c> ⇒
/// <c>Assert.Equal([new LlmProviderInfo("m1","m1")], ...)</c>；
/// <c>ctx.on('agent/request', async (_payload, next) =&gt; ({...await next(), provider:'mock', model:'mock'}))</c>
/// ⇒ <c>Context.On(AgentEventNames.Request, ...)</c> ＋
/// <c>AgentEvents.SettleAsync&lt;LlmCallConfig&gt;(next())</c> ＋
/// <c>new LlmCallConfig { Provider = "mock", Model = "mock" }</c>；
/// <c>deriveMessages().at(-1)?.content</c> ⇒
/// <c>Assert.IsType&lt;AssistantMessage&gt;(Session.DeriveMessages()[^1]).Content</c>；
/// 上游 <c>MockAdapter([textResponse('routed')])</c> ⇒ 自带
/// <c>ScriptedAdapter</c> 的固定文本一趟，并把 <c>Requests</c> 记在
/// 「真的交给适配器那一刻」。均为夹具写法等价物／等价后果，
/// <c>diff_register.py check</c> 不新增号。
/// </para>
/// <para>
/// <b>⚠️ 补格（上游没断过的那半）：</b> T1 补「失败尝试之后发一趟请求、
/// 原适配器恰好一次、新适配器零次、回复逐字 <c>first reply</c>」——
/// 少了这格，「注册拒了但整张路由表也清空了」照样全绿；
/// T2 补 <c>agent/request</c> 那半句文案、<c>turn/start</c> 恰好一条、
/// 零助手消息、Idle；T3 补请求恰好一趟、<c>Provider</c>／<c>Model</c> 逐字、
/// 派生历史末条内容块逐字 <c>routed</c>、<c>CompletedTurnEnd</c>、
/// 用户消息逐字 <c>['go']</c>、Idle。
/// <b>断言写在动作后果上；否定断言配正对照；成功／默认路径要走过。</b>
/// </para>
/// </remarks>
public sealed class AdapterRegistrationRoutingTests
{
    private static SessionId Sid(string value) => new(value);

    private static UserMessage Message(string text) =>
        Messages.CreateUserMessage([new TextBlock(text)]);

    /// <summary>装好但还没造驱动器的那套服务。</summary>
    /// <param name="Ctx">上下文。</param>
    /// <param name="Store">会话存储。</param>
    /// <param name="Projections">投影注册表。</param>
    /// <param name="Llm">适配器运行时。</param>
    private sealed record Services(
        Context Ctx,
        SessionStore Store,
        SessionProjectionRegistry Projections,
        LlmRuntime Llm);

    /// <summary>装好的驱动器与它那一套服务。</summary>
    /// <param name="Ctx">上下文。</param>
    /// <param name="Agent">驱动器。</param>
    /// <param name="Session">它驱动的会话。</param>
    /// <param name="Llm">适配器运行时。</param>
    private sealed record DriverStack(
        Context Ctx,
        ReactLoopAgent Agent,
        Session Session,
        LlmRuntime Llm);

    /// <summary>装上下文、会话服务与空的适配器运行时。</summary>
    /// <returns>装好的一套。</returns>
    private static async Task<Services> PrepareAsync()
    {
        var ctx = new Context();
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
        await ctx.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();
        var store = Assert.IsType<SessionStore>(ctx.Get<SessionStore>(SessionStore.ServiceName));
        var projections = Assert.IsType<SessionProjectionRegistry>(
            ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName));
        _ = projections.Register(InboxProjectionUnit.Instance);
        _ = projections.Register(TurnBoundaryProjectionUnit.Instance);
        return new Services(ctx, store, projections, new LlmRuntime(ctx));
    }

    /// <summary>用已经注册好的适配器运行时造驱动器。</summary>
    /// <param name="services">那一套服务。</param>
    /// <param name="options">驱动器的 provider/model 配置。</param>
    /// <returns>装好的驱动器。</returns>
    private static DriverStack Finish(Services services, AgentOptions options)
    {
        // 显式传 caller：SessionStore.Enter 只给"已发布"的会话挂 publication（§255）。
        var session = services.Store.Create(services.Ctx, Sid("a1"));
        var agent = new ReactLoopAgent(
            services.Ctx,
            session.Id,
            options,
            session,
            services.Projections,
            new AgentLoopConfig(),
            services.Llm,
            new SystemPrompt(services.Ctx, new SystemPromptConfig()));
        return new DriverStack(services.Ctx, agent, session, services.Llm);
    }

    /// <summary>日志里所有回合结束事件。</summary>
    /// <param name="session">会话。</param>
    /// <returns>这些事件。</returns>
    private static List<TurnEndEvent> Endings(Session session) =>
        [.. session.SnapshotEvents().OfType<TurnEndEvent>()];

    /// <summary>日志里所有用户消息的文本。</summary>
    /// <param name="session">会话。</param>
    /// <returns>按落盘顺序的文本。</returns>
    private static List<string> UserTexts(Session session) =>
        [.. session.SnapshotEvents().OfType<UserMessageEvent>()
            .Select(entry => entry.Message.Content is [TextBlock { Text: var text }] ? text : "<非文本>")];

    /// <summary>上游 <c>agent/request</c> 监听器「<c>...await next()</c> 再补 provider/model」的等价物。</summary>
    /// <param name="stack">那一套。</param>
    private static void InstallModelSupplier(DriverStack stack) =>
        _ = stack.Ctx.On(AgentEventNames.Request, args => SupplyModelAsync(args));

    /// <summary>放过内层瀑布，再交回带 provider/model 的提议。</summary>
    /// <param name="args">事件参数。</param>
    /// <returns>改写后的调用配置。</returns>
    private static async Task<object?> SupplyModelAsync(object?[] args)
    {
        _ = Assert.IsType<AgentRequestPayload>(args[0]);
        var next = Assert.IsType<Func<object?>>(args[^1]);
        _ = await AgentEvents.SettleAsync<LlmCallConfig>(next()).ConfigureAwait(false);
        return new LlmCallConfig { Provider = "mock", Model = "mock" };
    }

    /// <summary>
    /// 上游 <c>:429</c>：同一 provider 的第二次注册必须被拒，且原注册不能被顶替。
    /// </summary>
    /// <remarks>
    /// 上游两格：<c>toThrow('already registered')</c>、
    /// <c>listProviders() == [{id:'m1',name:'m1'}]</c>；补格见类头注。
    /// </remarks>
    [Fact]
    public async Task ADuplicateAdapterRegistrationIsRejectedWithoutReplacingTheOriginalRoute()
    {
        var services = await PrepareAsync();
        var first = new ScriptedAdapter("first reply");
        var second = new ScriptedAdapter("second reply");
        _ = services.Llm.RegisterAdapter(["m1"], first);

        var rejected = Assert.Throws<LlmError>(
            () => services.Llm.RegisterAdapter(["m1"], second));
        Assert.Contains("already registered", rejected.Message, StringComparison.Ordinal);

        // 上游 `expect(ctx.llm.listProviders()).toEqual([{ id: 'm1', name: 'm1' }])`。
        Assert.Equal([new LlmProviderInfo("m1", "m1")], services.Llm.ListProviders());
        Assert.Equal(LlmServiceErrorCodes.DuplicateAdapter, rejected.Code);

        // 补格：失败尝试之后，路由仍指向**原**适配器（入口层，不是注册表单元层）。
        var stack = Finish(services, new AgentOptions { Provider = "m1", Model = "m1" });
        stack.Agent.Followup(Message("go"));
        await stack.Agent.WhenIdleAsync();

        var request = Assert.Single(first.Requests);
        Assert.Equal("m1", request.Provider);
        Assert.Equal("m1", request.Model);
        Assert.Empty(second.Requests);
        Assert.Equal(["go"], UserTexts(stack.Session));
        Assert.IsType<CompletedTurnEnd>(Assert.Single(Endings(stack.Session)).Reason);
        Assert.Equal(
            [new TextBlock("first reply")],
            Assert.IsType<AssistantMessage>(
                Assert.Single(stack.Session.SnapshotEvents().OfType<AssistantMessageEvent>()).Message)
                .Content);
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>
    /// 上游 <c>:440</c> 补格：无 provider/model 的代理报错要同时点名
    /// <c>agent/request</c> 瀑布，并以一个平衡的错误回合收口。
    /// </summary>
    [Fact]
    public async Task AModelLessAgentNamesTheRequestWaterfallAndClosesOneBalancedTurn()
    {
        var services = await PrepareAsync();
        var adapter = new ScriptedAdapter("routed");
        _ = services.Llm.RegisterAdapter(["mock"], adapter);
        var stack = Finish(services, new AgentOptions());

        stack.Agent.Followup(Message("go"));
        await stack.Agent.WhenIdleAsync();

        // 上游第一格（既有判据已判）＋第二格（上游没断过的那半）。
        Assert.Empty(adapter.Requests);
        var ending = Assert.IsType<ErrorTurnEnd>(Assert.Single(Endings(stack.Session)).Reason);
        Assert.Contains("has no provider/model", ending.Error.Message, StringComparison.Ordinal);
        Assert.Contains("agent/request", ending.Error.Message, StringComparison.Ordinal);

        // 正对照：这一趟真的开过、也真的关过，只是没走到模型。
        // ⚠️ `BuildRequest` 在「提交用户消息」之前就撞上 provider/model 检查并抛错，
        // 所以这条失败路径上 `user/message` 一条都没有（按实测写形状，不是把期望改宽；
        // 与 T1／T3 的 `['go']` 正好互为对照）。
        Assert.Single(stack.Session.SnapshotEvents().OfType<TurnStartEvent>());
        Assert.Empty(UserTexts(stack.Session));
        Assert.Empty(stack.Session.SnapshotEvents().OfType<AssistantMessageEvent>());
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>
    /// 上游 <c>:456</c> 补格：瀑布补上 model 之后，请求真的发出一趟，
    /// 且回复逐字落到派生历史的末条。
    /// </summary>
    [Fact]
    public async Task TheRequestWaterfallSuppliesTheModelAndTheRoutedReplyReachesTheDerivedHistory()
    {
        var services = await PrepareAsync();
        var adapter = new ScriptedAdapter("routed");
        _ = services.Llm.RegisterAdapter(["mock"], adapter);
        var stack = Finish(services, new AgentOptions());
        InstallModelSupplier(stack);

        stack.Agent.Followup(Message("go"));
        await stack.Agent.WhenIdleAsync();

        // 上游 `expect(adapter.requests).toHaveLength(1)`。
        var request = Assert.Single(adapter.Requests);
        Assert.Equal("mock", request.Provider);
        Assert.Equal("mock", request.Model);

        // 上游 `expect(agent.session.deriveMessages().at(-1)?.content)
        //   .toEqual([{ type: 'text', text: 'routed' }])`。
        var derived = stack.Session.DeriveMessages();
        Assert.Equal(
            [new TextBlock("routed")],
            Assert.IsType<AssistantMessage>(derived[^1]).Content);
        Assert.Equal(["go"], UserTexts(stack.Session));
        Assert.IsType<CompletedTurnEnd>(Assert.Single(Endings(stack.Session)).Reason);
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>固定回复一趟、并在「真的交给适配器那一刻」记下请求。</summary>
    /// <param name="reply">这一趟的文本回复。</param>
    private sealed class ScriptedAdapter(string reply) : LlmAdapter
    {
        /// <summary>它收到的每一次请求。</summary>
        public List<GenerateOptions> Requests { get; } = [];

        /// <inheritdoc />
        public override async IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options)
        {
            lock (Requests)
            {
                Requests.Add(options);
            }

            await foreach (var chunk in Yield(
                new BlockStartChunk(0, "text"),
                new TextDeltaChunk(0, reply),
                new BlockEndChunk(0, new TextBlock(reply)),
                new FinishChunk(StopFinish.Instance)).ConfigureAwait(false))
            {
                yield return chunk;
            }
        }

        /// <summary>把一批 chunk 交出去，不引入额外调度点。</summary>
        /// <param name="chunks">这批 chunk。</param>
        /// <returns>异步流。</returns>
        internal static async IAsyncEnumerable<StreamChunk> Yield(params StreamChunk[] chunks)
        {
            foreach (var chunk in chunks)
            {
                yield return chunk;
            }

            await Task.CompletedTask.ConfigureAwait(false);
        }
    }
}
