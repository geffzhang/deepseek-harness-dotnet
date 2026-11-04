namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Persistence;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;

using PromptService = Dsh.SystemPrompt.SystemPrompt;

/// <summary>
/// 配置驱动的启动：创建、按精确身份恢复、延后恢复、以及它们的四种失败形态
/// （上游 <c>agent-loop/index.ts</c> 构造函数末尾那段 <c>for (… of this.config.agents)</c>
/// 与 <c>restoreOrCreateConfigured</c> / <c>waitForDrainingConfiguredIdentity</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一段判的是"装载完之后世界长什么样"，不是某个函数的返回。</b> 上游那十三条
/// 全部经 <c>ctx.plugin(AgentLoop, config)</c> 观察：谁被发布、谁被咽下、日志里出现了哪一句。
/// 本仓没有插件装载层（<c>C264</c>），于是夹具直接 <c>new AgentLoop(...)</c> 再轮询注册表——
/// 观察面一样，只是"装载"这个动词由构造函数承担。
/// </para>
/// <para>
/// <b>后端是内存替身，不是真 JSONL。</b> 上游用真后端 ＋ <c>vi.spyOn</c> 打断 <c>open</c>；
/// 本仓的 <c>JsonlSessionPersistence</c> 是 <c>sealed</c>，打断不了。判据要的只是三件事——
/// 同一份存储被两次装载共用、打开能失败、打开能挂住——<see cref="FakePersistence"/> 全给得了，
/// 而真后端自己的语义在 <c>Dsh.Session.Persistence.Jsonl.Tests</c> 里判过（<c>C362</c>）。
/// </para>
/// <para>
/// <b>"等 idle"必须先挂监听器再入队。</b> 上游的 <c>waitForIdle</c> 写在 <c>followup</c>
/// 之后也能过，是因为那边的回合至少要让出一次微任务；本仓的假适配器可以同步跑完，
/// 于是"先入队后订阅"会漏掉那条边——判据会挂住（挂住不是红）。
/// </para>
/// </remarks>
public sealed class ConfiguredStartupTests
{
    private static AgentOptions Mock => new() { Provider = "mock", Model = "mock" };

    /// <summary>一条"按精确身份、没有 resume"的配置项。</summary>
    private static ConfiguredAgent Exact(string configId, string sessionId, string? cwd = null) => new()
    {
        ConfigId = configId,
        SessionId = new SessionId(sessionId),
        Cwd = cwd,
        Options = Mock,
    };

    /// <summary>一条"延后恢复"的配置项。</summary>
    private static ConfiguredAgent Resume(string configId, string resumeId) => new()
    {
        ConfigId = configId,
        ResumeSessionId = new SessionId(resumeId),
        Options = Mock,
    };

    /// <summary>一条"铸造 id"的配置项（既没有 sessionId 也没有 resumeSessionId）。</summary>
    private static ConfiguredAgent Fresh(string configId) => new() { ConfigId = configId, Options = Mock };

    // ── 判据 ────────────────────────────────────────────────────────────────

    /// <summary>
    /// 精确身份在一个"只重装 AgentLoop"的重载里被恢复（上游 <c>config-session-id.spec.ts:131</c>）。
    /// </summary>
    /// <remarks>
    /// <b>判的是"第二次装载读到的是第一次写下的那段历史"。</b> 两个断言各管一半：
    /// 派生历史里有 <c>remember me</c>（恢复而不是新建），落盘的 <c>turn/start</c> 恰好两条
    /// （第二轮的那次追写进了同一份日志，而不是开了一个新会话）。一个把 <c>sessionId</c>
    /// 当"每次都要新建"的实现会在第一半红，一个"恢复了但写回别的 id"的实现会在第二半红。
    /// </remarks>
    [Fact]
    public async Task RestoresAMaterializedExactIdAcrossAnAgentLoopOnlyReload()
    {
        var stack = await StartAsync(
            [Exact("main", "config-exact-reload")],
            persistence: true,
            adapter: new TextAdapter("first", "second"));

        var first = await Eventually(() => stack.Agents.Get(Sid("config-exact-reload")));
        var idle = ArmIdle(stack.Ctx, first);
        first.Followup(Messages.CreateUserMessage([new TextBlock("remember me")]));
        await idle;
        await stack.Loop.DisposeAsync();

        // 第二份工厂：同一个上下文、同一个后端，只有提示词作用域是新的。
        var secondLoop = Reload(stack, Exact("main", "config-exact-reload"));
        var second = await Eventually(() => stack.Agents.Get(Sid("config-exact-reload")));
        Assert.Contains("remember me", RenderedText(second.Session), StringComparison.Ordinal);

        var secondIdle = ArmIdle(stack.Ctx, second);
        second.Followup(Messages.CreateUserMessage([new TextBlock("continue")]));
        await secondIdle;
        await stack.Backend!.FlushAsync();
        var stored = await ReadStoredEventsAsync(stack.Ctx, Sid("config-exact-reload"));
        Assert.Equal(2, stored.Count(@event => @event is TurnStartEvent));

        await secondLoop.DisposeAsync();
    }

    /// <summary>
    /// 重载撞上一个还在收干的同 id 生命周期时会先等它排空（上游 <c>:160</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>三格是契约：</b> 排干期间新城员<b>不许</b>出现（<c>Same(first)</c>）、失败<b>一条都没有</b>、
    /// 排干之后新城员出现而且带着旧历史。"等"这件事只有一个可观察的后果——旧条目还在时
    /// 新装载不发布。
    /// </para>
    /// <para>
    /// <b>那道闸门必须真的挂住清理。</b> 用"立刻跑完"的清理时，等待那一段退化成
    /// 两个条目先后消失（任何顺序都成立）；这半句在 §238 的 M6 上已经吃过一次。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task WaitsForADrainingExactIdLifecycleDuringAnOverlappingReload()
    {
        var stack = await StartAsync(
            [Exact("main", "config-exact-overlap")],
            persistence: true,
            adapter: new TextAdapter("saved"));

        var first = await Eventually(() => stack.Agents.Get(Sid("config-exact-overlap")));
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = first.Ctx.Effect(
            () => new Effect.Disposer(() => new ValueTask(HoldAsync(gate, started))),
            "test.slow-cleanup");

        var failures = new List<object?>();
        _ = stack.Ctx.On(AgentLoopEventNames.ConfigStartFailed, args =>
        {
            failures.Add(((ConfigStartFailedPayload)args[0]!).Error);
            return null;
        });

        var idle = ArmIdle(stack.Ctx, first);
        first.Followup(Messages.CreateUserMessage([new TextBlock("persist before replacement")]));
        await idle;
        await stack.Backend!.FlushAsync();

        var disposal = stack.Loop.DisposeAsync().AsTask();
        await Promptly(started.Task);

        var secondLoop = Reload(stack, Exact("main", "config-exact-overlap"));
        await Task.Delay(50);
        Assert.Same(first, stack.Agents.Get(Sid("config-exact-overlap")));
        Assert.Empty(failures);

        gate.TrySetResult();
        await Promptly(disposal);

        var second = await Eventually(() => stack.Agents.Get(Sid("config-exact-overlap")));
        Assert.NotSame(first, second);
        Assert.Contains("persist before replacement", RenderedText(second.Session), StringComparison.Ordinal);
        Assert.Empty(failures);

        await secondLoop.DisposeAsync();
    }

    /// <summary>
    /// 重载在旧生命周期还在收干时就被取消：什么都不许发布（上游 <c>:207</c>）。
    /// </summary>
    /// <remarks>
    /// <b>它判的是"等"的另一半：等的东西被撤掉之后不许补做。</b> 能红的是三格：
    /// 排干期间旧条目还在、取消之后<b>仍然</b>只有旧条目、排干完成后新城员<b>没有</b>出现
    /// （出现说明那道等待在取消之后还活着）。
    /// </remarks>
    [Fact]
    public async Task CancelsAnExactIdReloadWhileThePriorLifecycleIsStillDraining()
    {
        var stack = await StartAsync(
            [Exact("main", "config-exact-cancel")],
            persistence: true,
            adapter: new TextAdapter("saved"));

        var first = await Eventually(() => stack.Agents.Get(Sid("config-exact-cancel")));
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = first.Ctx.Effect(
            () => new Effect.Disposer(() => new ValueTask(HoldAsync(gate, started))),
            "test.slow-cleanup");

        first.Inject(Messages.CreateUserMessage([new TextBlock("persist before cancellation")]));
        await stack.Backend!.FlushAsync();

        var disposal = stack.Loop.DisposeAsync().AsTask();
        await Promptly(started.Task);

        var secondLoop = Reload(stack, Exact("main", "config-exact-cancel"));
        await secondLoop.DisposeAsync();
        Assert.Same(first, stack.Agents.Get(Sid("config-exact-cancel")));

        gate.TrySetResult();
        await Promptly(disposal);
        Assert.Null(stack.Agents.Get(Sid("config-exact-cancel")));
    }

    /// <summary>
    /// 没有持久化后端时的一次创建失败被咽下并上报（上游 <c>:242</c>）。
    /// </summary>
    /// <remarks>
    /// <b>失败点选在 <c>cwd</c> 上，因为它是最早的、且在"纯创建"这条路上。</b>
    /// 相对路径在会话头校验里就被拒（<c>session header cwd must be an absolute path</c>），
    /// 于是这条判据能同时钉住三格：事件带上了那个错、注册表里一个都没有、日志里出现
    /// <c>config-driven restore</c> 这句——**"纯创建"这条路报的也是 <c>restore</c>**
    /// （上游那个动作名是按"配置启动"取的，不是按分支取的）。
    /// </remarks>
    [Fact]
    public async Task ContainsAConfiguredFreshCreateFailureWithoutPersistence()
    {
        var warnings = new WarningSink();
        var failures = new List<object?>();
        var stack = await StartAsync(
            [Exact("main", "config-relative-cwd", cwd: "relative")],
            persistence: false,
            configure: ctx =>
            {
                ctx.Logger.AddSink(warnings);
                _ = ctx.On(AgentLoopEventNames.ConfigStartFailed, args =>
                {
                    failures.Add(((ConfigStartFailedPayload)args[0]!).Error);
                    return null;
                });
            });

        await Eventually(() => failures.Count == 1 ? failures : null);
        Assert.Contains(
            "absolute path",
            Assert.IsType<InvalidOperationException>(failures[0]).Message,
            StringComparison.Ordinal);
        Assert.Contains(warnings.Messages, message => message.Contains("config-driven restore", StringComparison.Ordinal));
        Assert.Empty(stack.Agents.List());
        await stack.Loop.DisposeAsync();
    }

    /// <summary>
    /// 精确身份的一次"打开失败"被咽下、上报，而且坏监听器不拖累别人（上游 <c>:263</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>四格：</b> 警告整句逐字（含配置标签、身份、失败原因）、收集器收到那条错、
    /// 同步抛出的监听器记 <c>threw</c>、返回失败任务的监听器记 <c>rejected</c>——两条文案不同，
    /// 所以它们必须是两条判据而不是一条。
    /// </para>
    /// <para>
    /// <b>"打开失败"不等于"没有这个会话"。</b> 把任何失败都读成"不存在"会回落成一次新建，
    /// 于是后端故障被悄悄吞成空会话。判据里的第 1 格（警告）与最后一格（注册表里没有它）
    /// 合起来才排除那个错法。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task ContainsAnExactIdPersistenceOpenFailure()
    {
        var failure = new InvalidOperationException("persistence index failed");
        var warnings = new WarningSink();
        var failures = new List<ConfigStartFailedPayload>();
        var stack = await StartAsync(
            [Exact("main", "config-exact-failure")],
            persistence: false,
            backendFactory: ctx => new FakePersistence(ctx) { OpenFailure = failure },
            configure: ctx =>
            {
                ctx.Logger.AddSink(warnings);
                _ = ctx.On(
                    AgentLoopEventNames.ConfigStartFailed,
                    _ => throw new InvalidOperationException("failure observer failed"));
                _ = ctx.On(
                    AgentLoopEventNames.ConfigStartFailed,
                    _ => Task.FromException(new InvalidOperationException("async failure observer failed")));
                _ = ctx.On(AgentLoopEventNames.ConfigStartFailed, args =>
                {
                    failures.Add((ConfigStartFailedPayload)args[0]!);
                    return null;
                });
            });

        await Eventually(() => warnings.Messages.Any(message => message.Contains(
            "config-driven restore of \"config-exact-failure\" failed: persistence index failed",
            StringComparison.Ordinal))
            ? warnings
            : null);
        var payload = Assert.Single(failures);
        Assert.Equal("config-exact-failure", payload.SessionId.Value);
        Assert.Same(failure, payload.Error);
        Assert.Contains(
            "agent \"main\": config-start-failed listener threw: failure observer failed",
            warnings.Messages);
        await Eventually(() => warnings.Messages.Contains(
            "agent \"main\": config-start-failed listener rejected: async failure observer failed")
            ? warnings
            : null);
        Assert.Null(stack.Agents.Get(Sid("config-exact-failure")));
        await stack.Loop.DisposeAsync();
    }

    /// <summary>
    /// 连"把原因渲染成字符串"都会抛的时候，上报照旧不许把别人拖下水（上游 <c>:299</c>）。
    /// </summary>
    /// <remarks>
    /// <b>三句警告都退成 <c>&lt;unrenderable value&gt;</c>。</b> 上游用一个
    /// <c>Symbol.toPrimitive</c> 会抛的对象；本仓的等价物是一个重写 <see cref="Exception.Message"/>
    /// 并让它抛的异常——两者都只能说明"渲染失败时不许再抛一次"。这条判据的牙齿在
    /// <c>RenderChain</c> 那个 <c>catch</c> 上：删掉它，整条路径会把异常抛回启动收尾。
    /// </remarks>
    [Fact]
    public async Task ContainsStartupAndObserverFailuresWhoseStringCoercionThrows()
    {
        var unrenderable = new UnrenderableValue();
        var warnings = new WarningSink();
        var failures = new List<object?>();
        var stack = await StartAsync(
            [Exact("main", "config-exact-unrenderable")],
            persistence: false,
            backendFactory: ctx => new FakePersistence(ctx) { OpenFailure = unrenderable },
            configure: ctx =>
            {
                ctx.Logger.AddSink(warnings);
                _ = ctx.On(AgentLoopEventNames.ConfigStartFailed, _ => throw unrenderable);
                _ = ctx.On(AgentLoopEventNames.ConfigStartFailed, _ => Task.FromException(unrenderable));
                _ = ctx.On(AgentLoopEventNames.ConfigStartFailed, args =>
                {
                    failures.Add(((ConfigStartFailedPayload)args[0]!).Error);
                    return null;
                });
            });

        await Eventually(() => failures.Count == 1 ? failures : null);
        Assert.Same(unrenderable, Assert.Single(failures));
        Assert.Contains(
            "agent \"main\": config-driven restore of \"config-exact-unrenderable\" failed: <unrenderable value>",
            warnings.Messages);
        Assert.Contains("agent \"main\": config-start-failed listener threw: <unrenderable value>", warnings.Messages);
        await Eventually(() => warnings.Messages.Contains(
            "agent \"main\": config-start-failed listener rejected: <unrenderable value>")
            ? warnings
            : null);
        await stack.Loop.DisposeAsync();
    }

    /// <summary>
    /// 拆解开始时还挂着的"打开"，之后再结算也只是一次安静的收尾（上游 <c>:335</c> 两行）。
    /// </summary>
    /// <param name="outcome">挂住的那次打开最后是成功还是失败。</param>
    /// <remarks>
    /// <para>
    /// <b>两行各钉一件事。</b> <c>resolve</c>：一个迟到的句柄必须被<b>关掉</b>（不关就是泄漏，
    /// 而且它占着写所有权）；<c>reject</c>：迟到的失败必须被<b>咽掉</b>（不咽就是一个未观察的
    /// 异常）。两行共同的第三格是"没有代理、没有失败上报、没有警告"。
    /// </para>
    /// <para>
    /// <b>为什么两行要分开。</b> "关掉"与"咽掉"是两个不同的出口，只写了其中一边的实现
    /// 会在另一行上红。
    /// </para>
    /// </remarks>
    [Theory]
    [InlineData("resolve")]
    [InlineData("reject")]
    public async Task AbandonsAnExactIdOpenThatLaterSettlesWhenDisposalStarts(string outcome)
    {
        var opening = new TaskCompletionSource<ISessionHandle>(TaskCreationOptions.RunContinuationsAsynchronously);
        FakePersistence? backend = null;
        var warnings = new WarningSink();
        var failures = new List<object?>();
        var stack = await StartAsync(
            [Exact("main", "config-exact-dispose")],
            persistence: false,
            backendFactory: ctx => backend = new FakePersistence(ctx) { OpenGate = opening },
            configure: ctx =>
            {
                ctx.Logger.AddSink(warnings);
                _ = ctx.On(AgentLoopEventNames.ConfigStartFailed, args =>
                {
                    failures.Add(((ConfigStartFailedPayload)args[0]!).Error);
                    return null;
                });
            });

        await stack.Loop.DisposeAsync();

        var handle = backend!.NewHandle(Sid("config-exact-dispose"), SessionAccess.Write);
        if (outcome == "resolve")
        {
            opening.TrySetResult(handle);
            await Eventually(() => handle.Closed ? handle : null);
        }
        else
        {
            opening.TrySetException(new InvalidOperationException("startup cancelled by teardown"));
            await Task.Delay(20);
        }

        Assert.Null(stack.Agents.Get(Sid("config-exact-dispose")));
        Assert.Empty(failures);
        Assert.Empty(warnings.Messages);
    }

    /// <summary>
    /// 延后恢复挂在工厂自己的账上：工厂拆了，它也不会在后端出现之后偷偷发布（上游 <c>:369</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>上游判的是效果树的形状</b>（<c>loopFiber.getEffects()</c> 里 <c>agentLoop.resume(main)</c>
    /// 下面挂着 <c>ctx.plugin()</c> 子项）。本仓没有效果树枚举（<c>C363</c>），于是改判那条形状
    /// <b>唯一</b>的可观察后果：一个已经拆掉的工厂，在它等的后端终于出现之后<b>仍然</b>什么都不发布。
    /// 把 resume 那条 effect 漏掉不登记，这条就会红——子 fiber 会活下来、后端一到就恢复。
    /// </para>
    /// <para>
    /// <b>后端刻意在工厂之后才挂。</b> 配置先于后端装载是常态，所以延后恢复不是可选的优化。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task DisposingTheLoopTearsDownTheDeferredResumeBeforeTheBackendArrives()
    {
        var stack = await StartAsync([Resume("main", "deferred")], persistence: false, adapter: new TextAdapter("x"));

        await stack.Loop.DisposeAsync();
        _ = new FakePersistence(stack.Ctx);

        await Task.Delay(50);
        Assert.Empty(stack.Agents.List());
    }

    /// <summary>
    /// 铸造出来的会话 id 每次运行都是新的，而且<b>永远不注册</b>在配置标签上（上游 <c>:388</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>两轮跑各自一个上下文，第二轮的 id 必须与第一轮不同。</b> 一个固定成
    /// <c>${id}-session</c> 的实现会在同一份存储上撞"already exists"——那正是上游注释里说的
    /// "restart-safe"。
    /// </para>
    /// <para>
    /// <b>另两格：</b> 代理 id 等于会话 id（铸造出来的那个），而 <c>cfg</c> 这个配置标签
    /// 在注册表里<b>查不到</b>——标签不是身份。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task ConfigDrivenCreateUsesAFreshSessionPerRun()
    {
        var pattern = new System.Text.RegularExpressions.Regex("^cfg-session-[0-9a-f-]{36}$");

        var first = await StartAsync([Fresh("cfg")], persistence: true, adapter: new TextAdapter("cfg"));
        var agent1 = await Eventually(() => first.Agents.List().FirstOrDefault());
        Assert.Equal(agent1.Id, agent1.Session.Id);
        Assert.Matches(pattern, agent1.Session.Id.Value);
        Assert.Null(first.Agents.Get(Sid("cfg")));
        var idle = ArmIdle(first.Ctx, agent1);
        agent1.Followup(Messages.CreateUserMessage([new TextBlock("q")]));
        await idle;
        await first.Backend!.FlushAsync();
        Assert.NotEmpty(await ReadStoredEventsAsync(first.Ctx, agent1.Session.Id));
        await first.Loop.DisposeAsync();

        var second = await StartAsync([Fresh("cfg")], persistence: true, adapter: new TextAdapter("cfg2"));
        var agent2 = await Eventually(() => second.Agents.List().FirstOrDefault());
        Assert.Equal(agent2.Id, agent2.Session.Id);
        Assert.Matches(pattern, agent2.Session.Id.Value);
        Assert.NotEqual(agent1.Session.Id, agent2.Session.Id);
        await second.Loop.DisposeAsync();
    }

    /// <summary>
    /// <c>resumeSessionId</c> 接着一份已持久化的历史继续（上游 <c>:436</c>）。
    /// </summary>
    /// <remarks>
    /// <b>三个断言合起来才是"恢复"。</b> 活代理的身份<b>就是</b>那个 resume id（不是铸造的新 id）、
    /// 会话 id 与它一致、派生历史里有上一轮的用户消息。第一格是上游注释里点名的那个错法：
    /// 把 resume 也走成"新造一个 id"。
    /// </remarks>
    [Fact]
    public async Task ConfigDrivenResumeSessionIdContinuesAPersistedSession()
    {
        // 第一轮：正常创建一个已知 id 的代理，跑完一个回合。
        var first = await StartAsync([], persistence: true, adapter: new TextAdapter("first"));
        var handle = await first.Agents.CreateAsync(first.Ctx, new CreateAgentOptions
        {
            SessionId = Sid("sticky-1"),
            AgentOptions = Mock,
        });
        var idle = ArmIdle(first.Ctx, handle.Agent);
        handle.Agent.Followup(Messages.CreateUserMessage([new TextBlock("remember me")]));
        await idle;
        await first.Backend!.FlushAsync();
        await handle.Dispose();
        // 上游这里换的是**一个新的 Context**（`ctx2`）；本仓的"装载"由构造函数承担，
        // 等价物是先把第一份工厂拆掉——工厂槽只有一个（`C358` 记过 `setFactory` 的冲突语义）。
        await first.Loop.DisposeAsync();

        // 第二轮：同一个上下文、同一份后端，配置里写着 resumeSessionId。
        var resumedLoop = Reload(first, Resume("main", "sticky-1"));

        var resumed = await Eventually(() => first.Agents.Get(Sid("sticky-1")));
        Assert.Equal("sticky-1", resumed.Id.Value);
        Assert.Equal("sticky-1", resumed.Session.Id.Value);
        Assert.Contains("remember me", RenderedText(resumed.Session), StringComparison.Ordinal);
        await resumedLoop.DisposeAsync();
    }

    /// <summary>
    /// 恢复一个不存在的会话被咽下：一条警告、没有代理、不崩（上游 <c>:483</c>）。
    /// </summary>
    /// <remarks>
    /// <b>动作名在这里是 <c>resume</c>。</b> 与"精确身份恢复"那一格（<c>restore</c>）是一对：
    /// 把两个动作名写成同一个常量的实现会在这两条里红一条。另一半是
    /// <c>SessionPersistenceNotFoundException</c> 的语义——只有它才允许回落创建，
    /// 而延后恢复这条路本来就没有"回落"可言，所以它就是失败。
    /// </remarks>
    [Fact]
    public async Task ConfigDrivenResumeOfAMissingSessionIsContained()
    {
        var warnings = new WarningSink();
        var stack = await StartAsync(
            [Resume("main", "does-not-exist")],
            persistence: false,
            adapter: new TextAdapter("x"),
            configure: ctx => ctx.Logger.AddSink(warnings));
        _ = new FakePersistence(stack.Ctx);

        await Eventually(() => warnings.Messages.Any(message => message.Contains(
            "config-driven resume of \"does-not-exist\" failed",
            StringComparison.Ordinal))
            ? warnings
            : null);
        Assert.Empty(stack.Agents.List());
        await stack.Loop.DisposeAsync();
    }

    /// <summary>
    /// 工厂拆掉之后的失败报告被静默丢弃（上游 <c>:511</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>它与"迟到的那次打开"是一对，但判的不是同一件事。</b> 那一对判句柄（关掉／咽掉），
    /// 这一条判<b>上报</b>：失败在所有权不活跃之后才落地，于是<b>一条日志都不许留</b>。
    /// 上游注释点的是 "the eventual failure lands with ownership inactive and must be
    /// silently dropped"——正常停机不该在日志里长成一串故障。
    /// </para>
    /// <para>
    /// <b>没有这道闸门时，红的是那条警告</b>（<c>config-driven restore … failed</c>），
    /// 所以这条判据同时钉住"不报"与"不记"。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task SuppressesTheConfiguredRestoreFailureReportOnceTheLoopIsDisposed()
    {
        var opening = new TaskCompletionSource<ISessionHandle>(TaskCreationOptions.RunContinuationsAsynchronously);
        var warnings = new WarningSink();
        var failures = new List<object?>();
        var stack = await StartAsync(
            [Exact("main", "config-disposed-report")],
            persistence: false,
            backendFactory: ctx => new FakePersistence(ctx) { OpenGate = opening },
            configure: ctx =>
            {
                ctx.Logger.AddSink(warnings);
                _ = ctx.On(AgentLoopEventNames.ConfigStartFailed, args =>
                {
                    failures.Add(((ConfigStartFailedPayload)args[0]!).Error);
                    return null;
                });
            });

        var disposal = stack.Loop.DisposeAsync().AsTask();
        opening.TrySetException(new InvalidOperationException("backend failed after teardown began"));
        await Promptly(disposal);
        await Task.Delay(20);

        Assert.Empty(failures);
        Assert.DoesNotContain(warnings.Messages, message => message.Contains("config-driven restore", StringComparison.Ordinal));
    }

    // ── 夹具 ────────────────────────────────────────────────────────────────

    /// <summary>装好的栈。</summary>
    private sealed record Stack(
        Context Ctx,
        AgentLoop Loop,
        SessionStore Sessions,
        AgentRegistry Agents,
        SessionProjectionRegistry Projections,
        LlmRuntime Llm,
        PromptService Prompt,
        FakePersistence? Backend);

    /// <summary>装一整套服务与一份工厂。</summary>
    /// <param name="startup">装载时用的配置代理。</param>
    /// <param name="persistence">是否挂一个内存后端（在工厂之前挂）。</param>
    /// <param name="adapter">模型适配器；省略时用一个"立刻说完"的。</param>
    /// <param name="backendFactory">自己造后端的钩子（要打断 open 的那些用例用它）。</param>
    /// <param name="configure">工厂装载**之前**的挂钩（挂日志去处与事件监听器）。</param>
    /// <returns>装好的栈。</returns>
    private static async Task<Stack> StartAsync(
        IReadOnlyList<ConfiguredAgent> startup,
        bool persistence,
        LlmAdapter? adapter = null,
        Func<Context, FakePersistence>? backendFactory = null,
        Action<Context>? configure = null)
    {
        var ctx = new Context();
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
        await ctx.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();
        await ctx.Plugin(AgentRegistry.Plugin).AwaitAsync();

        var sessions = Assert.IsType<SessionStore>(ctx.Get<SessionStore>(SessionStore.ServiceName));
        var projections = Assert.IsType<SessionProjectionRegistry>(
            ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName));
        var agents = Assert.IsType<AgentRegistry>(ctx.Get<AgentRegistry>(AgentRegistry.ServiceName));

        var llm = new LlmRuntime(ctx);
        _ = llm.RegisterAdapter(["mock"], adapter ?? new TextAdapter("ok"));

        // 只要给了后端钩子就装（`persistence` 只是"用一个默认替身"的开关）：
        // 打断 open 的那几条不需要"默认替身"，但它们**必须**有一个后端在场。
        var backend = persistence || backendFactory is not null
            ? (backendFactory ?? (context => new FakePersistence(context)))(ctx)
            : null;

        configure?.Invoke(ctx);

        var prompt = new PromptService(ctx, new SystemPromptConfig());
        var loop = new AgentLoop(
            ctx,
            new AgentLoopConfig { Agents = startup },
            sessions,
            agents,
            projections,
            llm,
            prompt);

        return new Stack(ctx, loop, sessions, agents, projections, llm, prompt, backend);
    }

    private static SessionId Sid(string raw) => new(raw);

    /// <summary>装第二份工厂：同一个世界，只有提示词作用域是新的。</summary>
    /// <param name="stack">装好的栈（服务与后端都从它借）。</param>
    /// <param name="agents">第二份配置。</param>
    /// <returns>还没拆的第二份工厂。</returns>
    /// <remarks>
    /// <para>
    /// <b>为什么要换一个提示词作用域。</b> 上游那两条重载用例各写一次
    /// <c>ctx.plugin(AgentLoop, config)</c>，两次装载各自拿到一个<b>插件作用域</b>，
    /// 于是 <c>ctx.systemPrompt.variable('provider', …)</c> 落在两个不同的层上。
    /// 本仓没有插件装载层（<c>C264</c>），两次装载共用一个 <see cref="Context"/>，
    /// 变量就撞在同一层上——那是个真错误（重名是配置事故），只是它在这里是**夹具**造成的，
    /// 不是被测代码造成的。{<c>C359</c>} 记过同一件事的另一半：本仓变量的寿命跟着服务。
    /// </para>
    /// <para>
    /// <b>只隔离 <c>systemPrompt</c>，别的不隔离。</b> 第二份工厂必须还能看见同一个
    /// <c>sessionPersistence</c>——"按精确身份恢复"那几条判的正是"同一份存储被两次装载共用"。
    /// 隔离一个服务名之后，其余服务仍沿父链解析。
    /// </para>
    /// </remarks>
    private static AgentLoop Reload(Stack stack, params ConfiguredAgent[] agents)
    {
        var scoped = stack.Ctx.Isolate(PromptService.ServiceName);
        return new AgentLoop(
            scoped,
            new AgentLoopConfig { Agents = agents },
            stack.Sessions,
            stack.Agents,
            stack.Projections,
            stack.Llm,
            new PromptService(scoped, new SystemPromptConfig()));
    }

    /// <summary>派生历史里的可见文本（消息相等性按渲染文本判，见 <c>Fixtures.cs</c> 的理由）。</summary>
    private static string RenderedText(Session session) => string.Join(
        "\n",
        session.DeriveMessages().SelectMany(message => message.Content.OfType<TextBlock>()).Select(block => block.Text));

    /// <summary>有界地等一个条件成立（上游 <c>expect.poll</c>）。</summary>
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

    /// <summary>有界地等一个任务（超时抛，不挂住整份）。</summary>
    private static async Task Promptly(Task task)
    {
        await (await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(5)))).ConfigureAwait(false);
        await task;
    }

    /// <summary>先挂监听器再让调用方入队：返回的任务在代理回到 idle 时完成。</summary>
    /// <param name="ctx">订阅在哪个上下文上（"谁的代理"那层）。</param>
    /// <param name="agent">等的代理。</param>
    /// <returns>idle 边到达时完成。</returns>
    private static Task ArmIdle(Context ctx, IAgent agent)
    {
        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = ctx.On(AgentEventNames.Status, args =>
        {
            var payload = (AgentStatusPayload)args[0]!;
            if (ReferenceEquals(payload.Agent, agent) && payload.Status == AgentStatus.Idle)
            {
                idle.TrySetResult();
            }

            return null;
        });
        return Promptly(idle.Task);
    }

    /// <summary>挂住一次清理：先喊"开始了"，再等闸门（有界，见 §238 的同名夹具）。</summary>
    private static async Task HoldAsync(TaskCompletionSource gate, TaskCompletionSource started)
    {
        started.TrySetResult();
        await Promptly(gate.Task);
    }

    /// <summary>读一个已存储会话的事件（上游那个 <c>readStoredEvents</c>）。</summary>
    private static async Task<IReadOnlyList<SessionEvent>> ReadStoredEventsAsync(Context ctx, SessionId id)
    {
        var persistence = ctx.Get<SessionPersistence>(SessionPersistence.ServiceName)!;
        var handle = await persistence.OpenAsync(id, SessionAccess.Read);
        try
        {
            return (await handle.ReadAsync()).Events;
        }
        finally
        {
            await handle.CloseAsync();
        }
    }

    /// <summary>渲染失败的原因（上游那个"<c>ToPrimitive</c> 会抛"的对象）。</summary>
    /// <remarks>
    /// 上游能把一个**非 Error** 的对象当拒绝原因抛出来；C# 的 <see cref="Task"/> 只能以
    /// <see cref="Exception"/> 失败。等价物是"一个渲染时抛的异常"——判据要的是
    /// <c>RenderChain</c> 的 <c>catch</c>，与那个值的类型无关。
    /// </remarks>
    private sealed class UnrenderableValue : Exception
    {
        /// <inheritdoc />
        public override string Message => throw new InvalidOperationException("coercion escaped");
    }

    /// <summary>立刻说一句话然后正常收尾的假适配器。</summary>
    private sealed class TextAdapter(params string[] replies) : LlmAdapter
    {
        private int _index;

        /// <inheritdoc />
        public override async IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options)
        {
            var index = Interlocked.Increment(ref _index) - 1;
            var text = replies.Length == 0 ? "ok" : replies[Math.Min(index, replies.Length - 1)];
            yield return new TextDeltaChunk(0, text);
            yield return new FinishChunk(StopFinish.Instance);
            await Task.CompletedTask.ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 内存持久化后端（替身上游的真 JSONL 后端 ＋ <c>vi.spyOn</c>）。
    /// </summary>
    /// <remarks>
    /// <b>三件事必须能给：</b> 同一份存储被两次装载共用、<c>OpenAsync</c> 能失败、
    /// <c>OpenAsync</c> 能挂住。真后端三件都不给（<c>sealed</c>），而这三件正是这一片
    /// 要被观察的东西。写所有权、序号、句柄关闭都按接口文档的承诺实现。
    /// </remarks>
    private sealed class FakePersistence : SessionPersistence
    {
        private readonly Dictionary<string, Entry> _sessions = new(StringComparer.Ordinal);
        private readonly Lock _gate = new();

        public FakePersistence(Context ctx)
            : base(ctx)
        {
            // 真后端在自己的 `session/event` 监听里把活事件入队（`JsonlBackend.RouteLiveEvent`
            // → `EnqueueLive`，最后经写句柄落盘）。替身没有写侧通道，于是就地收进那一份内存日志——
            // 否则 `ReadStoredEventsAsync` 永远读到空集，"这一轮真的写进去了"就没人判过。
            _ = ctx.On(SessionStore.EventEvent, args =>
            {
                if (args is [Session session, SessionEvent @event])
                {
                    lock (_gate)
                    {
                        if (_sessions.TryGetValue(session.Id.Value, out var entry))
                        {
                            entry.Events.Add(@event);
                        }
                    }
                }

                return null;
            });
        }

        /// <summary>打开时抛这个（不是 <c>NotFound</c>，所以不许回落创建）。</summary>
        public Exception? OpenFailure { get; init; }

        /// <summary>打开时挂在这个闸门上（拆解要能走掉）。</summary>
        public TaskCompletionSource<ISessionHandle>? OpenGate { get; init; }

        /// <inheritdoc />
        public override Task<ISessionHandle> CreateAsync(
            SessionHeader header,
            SessionLogOffset? inheritedEventCount = null,
            CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (_sessions.ContainsKey(header.Id.Value))
                {
                    throw new SessionAlreadyExistsException(header.Id);
                }

                _sessions[header.Id.Value] = new Entry(header, inheritedEventCount ?? new SessionLogOffset(0));
            }

            return Task.FromResult<ISessionHandle>(NewHandle(header.Id, SessionAccess.Write));
        }

        /// <inheritdoc />
        public override Task<ISessionHandle> OpenAsync(
            SessionId id,
            SessionAccess access,
            CancellationToken cancellationToken = default)
        {
            if (OpenGate is not null)
            {
                return OpenGate.Task;
            }

            if (OpenFailure is not null)
            {
                return Task.FromException<ISessionHandle>(OpenFailure);
            }

            lock (_gate)
            {
                if (!_sessions.ContainsKey(id.Value))
                {
                    return Task.FromException<ISessionHandle>(new SessionPersistenceNotFoundException(id));
                }
            }

            return Task.FromResult<ISessionHandle>(NewHandle(id, access));
        }

        /// <inheritdoc />
        public override Task FlushAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        /// <inheritdoc />
        public override Task<SessionPersistenceSnapshot?> StatAsync(
            SessionId id,
            CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                return Task.FromResult<SessionPersistenceSnapshot?>(
                    _sessions.TryGetValue(id.Value, out var entry)
                        ? new SessionPersistenceSnapshot(
                            entry.Header,
                            new SessionPersistenceRevision(entry.Events.Count.ToString()))
                        : null);
            }
        }

        /// <inheritdoc />
        public override Task<IReadOnlyList<SessionPersistenceSnapshot>> ListAsync(
            CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                IReadOnlyList<SessionPersistenceSnapshot> list = _sessions.Values
                    .Select(entry => new SessionPersistenceSnapshot(
                        entry.Header,
                        new SessionPersistenceRevision(entry.Events.Count.ToString())))
                    .ToList();
                return Task.FromResult(list);
            }
        }

        /// <summary>造一个句柄（判据要拿它观察"迟到的句柄被关掉了"）。</summary>
        /// <param name="id">会话身份。</param>
        /// <param name="access">访问方式。</param>
        /// <returns>句柄。</returns>
        public FakeHandle NewHandle(SessionId id, SessionAccess access)
        {
            lock (_gate)
            {
                var entry = _sessions.TryGetValue(id.Value, out var existing)
                    ? existing
                    : _sessions[id.Value] = new Entry(
                        new SessionHeader
                        {
                            Id = id,
                            CreatedAt = 1_700_000_000_000,
                            Cwd = "/work",
                            IsSeeded = false,
                        },
                        new SessionLogOffset(0));
                return new FakeHandle(this, entry, access);
            }
        }

        internal sealed class Entry(SessionHeader header, SessionLogOffset inherited)
        {
            public SessionHeader Header { get; } = header;

            public SessionLogOffset Inherited { get; } = inherited;

            public List<SessionEvent> Events { get; } = [];
        }

        /// <summary>一条打开通道。</summary>
        public sealed class FakeHandle : ISessionHandle
        {
            private readonly FakePersistence _owner;
            private readonly Entry _entry;

            internal FakeHandle(FakePersistence owner, Entry entry, SessionAccess access)
            {
                _owner = owner;
                _entry = entry;
                Access = access;
            }

            /// <summary>是否已经被关掉（判据观察"迟到句柄被关闭"用）。</summary>
            public bool Closed { get; private set; }

            /// <inheritdoc />
            public SessionId Id => _entry.Header.Id;

            /// <inheritdoc />
            public SessionHeader Header => _entry.Header;

            /// <inheritdoc />
            public SessionLogOffset InheritedEventCount => _entry.Inherited;

            /// <inheritdoc />
            public SessionAccess Access { get; }

            /// <inheritdoc />
            public Task<SessionHandleReadResult> ReadAsync(
                long offset = 0,
                long? length = null,
                CancellationToken cancellationToken = default)
            {
                lock (_owner._gate)
                {
                    var events = _entry.Events.Skip((int)offset);
                    if (length is { } take)
                    {
                        events = events.Take((int)take);
                    }

                    return Task.FromResult(
                        new SessionHandleReadResult(SessionSeedEventState.Detached, events.ToList()));
                }
            }

            /// <inheritdoc />
            public Task AppendAsync(
                IReadOnlyList<SessionEvent> events,
                CancellationToken cancellationToken = default)
            {
                lock (_owner._gate)
                {
                    _entry.Events.AddRange(events);
                }

                return Task.CompletedTask;
            }

            /// <inheritdoc />
            public Task FlushAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

            /// <inheritdoc />
            public Task CloseAsync()
            {
                Closed = true;
                return Task.CompletedTask;
            }

            /// <inheritdoc />
            public ValueTask DisposeAsync() => new(CloseAsync());
        }
    }
}
