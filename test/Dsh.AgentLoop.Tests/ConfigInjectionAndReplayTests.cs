namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;

using PromptService = Dsh.SystemPrompt.SystemPrompt;

/// <summary>
/// 配置驱动的启动注入与会话日志重放（上游 <c>loop.spec.ts</c> 的 <c>:1908</c>／<c>:1941</c>／
/// <c>:1957</c>，三条一比一）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这三条是 <c>loop.spec.ts</c> 最后一段还没在本仓名下落过的判据。</b> 本仓头注里
/// <c>loop.spec.ts</c> 的引用只到 <c>:1515</c>（<c>StepStreamingTests</c>）与
/// <c>:1530</c>–<c>:1665</c>（<c>MaxTokensAnchorTests</c>）；后半段十条一条都没有。
/// 另两族暂不取：A 组 <c>:1759</c>–<c>:1832</c> 全靠 <c>await Promise.resolve()</c>／
/// <c>queueMicrotask</c> 的微任务时序，.NET 上要靠同步点重建，容易写出"绿得有理"的假缝；
/// B 组 <c>:1729</c>／<c>:1861</c>／<c>:1888</c> 分属三个不同机制，凑不成一族。
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复，逐一点名：</b>
/// ① <c>ConfiguredStartupTests.ConfigDrivenCreateUsesAFreshSessionPerRun</c> 头注引的是
/// <c>config-session-id.spec.ts</c>，判的是"每轮重铸 id、配置标签不是身份"，
/// <b>一格拉不到 <c>reasoningEffort</c></b>；<c>ModelSelectionTests</c>／
/// <c>RequestReconstructionTests</c> 判了 effort，但那是"用户中途改档"与"适配器默认物化"，
/// 不是"配置装载时注入的那一档流到请求与请求头"。
/// ② <c>EarlyFactoryTests.CreateAgentUsesTheCallerSuppliedSessionIdAndMeta</c>（<c>:143</c>，
/// 另一个 spec）判的是 <b>调用方 <c>CreateAgentOptions.Meta.Cwd</c></b> 落到活会话头；
/// <c>:1941</c> 要的是 <b><c>ConfiguredAgent.Cwd</c></b> 经 <c>StartConfiguredAgents</c>
/// 那一行 <c>agent.Cwd → SessionCreationMeta</c> 落到<b>配置启动自己新造的</b>会话头。
/// 两条路在 <c>AgentLoop.cs</c> 里根本不是同一处。
/// ③ <c>ResumeLineageAndReloadTests</c> 两条（<c>:1044</c> 等，<c>resume.spec.ts</c>）
/// 把 <c>Session.Create(id, events)</c> 当<b>对照</b>，被测的是 <b>resume 恢复出来的活会话</b>；
/// <c>:1957</c> 反过来把 <c>sessions.create(id, { seed })</c> 当<b>被测</b>，且原历史是
/// 一个带工具调用的完整回合，还多一格"继承前缀逐事件类型相等"。
/// </para>
/// <para>
/// <b>上游盲区／形状差异，逐格写明：</b>
/// ① 上游 <c>MockAdapter</c> 自带 <c>defaultEffort: effort</c>，于是
/// <c>requests[0].reasoningEffort</c> 那一格<b>可能由适配器默认物化</b>而非来自配置；
/// 本仓 <c>RequestProposal</c> 把"来自默认"写成 <c>Config.ReasoningEffort = null</c> 并在
/// <c>AdapterDefaults.ReasoningEffort</c> 标出来，所以 T1 额外判
/// <c>AdapterDefaults?.ReasoningEffort != true</c> 作为本仓补格——<b>两格一起才叫"配置注入"</b>。
/// ② 上游 <c>agent.options.model</c> 对应本仓 <c>ReactLoopAgent.Options.Model</c>；
/// <c>agent.id</c> 与 <c>agent.session.id</c> 都是 <c>SessionId</c>，直接逐位比。
/// ③ 上游 <c>agent.session.seq</c> 是原会话事件数，本仓 <c>Session.Seq</c> 是
/// <c>SessionLogOffset</c>（值就是 <c>_log.Count</c>），这里用
/// <c>SnapshotEvents().Count</c> 表达同一件事，避免 long→int 的无关转换。
/// ④ 上游 <c>toEqual(deriveMessages())</c> 是深比较，本仓 <c>Message</c> 是 record 且容器字段
/// 引用相等 ⇒ 照 <c>ResumeLineageAndReloadTests.Describe</c> 压到"角色＋逐内容块"一级；
/// 这是测试写法等价物，不是产品差异。
/// ⑤ 本仓没有插件装载层（<c>C264</c>），夹具照 <c>ConfiguredStartupTests</c> 直接
/// <c>new AgentLoop(...)</c> 再轮询注册表，观察面与上游 <c>ctx.plugin(AgentLoop, config)</c> 一致。
/// ⑥ 上游 <c>MockAdapter</c> 构造时的 <c>efforts</c>／<c>defaultEffort</c> 在本仓由
/// <c>ResolveModelAsync</c> 返回的 <c>LlmModelReasoningInfo</c> 承担；不声明它，
/// <c>LlmRuntime.ResolveCallWithInfo</c> 会抛 <c>UNSUPPORTED_REASONING_EFFORT</c>，
/// 请求根本到不了适配器（第一次试跑就红在这里）。
/// ⑦ 上游 <c>waitForIdle</c> 在配置启动这条路上<b>不能</b>照抄成"先订阅 idle 状态边"：
/// 代理发布进注册表时自己广播一次 idle，那个初始边会让等待立即返回而请求尚未派发。
/// T1 改成有界地等<b>请求真的交到适配器</b>再等回合收口，两个同步点都是真实后果。
/// </para>
/// <para>
/// <b>⚠️ 补格（上游没判的那一半）：</b> T2 上游只有一格 <c>toBe('/work/project')</c>，
/// 一个"不管配置给没给都塞同一个默认 cwd"的实现会绿；T2 在<b>同一次装载</b>里放第二条
/// 不带 cwd 的配置作正对照，判它的头<b>没有</b> cwd。T3 上游三格都只描述重放会话，
/// 没有一格钉"只补了一条边界"；补一格 <c>原事件数 + 1</c>，缺补或多补都红。
/// </para>
/// </remarks>
public sealed class ConfigInjectionAndReplayTests
{
    private static SessionId Sid(string value) => new(value);

    private static UserMessage Message(string text) =>
        Messages.CreateUserMessage([new TextBlock(text)]);

    private static AgentOptions Mock => new() { Provider = "mock", Model = "mock" };

    /// <summary>配置启动装好的那一套。</summary>
    /// <param name="Ctx">上下文。</param>
    /// <param name="Loop">配置驱动的工厂。</param>
    /// <param name="Agents">代理注册表。</param>
    /// <param name="Sessions">会话存储。</param>
    /// <param name="Adapter">记录请求的假适配器。</param>
    private sealed record StartupStack(
        Context Ctx,
        AgentLoop Loop,
        AgentRegistry Agents,
        SessionStore Sessions,
        RecordingAdapter Adapter);

    /// <summary>真回合那一套（供 seed 重放取历史）。</summary>
    /// <param name="Ctx">上下文。</param>
    /// <param name="Agent">驱动器。</param>
    /// <param name="Session">它驱动的活会话。</param>
    /// <param name="Sessions">同一份会话存储。</param>
    /// <param name="Tools">工具运行时。</param>
    /// <param name="Adapter">脚本化适配器。</param>
    private sealed record ReplayStack(
        Context Ctx,
        ReactLoopAgent Agent,
        Session Session,
        SessionStore Sessions,
        ToolRuntime Tools,
        ScriptedAdapter Adapter);

    /// <summary>上游 <c>loop.spec.ts:1908</c>：配置启动的代理带着那一档 effort 活在请求与请求头上。</summary>
    /// <remarks>
    /// <b>七格逐字照抄：</b> <c>expect(agent).toBeDefined()</c>、
    /// <c>expect(agent.id).toBe(agent.session.id)</c>、
    /// <c>expect(agent.id).toMatch(/^config-agent-session-/)</c>、
    /// <c>expect(agent.options.model).toBe('mock')</c>、
    /// <c>expect(adapter.requests).toHaveLength(1)</c>、
    /// <c>expect(adapter.requests[0]?.reasoningEffort).toBe(effort)</c>、
    /// <c>expect(header?.type === 'request/header' &amp;&amp; header.data.header.config.reasoningEffort).toBe(effort)</c>。
    /// <b>两个观察面缺一不可</b>：只判请求，一个"头里漏记但请求凑巧带了"的实现全绿；
    /// 只判头，一个"头记对了却没交给适配器"的实现全绿（§253 的接缝教训）。
    /// </remarks>
    [Fact]
    public async Task CreatesConfiguredAgentsWithTheirEffortOnBothRequestAndHeader()
    {
        var effort = new ReasoningEffortId("high");
        var adapter = new RecordingAdapter(true, "from config");
        var stack = await StartConfiguredAsync(
            [new ConfiguredAgent
            {
                ConfigId = "config-agent",
                Options = new AgentOptions
                {
                    Provider = "mock",
                    Model = "mock",
                    ReasoningEffort = effort,
                },
            }],
            adapter);

        var published = await Eventually(() => stack.Agents.List().FirstOrDefault());
        Assert.NotNull(published);
        var agent = Assert.IsType<ReactLoopAgent>(published);
        Assert.Equal(agent.Id, agent.Session.Id);
        Assert.Matches(
            new System.Text.RegularExpressions.Regex("^config-agent-session-"),
            agent.Session.Id.Value);
        Assert.Equal("mock", agent.Options.Model);

        // 上游 `send(agent, 'hi')` ＋ `waitForIdle`。⚠️ 这里**不能**用"先订阅 AgentStatus.Idle
        // 再 Followup"那套：配置启动把代理发布进注册表时自己也会广播一次 idle，那个初始边
        // 会让等待立即返回，而此刻模型请求还没派发（判据就在"请求为空"上红）。
        // 按 §253 的口径改成等**真实后果**：先有界地等请求真的交到适配器，再等回合收口。
        agent.Followup(Message("hi"));
        await Eventually(() => adapter.Requests.Count >= 1 ? adapter : null);
        await Promptly(agent.WhenIdleAsync());

        Assert.Single(adapter.Requests);
        Assert.Equal(effort, adapter.Requests[0].ReasoningEffort);

        var header = Assert.Single(agent.Session.SnapshotEvents().OfType<RequestHeaderEvent>());
        Assert.Equal(effort, header.Header.Config.ReasoningEffort);

        // 本仓补格：这一档必须来自配置，不是适配器默认物化出来的（见类头注 ①）。
        Assert.False(header.Header.AdapterDefaults?.ReasoningEffort ?? false);

        await stack.Loop.DisposeAsync();
        await stack.Ctx.Fiber.DisposeAsync();
    }

    /// <summary>上游 <c>loop.spec.ts:1941</c>：配置里的 cwd 落到新造会话的头上。</summary>
    /// <remarks>
    /// <b>上游一格：</b> <c>expect(agent.session.header.cwd).toBe('/work/project')</c>。
    /// <b>补的正对照：</b> 同一次装载里另放一条不给 cwd 的配置，判它头上的 cwd 为空；
    /// 没有这一格，"无条件把配置标签或某个默认值当 cwd 写进头"的实现全绿。
    /// </remarks>
    [Fact]
    public async Task AttachesConfiguredCwdToTheFreshSessionHeader()
    {
        var adapter = new RecordingAdapter(false, "ok");
        var stack = await StartConfiguredAsync(
            [
                new ConfiguredAgent { ConfigId = "with-cwd", Cwd = "/work/project", Options = Mock },
                new ConfiguredAgent { ConfigId = "without-cwd", Options = Mock },
            ],
            adapter);

        var withCwd = await Eventually(() => stack.Agents.List()
            .FirstOrDefault(entry => entry.Id.Value.StartsWith("with-cwd-session-", StringComparison.Ordinal)));
        var withoutCwd = await Eventually(() => stack.Agents.List()
            .FirstOrDefault(entry => entry.Id.Value.StartsWith("without-cwd-session-", StringComparison.Ordinal)));

        Assert.Equal(
            "/work/project",
            Assert.IsType<ReactLoopAgent>(withCwd).Session.Header.Cwd);
        Assert.Null(Assert.IsType<ReactLoopAgent>(withoutCwd).Session.Header.Cwd);

        await stack.Loop.DisposeAsync();
        await stack.Ctx.Fiber.DisposeAsync();
    }

    /// <summary>上游 <c>loop.spec.ts:1957</c>：把一份活会话日志当种子造 replay，派生历史一模一样。</summary>
    /// <remarks>
    /// <b>上游三格逐字照抄：</b>
    /// <c>expect(replayed.deriveMessages()).toEqual(agent.session.deriveMessages())</c>、
    /// <c>expect(replayed.snapshotEvents().slice(0, agent.session.seq).map(e =&gt; e.type)).toEqual(
    /// agent.session.snapshotEvents().map(e =&gt; e.type))</c>、
    /// <c>expect(replayed.snapshotEvents().at(-1)?.type).toBe('session/end-seed')</c>。
    /// <b>原历史照上游跑一个带工具调用的完整回合</b>（<c>toolCallResponse</c> ＋
    /// <c>textResponse</c>），不是只有一条文本的简单回合——派生要同时照顾
    /// <c>tool/call</c> 与 <c>tool/result</c> 那一段。
    /// </remarks>
    [Fact]
    public async Task ReplaysASessionLogIntoAnIdenticalDerivedHistory()
    {
        var stack = await StartReplayAsync();
        RegisterEcho(stack, () => { });
        await SendAsync(stack, "run");

        var original = stack.Session.SnapshotEvents();
        var originalTypes = original.Select(entry => entry.Type).ToArray();
        Assert.Contains(SessionEventTypes.ToolCall, originalTypes);
        Assert.Contains(SessionEventTypes.ToolResult, originalTypes);

        // 上游 `ctx.sessions.create(SessionId('replayed'), { seed: [...snapshotEvents()] })`：
        // 本仓走 SessionStore.Create 的 Seed 选项，而不是 Session.Create 静态工厂——
        // 前者才是上游那个"存储里新造一条会话"的动作。
        var replayed = stack.Sessions.Create(
            id: Sid("replayed"),
            options: new CreateSessionOptions { Seed = original });

        Assert.Equal(
            stack.Session.DeriveMessages().Select(Describe),
            replayed.DeriveMessages().Select(Describe));

        var replayedEvents = replayed.SnapshotEvents();
        Assert.Equal(
            originalTypes,
            replayedEvents.Take(originalTypes.Length).Select(entry => entry.Type).ToArray());
        Assert.Equal(SessionEventTypes.SessionEndSeed, replayedEvents[^1].Type);

        // 补格：只补了一条边界。少了它，"补两条 end-seed"或"漏补"都能让上面两格全绿。
        Assert.Equal(originalTypes.Length + 1, replayedEvents.Count);

        await stack.Ctx.Fiber.DisposeAsync();
    }

    // ── 夹具 ────────────────────────────────────────────────────────────────

    /// <summary>装一个配置驱动的工厂（<c>C264</c>：没有插件装载层，直接构造）。</summary>
    /// <param name="startup">启动配置。</param>
    /// <param name="adapter">记录请求的假适配器。</param>
    /// <returns>装好的栈。</returns>
    private static async Task<StartupStack> StartConfiguredAsync(
        IReadOnlyList<ConfiguredAgent> startup,
        RecordingAdapter adapter)
    {
        var ctx = new Context();
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
        await ctx.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();
        await ctx.Plugin(AgentRegistry.Plugin).AwaitAsync();

        var sessions = Assert.IsType<SessionStore>(ctx.Get<SessionStore>(SessionStore.ServiceName));
        var projections = Assert.IsType<SessionProjectionRegistry>(
            ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName));
        var agents = Assert.IsType<AgentRegistry>(ctx.Get<AgentRegistry>(AgentRegistry.ServiceName));

        // 不在这里注册 InboxProjectionUnit / TurnBoundaryProjectionUnit：AgentLoop 构造函数
        // 自己的 transactions effect 会注册并在卸载时撤掉，重复注册会让事件被应用两遍。
        var llm = new LlmRuntime(ctx);
        _ = llm.RegisterAdapter(["mock"], adapter);

        var prompt = new PromptService(ctx, new SystemPromptConfig());
        var loop = new AgentLoop(
            ctx,
            new AgentLoopConfig { Agents = startup },
            sessions,
            agents,
            projections,
            llm,
            prompt);

        return new StartupStack(ctx, loop, agents, sessions, adapter);
    }

    /// <summary>装一个能跑工具回合的驱动器与同一份会话存储。</summary>
    /// <returns>装好的栈。</returns>
    private static async Task<ReplayStack> StartReplayAsync()
    {
        var ctx = new Context();
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
        await ctx.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();
        var store = Assert.IsType<SessionStore>(ctx.Get<SessionStore>(SessionStore.ServiceName));
        var projections = Assert.IsType<SessionProjectionRegistry>(
            ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName));
        _ = projections.Register(InboxProjectionUnit.Instance);
        _ = projections.Register(TurnBoundaryProjectionUnit.Instance);

        var prompt = new PromptService(ctx, new SystemPromptConfig());
        await ctx.Plugin(ToolRuntime.Plugin).AwaitAsync();
        var tools = Assert.IsType<ToolRuntime>(ctx.Get<ToolRuntime>(ToolRuntime.ServiceName));

        // 上游 MockAdapter([toolCallResponse('c1','echo',{text:'x'}), textResponse('done')])。
        var adapter = new ScriptedAdapter(
        [
            Chunks(
                new ToolCallDeltaChunk(0, new ToolCallId("c1"), "echo", """{"text":"x"}"""),
                new BlockEndChunk(0, new ToolCallBlock(new ToolCallId("c1"), "echo", """{"text":"x"}""")),
                new FinishChunk(ToolCallsFinish.Instance)),
            Chunks(new TextDeltaChunk(0, "done"), new FinishChunk(StopFinish.Instance)),
        ]);
        var llm = new LlmRuntime(ctx);
        _ = llm.RegisterAdapter(["mock"], adapter);

        var session = store.Create(id: Sid("a1"));
        var agent = new ReactLoopAgent(
            ctx,
            session.Id,
            Mock,
            session,
            projections,
            new AgentLoopConfig(),
            llm,
            prompt);

        return new ReplayStack(ctx, agent, session, store, tools, adapter);
    }

    /// <summary>唤醒一次并等它收敛。</summary>
    /// <param name="stack">那一套。</param>
    /// <param name="text">这一趟说的话。</param>
    private static async Task SendAsync(ReplayStack stack, string text)
    {
        stack.Agent.Followup(Message(text));
        await stack.Agent.WhenIdleAsync();
    }

    /// <summary>注册上游那个 <c>echo</c> 工具。</summary>
    /// <param name="stack">那一套。</param>
    /// <param name="onExecute">执行时的回调。</param>
    private static void RegisterEcho(ReplayStack stack, Action onExecute) =>
        _ = stack.Tools.Register(
            DefineTool.Create(new DefineToolOptions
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
                    onExecute();
                    return Task.FromResult<object?>("should not run");
                },
            }),
            stack.Ctx);

    /// <summary>一条消息的可读描述：角色＋逐内容块（上游 <c>toEqual</c> 的逐字段等价物）。</summary>
    /// <param name="message">消息。</param>
    /// <returns>描述串。</returns>
    private static string Describe(Message message) =>
        message.Role + ":" + string.Join("+", message.Content.Select(Block));

    /// <summary>一个内容块的可读描述。</summary>
    /// <param name="block">内容块。</param>
    /// <returns>描述串。</returns>
    private static string Block(ContentBlock block) => block switch
    {
        TextBlock text => "text(" + text.Text + ")",
        ReasoningBlock reasoning => "reasoning(" + reasoning.Text + ")",
        _ => block.Type,
    };

    /// <summary>给定一批 chunk，逐字照上游 <c>MockAdapter</c> 的一趟流。</summary>
    /// <param name="chunks">这一趟的 chunk。</param>
    /// <returns>适配器脚本的一趟。</returns>
    private static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> Chunks(
        params StreamChunk[] chunks) =>
        _ => ScriptedAdapter.Yield(chunks);

    /// <summary>有界地等一个条件成立（上游 <c>expect.poll</c>）。</summary>
    /// <typeparam name="T">探测结果类型。</typeparam>
    /// <param name="probe">探测函数。</param>
    /// <returns>第一次成立的值。</returns>
    private static async Task<T> Eventually<T>(Func<T?> probe)
        where T : class
    {
        for (var attempt = 0; attempt < 500; attempt++)
        {
            if (probe() is { } value)
            {
                return value;
            }

            await Task.Delay(10);
        }

        throw new TimeoutException("condition did not hold within 5s");
    }

    /// <summary>有界等待：超时立即抛，绝不挂住整份报数。</summary>
    /// <param name="task">要等的任务。</param>
    private static async Task Promptly(Task task)
    {
        var winner = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(5))).ConfigureAwait(false);
        if (!ReferenceEquals(winner, task))
        {
            throw new TimeoutException("agent did not return to idle within 5s");
        }

        await task.ConfigureAwait(false);
    }

    /// <summary>立刻说一句话然后正常收尾、并把每次请求记下来的假适配器。</summary>
    /// <remarks>
    /// <b><paramref name="declareEffort"/> 不是装饰。</b> 上游 <c>:1909</c>–<c>:1913</c> 的
    /// <c>MockAdapter</c> 显式带了 <c>efforts: [{ id: effort, name: 'High' }], defaultEffort: effort</c>；
    /// 本仓 <c>LlmRuntime.ResolveCallWithInfo</c> 在"适配器没声明 reasoning、配置却给了 effort"时
    /// 直接抛 <c>UNSUPPORTED_REASONING_EFFORT</c>，请求根本到不了 <c>StreamAsync</c>。
    /// 于是这一格是上游夹具声明的等价物，不是额外添的自由度。
    /// </remarks>
    private sealed class RecordingAdapter(bool declareEffort, params string[] replies) : LlmAdapter
    {
        private int _index;

        /// <summary>它收到的每一次请求（记录点在真的派发那一刻）。</summary>
        public List<GenerateOptions> Requests { get; } = [];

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
                Reasoning = declareEffort
                    ? new LlmModelReasoningInfo(
                        [new LlmReasoningEffortInfo(new ReasoningEffortId("high"), "High")],
                        new ReasoningEffortId("high"))
                    : null,
            });

        /// <inheritdoc />
        public override async IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options)
        {
            lock (Requests)
            {
                Requests.Add(options);
            }

            var index = Interlocked.Increment(ref _index) - 1;
            var text = replies.Length == 0 ? "ok" : replies[Math.Min(index, replies.Length - 1)];
            yield return new TextDeltaChunk(0, text);
            yield return new FinishChunk(StopFinish.Instance);
            await Task.CompletedTask.ConfigureAwait(false);
        }
    }

    /// <summary>逐次消费脚本的适配器（与 <c>MaxTokensAnchorTests.ScriptedAdapter</c> 同形，独立一份）。</summary>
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
