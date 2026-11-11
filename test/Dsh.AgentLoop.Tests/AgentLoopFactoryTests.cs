namespace Dsh.AgentLoop.Tests;

using System.Text.Json.Nodes;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Llm;
using Dsh.Scope;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;

using PromptService = Dsh.SystemPrompt.SystemPrompt;

/// <summary>
/// 工厂本体：构造期注册、装配、发布、反向拆除（上游 <c>packages/core/agent-loop/src/index.ts</c>
/// 的 <c>class AgentLoop</c> 前一半）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一片判的是"生命周期怎么开始、怎么结束"，不是"回合怎么跑"。</b> 驱动器本体在
/// <see cref="ReactLoopAgentTests"/> 与 <see cref="StepStreamingTests"/> 里；这里判的是它
/// <b>被谁造出来、什么时候进注册表、失败时留下什么</b>。上游把这两半写在同一个 spec 文件里
/// （<c>scope-lifecycle.spec.ts</c>），本仓按"判据打得到哪一段代码"分成两片。
/// </para>
/// <para>
/// <b>⚠️ 上游的 <c>loopFiber.dispose()</c> 在本仓是 <c>loop.DisposeAsync()</c>（<c>C358</c>）。</b>
/// 上游那是插件类，fiber 一卸载就按逆序拆掉它登记的 effect；本仓的服务是被 <c>Plugin</c>
/// 显式装进来的普通对象，卸载点只能是它自己的方法。**顺序照抄上游的逆序**——
/// 判据 <see cref="AnUnloadIsAStructuralCoOwnerOfEveryLiveAgent"/> 的最后一条就是它。
/// </para>
/// <para>
/// <b>⚠️ 判据读注册表与日志，不读假适配器的调用记录。</b> 上游那些 <c>expect(ctx.agents.list())</c>
/// 与 <c>published</c> 数组本来就是观察面；本仓照抄。假适配器只负责"模型这一侧不会挂"。
/// </para>
/// <para>
/// <b>为什么每条都带 <c>Promptly</c>。</b> 这一片几乎全是"等一个可能永不发生的事件"，
/// 而挂住的判据在整份报数里长得像超时（§213）。有界等待把它变成一条失败的断言，
/// 并且指出是谁没等到。
/// </para>
/// </remarks>
public sealed class AgentLoopFactoryTests
{
    private static SessionId Sid(string value) => new(value);

    private static AgentOptions Mock => new() { Provider = "mock", Model = "mock" };

    // ── 构造期注册 ──────────────────────────────────────────────────────────

    /// <summary>
    /// 两个投影由工厂拥有到它卸载为止（上游 <c>:287</c> "owns the inbox projection until AgentLoop unloads"）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>上游判的是"别人卸载、代理销毁都不影响它，只有循环卸载才撤"。</b> 它先证明一个
    /// <b>冷会话</b>也有状态（投影是工厂登记的，不是代理登记的），再两次
    /// <c>owner.dispose()</c> 之后仍然有状态，最后 <c>loopFiber.dispose()</c> 之后才没有。
    /// 本仓的三个相位一样，只是第二次卸载换成 <see cref="AgentLoop.DisposeAsync"/>。
    /// </para>
    /// <para>
    /// <b>这条判据的牙齿在"谁登记的"上。</b> 把两个 <c>Register</c> 挪进 <c>Prepare</c>
    /// （每个代理自己登记）会让"冷会话有状态"那一格变红——这正是 `C352` 那类
    /// "有代码没下游"的反面：这段代码有下游，而且是唯一的。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task OwnsTheInboxProjectionUntilTheLoopUnloads()
    {
        var stack = await StartAsync();
        var cold = stack.Sessions.Create(id: Sid("projection-before-any-agent"));
        Assert.True(stack.Projections.TryGetState(cold, InboxProjectionUnit.ProjectionKey, out var initial));
        Assert.Equal("""{"next-turn":[],"next-step":[]}""", initial?.ToJsonString());

        var first = await stack.Loop.CreateAsync(Sid("projection-owner-first"), Mock);
        var second = await stack.Loop.CreateAsync(Sid("projection-owner-second"), Mock);
        Assert.True(stack.Projections.TryGetState(first.Session, InboxProjectionUnit.ProjectionKey, out _));
        Assert.True(stack.Projections.TryGetState(second.Session, InboxProjectionUnit.ProjectionKey, out _));

        await stack.Loop.DisposeAsync();

        // 循环卸载之后投影没了——**即使两个代理的会话对象还在手里**（它们已经被拆了）。
        Assert.False(stack.Projections.TryGetState(second.Session, InboxProjectionUnit.ProjectionKey, out _));
        Assert.False(stack.Projections.TryGetState(cold, InboxProjectionUnit.ProjectionKey, out _));
    }

    /// <summary>
    /// 工厂槽与投影在同一份账上，卸载后 <c>agents.create</c> 说不出话（上游 <c>agents.setFactory</c> 那一格）。
    /// </summary>
    /// <remarks>
    /// <b>它的牙齿是"撤了"而不是"登记了"。</b> 只判登记的话，一个从不撤销的槽照样绿——
    /// 而那个槽的寿命正是 `C261` 记的那件事（effect 归访问上下文的 fiber）。
    /// </remarks>
    [Fact]
    public async Task DropsTheFactorySlotWhenTheLoopUnloads()
    {
        var stack = await StartAsync();
        var created = await stack.Agents.CreateAsync(stack.Ctx, new CreateAgentOptions
        {
            SessionId = Sid("before-unload"),
            AgentOptions = Mock,
        });
        await created.Dispose();

        await stack.Loop.DisposeAsync();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            stack.Agents.CreateAsync(stack.Ctx, new CreateAgentOptions { SessionId = Sid("after-unload") }));
        Assert.Equal(AgentRegistry.NoFactoryMessage, error.Message);
    }

    // ── create：同步配置启动那条路 ──────────────────────────────────────────

    /// <summary>
    /// 创建是串行的：调用方要等到<b>整条</b> <c>agent/created</c> 链走完（上游 <c>:64</c>）。
    /// </summary>
    /// <remarks>
    /// <b>判据落在顺序上，不落在"完成了"上。</b> 一个把公告当通知（<c>emit</c>）发出的实现
    /// 会让 <c>ready</c> 排在 <c>created:end</c> 前面——而那正是"注册表里的代理还没配好，
    /// 调用方已经开始用了"这件事的样子。
    /// </remarks>
    [Fact]
    public async Task AwaitsSerialCreationBeforeCallerReadiness()
    {
        var stack = await StartAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var order = new List<string>();

        _ = stack.Ctx.On(AgentEventNames.Created, _ => HoldAsync(entered, release, order));
        _ = stack.Ctx.On(AgentEventNames.Created, _ =>
        {
            order.Add("created:second");
            return null;
        });

        var creating = Task.Run(async () =>
        {
            _ = await stack.Loop.CreateAsync(Sid("serial-start"), Mock);
            order.Add("ready");
        });

        await Promptly(entered.Task);
        Assert.Equal(["created:start"], order);

        release.TrySetResult();
        await Promptly(creating);
        Assert.Equal(["created:start", "created:end", "created:second", "ready"], order);
        await stack.Loop.DisposeAsync();
    }

    /// <summary>
    /// 代理的上下文带着 Agent 作用域键（上游 <c>:236</c> "<c>scopeOf(agent.ctx)</c> 是那个代理"）。
    /// </summary>
    /// <remarks>
    /// <b>这条判的是"作用域是谁铸的"。</b> 上游后面每一条作用域隔离的判据都建立在这一格上：
    /// 注册进 <c>agent.ctx</c> 的东西活在那个作用域里、跟着代理死。铸成别的键（比如会话 id）
    /// 会让"两个代理互相听不见"变成巧合而不是保证。
    /// </remarks>
    [Fact]
    public async Task TagsTheAgentContextWithTheAgentScopeKey()
    {
        var stack = await StartAsync();
        var agent = await stack.Loop.CreateAsync(Sid("a1"), Mock);

        Assert.Same(agent, ScopeGraph.Of(agent.Ctx));
        await Promptly(agent.WhenIdleAsync());
        await stack.Loop.DisposeAsync();
    }

    /// <summary>
    /// 会话准备失败时不留任何生命周期状态，同一个 id 还能再造（上游 <c>:657</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>前半条判"抛得对"，后半条判"没留痕迹"。</b> 后半条才是这条判据的用处：
    /// 一个把 <see cref="SessionStore.Prepare"/> 的失败当成"先 <c>Enter</c> 再清理"的实现
    /// 会让第二次创建撞上"already exists"，而第一次的错误信息看起来完全正常。
    /// </para>
    /// <para>
    /// <b>期望值是上游的整句。</b> <c>absolute path</c> 那句来自会话头规则，本仓逐字一致
    /// （<c>session header cwd must be an absolute path, got "relative"</c>）。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task CreateLeavesNoLifecycleStateWhenSessionPreparationFails()
    {
        var stack = await StartAsync();
        var id = Sid("config-prepare-failure");

        var error = await Assert.ThrowsAnyAsync<Exception>(() =>
            stack.Loop.CreateAsync(id, Mock, new SessionCreationMeta { Cwd = "relative" }));
        Assert.Contains("absolute path", error.Message, StringComparison.Ordinal);

        var replacement = await stack.Loop.CreateAsync(id, Mock, new SessionCreationMeta { Cwd = "/recovered" });
        Assert.Same(replacement, stack.Agents.Get(id));
        await Promptly(replacement.WhenIdleAsync());
        await stack.Loop.DisposeAsync();
    }

    /// <summary>
    /// 发布失败时整条链路回滚，两个 id 都放回去（上游 <c>:980</c> "the config create helper rolls back"）。
    /// </summary>
    /// <remarks>
    /// <b>它判的是"<c>announce</c> 抛了之后谁负责收尸"。</b> 会话已经被 <c>Enter</c> 进去了，
    /// 代理也进去了——但一次失败必须让两个都出来。只判"抛了"会让"留了一个半边"照样绿，
    /// 而那正是下一次同 id 创建会撞到的东西。
    /// </remarks>
    [Fact]
    public async Task RollsBackWhenPublicationThrows()
    {
        var stack = await StartAsync();
        var sessionsBefore = stack.Sessions.List().Count;
        var boom = true;
        _ = stack.Ctx.On(SessionStore.CreatedEvent, _ =>
        {
            if (!boom)
            {
                return null;
            }

            boom = false;
            throw new InvalidOperationException("config publish failed");
        });

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            stack.Loop.CreateAsync(Sid("config-bad"), Mock));
        Assert.Equal("config publish failed", error.Message);

        await Eventually(() => stack.Agents.Get(Sid("config-bad")) is null);
        await Eventually(() => stack.Sessions.List().Count == sessionsBefore);
        await stack.Loop.DisposeAsync();
    }

    // ── createAgent：消费者那条路 ───────────────────────────────────────────

    /// <summary>
    /// 装配跑在"保证槽"里：作用域齐了才有 <c>agent/created</c> 与第一次装配（上游 <c>:339</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>判据钉的是"哪个先"。</b> 上游在 <c>agent/created</c> 里立刻装配一次提示词，
    /// 于是顺序里出现 <c>persona:You are the child.</c>——那一格证明分区**已经**在作用域里。
    /// 只判"setup 跑过"会让"先发布、后装配"照样绿，而那正是订阅者能看到半个世界的那种实现。
    /// </para>
    /// <para>
    /// <b>两次 <c>await</c> 是刻意的。</b> 上游的 setup 在 push <c>setup</c> 之后 <c>await</c> 一次
    /// 才注册分区：把注册挪到 <c>await</c> 之前也能过，挪到之后仍要先于发布——这条判据点名的
    /// 就是"等待之后仍然早于公告"。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task RunsSetupInTheGuaranteedSlotBeforeAgentCreated()
    {
        var stack = await StartAsync();
        var order = new List<string>();
        _ = stack.Ctx.On(AgentEventNames.Created, args =>
        {
            order.Add("agent/created");
            var agent = ((AgentCreatedPayload)args[0]!).Agent;
            _ = Task.Run(() =>
            {
                var assembly = stack.Prompt.Assemble(new AssembleContext { Scope = agent, Agent = agent });
                var section = assembly.Sections.FirstOrDefault(entry => entry.Name == "deployment:persona-prefix");
                order.Add($"persona:{section?.Text}");
            });
            return null;
        });

        var handle = await stack.Agents.CreateAsync(stack.Ctx, new CreateAgentOptions
        {
            SessionId = Sid("child-s"),
            AgentOptions = Mock,
            Setup = async (agentCtx, _) =>
            {
                order.Add("setup");
                await Task.Yield();
                agentCtx.Effect(
                    () =>
                    {
                        var registered = stack.Prompt.Section(new PromptSection
                        {
                            Name = "deployment:persona-prefix",
                            Order = 0,
                            Text = "You are the child.",
                        }, agentCtx);
                        return new Effect.Disposer(() => registered.DisposeAsync());
                    },
                    "test.section");
                return null;
            },
        });

        await Promptly(WaitUntil(() => order.Count == 3));
        Assert.Equal(["setup", "agent/created", "persona:You are the child."], order);
        await handle.Dispose();
        await stack.Loop.DisposeAsync();
    }

    /// <summary>
    /// 装配没落定之前两个对象都不发布；落定之后按会话、代理的顺序公告（上游 <c>:363</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>期望值是上游那七格，一字不差。</b> 它同时钉住三件事：提交点跑在两次公告<b>之前</b>
    /// （<c>setup:commit</c> 那格在提交里断言两个 id 都还查不到）、公告自己按会话 → 代理的顺序、
    /// 以及**作用域内的监听器也听得见这两条**（它们和根监听器一起出现在顺序里）。
    /// </para>
    /// <para>
    /// <b>⚠️ 作用域监听器的位置由分发顺序决定。</b> 本仓按作用域链从外到内收集监听器，
    /// 于是根那两条排在作用域内那两条前面——这与上游的 <c>setup-listener:*</c> 排在
    /// 外层之后是同一条规则。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task KeepsBothObjectsUnpublishedUntilAsyncSetupCompletesThenAnnouncesInOrder()
    {
        var stack = await StartAsync();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var setupStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var order = new List<string>();

        _ = stack.Ctx.On(SessionStore.CreatedEvent, args =>
        {
            var session = (Session)args[0]!;
            Assert.Same(session, stack.Sessions.Get(session.Id));
            Assert.Same(session, stack.Agents.Get(session.Id)?.Session);
            order.Add("session/created");
            return null;
        });
        _ = stack.Ctx.On(AgentEventNames.Created, _ =>
        {
            order.Add("agent/created");
            return null;
        });

        var creating = stack.Agents.CreateAsync(stack.Ctx, new CreateAgentOptions
        {
            SessionId = Sid("atomic"),
            AgentOptions = Mock,
            Setup = async (agentCtx, agent) =>
            {
                Assert.Equal(Sid("atomic"), agent.Id);
                _ = agentCtx.On(SessionStore.CreatedEvent, _ =>
                {
                    order.Add("setup-listener:session/created");
                    return null;
                });
                _ = agentCtx.On(AgentEventNames.Created, _ =>
                {
                    order.Add("setup-listener:agent/created");
                    return null;
                });
                order.Add("setup:start");
                setupStarted.TrySetResult();
                await gate.Task;
                order.Add("setup:end");
                return AgentSetups.Commit(() =>
                {
                    Assert.Null(stack.Agents.Get(Sid("atomic")));
                    Assert.Null(stack.Sessions.Get(Sid("atomic")));
                    order.Add("setup:commit");
                });
            },
        });

        await Promptly(setupStarted.Task);
        Assert.Null(stack.Agents.Get(Sid("atomic")));
        Assert.Null(stack.Sessions.Get(Sid("atomic")));
        Assert.Equal(["setup:start"], order);

        gate.TrySetResult();
        await Promptly(creating);
        var handle = await creating;
        // ⚠️ **§378 时效标注**：原先这里写着「本仓少一格（`C361`）：作用域内的
        // `session/created` 监听器听不到，判据只钉五格，不假装第六格存在」。
        // 那是形状差还在时的快照，按 §337 保留作历史。用户已授权对称化：
        // `SessionStore.Enter` 的 carrier 键改由发起 enter 的 caller 决定，
        // `AgentLoop` 发布时传 `agent.Ctx`，于是两条公告用同一个 agent 键、setup 里的
        // 两个监听器都听得见。期望值回到上游那七格，一字不差。
        Assert.Equal(
            [
                "setup:start",
                "setup:end",
                "setup:commit",
                "session/created",
                "setup-listener:session/created",
                "agent/created",
                "setup-listener:agent/created",
            ],
            order);
        await handle.Dispose();
        await stack.Loop.DisposeAsync();
    }

    /// <summary>
    /// 并发同 id 创建由最后那次 <c>enter</c> 仲裁，输的那一次回滚（上游 <c>:415</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>它判的是"赢家只有一个，而且输家的错误是 <c>already exists</c>"。</b> 上游那两个
    /// <c>setup</c> 都跑起来了——装配发生在 <c>enter</c> 之前，所以撞车只能在最后那一步被发现。
    /// 把 <c>enter</c> 提前到装配之前会让两个都失败（而两个都成功会让两个条目挤在同一个 id 上）。
    /// </para>
    /// <para>
    /// <b>⚠️ 判据读 <c>agents.list()</c> 与 <c>sessions.list()</c> 的**长度**，不读顺序。</b>
    /// 上游按数组比，是因为它那两条<b>恰好</b>只有一个元素；本仓同样比一个元素。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task LetsTheFinalEnterArbitrateConcurrentSameIdCreation()
    {
        var stack = await StartAsync();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var bothStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = 0;
        var sessionId = Sid("concurrent-final-enter");

        AgentSetup setup = async (_, _) =>
        {
            if (Interlocked.Increment(ref started) == 2)
            {
                bothStarted.TrySetResult();
            }

            await gate.Task;
            return null;
        };

        var first = stack.Agents.CreateAsync(stack.Ctx, new CreateAgentOptions
        {
            SessionId = sessionId,
            AgentOptions = Mock,
            Setup = setup,
        });
        var second = stack.Agents.CreateAsync(stack.Ctx, new CreateAgentOptions
        {
            SessionId = sessionId,
            AgentOptions = Mock,
            Setup = setup,
        });

        await Promptly(bothStarted.Task);
        Assert.Empty(stack.Agents.List());
        Assert.Empty(stack.Sessions.List());

        gate.TrySetResult();
        var outcomes = await Task.WhenAll(Settle(first), Settle(second));

        var fulfilled = outcomes.OfType<AgentHandle>().ToList();
        var rejected = outcomes.OfType<Exception>().ToList();
        Assert.Single(fulfilled);
        Assert.Single(rejected);
        Assert.Contains("already exists", rejected[0].Message, StringComparison.Ordinal);
        Assert.Equal([fulfilled[0].Agent], stack.Agents.List());
        Assert.Equal([fulfilled[0].Agent.Session], stack.Sessions.List());

        await fulfilled[0].Dispose();
        Assert.Empty(stack.Agents.List());
        Assert.Empty(stack.Sessions.List());
        await stack.Loop.DisposeAsync();
    }

    /// <summary>
    /// 创建期信号只管创建：挂住的装配被它打断，已经交出去的活句柄不受它影响（上游 <c>:455</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>两格必须一起判。</b> 只判"打断挂住的装配"会让"信号一直挂着"照样绿——而那样
    /// 之后每一次取消都会打在一个已经发布的代理身上。上半条与下半条是同一句契约的两面：
    /// 信号在返回之前被<b>摘掉</b>。
    /// </para>
    /// <para>
    /// 下半条那句 <c>await Promise.resolve()</c>（本仓 <see cref="Task.Yield"/>）不是装饰：
    /// 它给"信号还挂着"的实现一个真的机会去响应。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task UsesTheSignalOnlyForCreation()
    {
        var stack = await StartAsync();
        var pendingController = new AbortController();
        var setupStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var never = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var pending = stack.Agents.CreateAsync(stack.Ctx, new CreateAgentOptions
        {
            SessionId = Sid("signal-pending-s"),
            AgentOptions = Mock,
            Signal = pendingController.Signal,
            Setup = async (_, _) =>
            {
                setupStarted.TrySetResult();
                await never.Task;
                return null;
            },
        });

        await Promptly(setupStarted.Task);
        pendingController.Abort(new InvalidOperationException("cancel pending creation"));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Promptly(pending));
        Assert.Equal("cancel pending creation", error.Message);
        Assert.Null(stack.Agents.Get(Sid("signal-pending-s")));
        Assert.Null(stack.Sessions.Get(Sid("signal-pending-s")));

        var liveController = new AbortController();
        var live = await stack.Agents.CreateAsync(stack.Ctx, new CreateAgentOptions
        {
            SessionId = Sid("signal-live-s"),
            AgentOptions = Mock,
            Signal = liveController.Signal,
        });
        liveController.Abort(new InvalidOperationException("too late"));
        await Task.Yield();
        Assert.Same(live.Agent, stack.Agents.Get(live.Agent.Id));
        Assert.Equal(AgentStatus.Idle, live.Agent.Status);
        await live.Dispose();
        await stack.Loop.DisposeAsync();
    }

    /// <summary>
    /// owner 卸载会打断挂住的装配，而且什么都不发布（上游 <c>:487</c>）。
    /// </summary>
    /// <remarks>
    /// <b>它判的是"谁的结构性所有权"。</b> 调用方上下文那一层没了，它换来的那条生命周期
    /// 就必须跟着没——哪怕装配还在半路。错误消息是上游的整句
    /// （<c>agent "…" setup aborted: owner disposed during setup</c>）。
    /// </remarks>
    [Fact]
    public async Task OwnerUnloadAbortsAPendingSetupAndPublishesNothing()
    {
        var stack = await StartAsync();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var setupStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var published = new List<string>();
        _ = stack.Ctx.On(SessionStore.CreatedEvent, _ =>
        {
            published.Add("session/created");
            return null;
        });
        _ = stack.Ctx.On(AgentEventNames.Created, _ =>
        {
            published.Add("agent/created");
            return null;
        });

        var (owner, ownerCtx) = await StartChildAsync(stack.Ctx);
        var creating = stack.Agents.CreateAsync(ownerCtx, new CreateAgentOptions
        {
            SessionId = Sid("owner-race-s"),
            AgentOptions = Mock,
            Setup = async (_, _) =>
            {
                setupStarted.TrySetResult();
                await gate.Task;
                return null;
            },
        });
        await Promptly(setupStarted.Task);

        await owner.DisposeAsync();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Promptly(creating));
        Assert.Contains("owner disposed during setup", error.Message, StringComparison.Ordinal);
        Assert.Empty(published);
        Assert.Null(stack.Agents.Get(Sid("owner-race-s")));
        Assert.Null(stack.Sessions.Get(Sid("owner-race-s")));

        gate.TrySetResult();
        await stack.Loop.DisposeAsync();
    }

    /// <summary>
    /// 工厂卸载会打断挂住的装配、等它收干、并把两个 id 放回去（上游 <c>:542</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 这一格最容易写成死锁。</b> 拆除要等驱动器静默，而驱动器正在等装配，
    /// 装配正挂在闸门上。上游能做这件事是因为 <c>raceAbort</c> <b>不等落败的那一半</b>：
    /// 信号一中止，等待的那一侧立刻抛，挂住的那个任务被丢下。
    /// 本仓的 <see cref="AbortRaces.RaceAsync{T}"/> 是同一条纪律——改成"等两边都完成"
    /// 会让这条判据（而不是别的判据）挂住。
    /// </para>
    /// <para>
    /// 判据因此同时钉住三件事：创建被拒（<c>agent loop is not active</c>）、什么都没发布、
    /// 以及<b>卸载自己返回了</b>。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task ALoopUnloadAbortsAPendingSetupAndReleasesBothIds()
    {
        var stack = await StartAsync();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var setupStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var published = new List<string>();
        _ = stack.Ctx.On(SessionStore.CreatedEvent, _ =>
        {
            published.Add("session/created");
            return null;
        });
        _ = stack.Ctx.On(AgentEventNames.Created, _ =>
        {
            published.Add("agent/created");
            return null;
        });

        var creating = stack.Agents.CreateAsync(stack.Ctx, new CreateAgentOptions
        {
            SessionId = Sid("factory-setup-race-s"),
            AgentOptions = Mock,
            Setup = async (_, _) =>
            {
                setupStarted.TrySetResult();
                await gate.Task;
                return null;
            },
        });
        await Promptly(setupStarted.Task);

        await Promptly(stack.Loop.DisposeAsync().AsTask());
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Promptly(creating));
        Assert.Contains("agent loop is not active", error.Message, StringComparison.Ordinal);
        Assert.Empty(published);
        Assert.Null(stack.Agents.Get(Sid("factory-setup-race-s")));
        Assert.Null(stack.Sessions.Get(Sid("factory-setup-race-s")));

        gate.TrySetResult();
    }

    /// <summary>
    /// 工厂卸载是每一个活消费者代理的结构性共同拥有者（上游 <c>:690</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>它判的是"消费者手里有句柄也拦不住工厂卸载"。</b> 句柄是<b>能力</b>，不是豁免：
    /// 工厂提供方也是结构性拥有者（被作用域化的代理依赖它的服务 API）。
    /// 卸载之后句柄自己的 <c>Dispose</c> 仍然要能等——那是同一个静默边界。
    /// </para>
    /// <para>
    /// 最后一格（再创建一个要报 "not active"）钉住"卸载之后工厂不再接活"。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task AnUnloadIsAStructuralCoOwnerOfEveryLiveAgent()
    {
        var stack = await StartAsync();
        var sessionId = Sid("factory-live");
        var handle = await stack.Agents.CreateAsync(stack.Ctx, new CreateAgentOptions
        {
            SessionId = sessionId,
            AgentOptions = Mock,
        });

        await Promptly(stack.Loop.DisposeAsync().AsTask());

        Assert.Equal(AgentStatus.Idle, handle.Agent.Status);
        Assert.Null(stack.Agents.Get(sessionId));
        Assert.Null(stack.Sessions.Get(sessionId));
        await Promptly(handle.Dispose());

        var error = await Assert.ThrowsAnyAsync<Exception>(() =>
            stack.Loop.CreateAgentAsync(stack.Ctx, new CreateAgentOptions { SessionId = Sid("factory-inactive-s") }));
        Assert.Matches("agent loop is not active|inactive context", error.Message);
    }

    // ── 反向拆除 ────────────────────────────────────────────────────────────

    /// <summary>
    /// 装配失败不发布、并把那个未发布的作用域收掉（上游 <c>:884</c>）。
    /// </summary>
    /// <remarks>
    /// <b>判据的最后一格是"id 还能再用"。</b> 只判"抛了"会让一个把未发布会话留在
    /// 注册表里的实现照样绿——而那种残留要到下一次同 id 创建才显形，报的还是
    /// <c>already exists</c>（一个和真因无关的话）。
    /// </remarks>
    [Fact]
    public async Task ARejectingSetupPublishesNothingAndUnwindsTheUnpublishedScope()
    {
        var stack = await StartAsync();
        var published = new List<string>();
        _ = stack.Ctx.On(SessionStore.CreatedEvent, _ =>
        {
            published.Add("session/created");
            return null;
        });
        _ = stack.Ctx.On(AgentEventNames.Created, _ =>
        {
            published.Add("agent/created");
            return null;
        });

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            stack.Agents.CreateAsync(stack.Ctx, new CreateAgentOptions
            {
                SessionId = Sid("bad-s"),
                AgentOptions = Mock,
                Setup = async (_, _) =>
                {
                    await Task.Yield();
                    throw new InvalidOperationException("boom setup");
                },
            }));
        Assert.Equal("boom setup", error.Message);

        Assert.Empty(published);
        Assert.Null(stack.Agents.Get(Sid("bad-s")));
        Assert.Null(stack.Sessions.Get(Sid("bad-s")));

        var retry = await stack.Agents.CreateAsync(stack.Ctx, new CreateAgentOptions
        {
            SessionId = Sid("bad-s"),
            AgentOptions = Mock,
        });
        await retry.Dispose();
        await stack.Loop.DisposeAsync();
    }

    /// <summary>
    /// 异步创建失败时两个注册表与作用域都回滚（上游 <c>:131</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>期望值是上游那三格的顺序：</b> <c>scope-disposed</c>、<c>agent-disposed</c>、
    /// <c>session-disposed</c>。它钉住的是反向拆除的<b>组内逆序</b>——先收作用域
    /// （未发布的世界），再摘代理条目，最后摘会话条目。
    /// </para>
    /// <para>
    /// <b>还多判一格：模型一次都没被请求。</b> 上游那条 <c>expect(adapter.requests).toHaveLength(0)</c>
    /// 证明"装配失败之前没有东西跑起来"——一个把代理当活句柄发布的实现会在这里
    /// 多出一次请求。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task RollsBackBothRegistriesAndTheScopeWhenCreationFailsAsynchronously()
    {
        var stack = await StartAsync();
        var reason = new InvalidOperationException("async creation veto");
        var order = new List<string>();
        _ = stack.Ctx.On(AgentEventNames.Created, args =>
        {
            var agent = ((AgentCreatedPayload)args[0]!).Agent;
            return Task.Run<object?>(async () =>
            {
                agent.Followup(Messages.CreateUserMessage([new TextBlock("queued during creation")]));
                await Task.Yield();
                throw reason;
            });
        });
        _ = stack.Ctx.On(AgentEventNames.Disposed, _ =>
        {
            order.Add("agent-disposed");
            return null;
        });
        _ = stack.Ctx.On(SessionStore.DisposedEvent, _ =>
        {
            order.Add("session-disposed");
            return null;
        });

        var caught = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            stack.Agents.CreateAsync(stack.Ctx, new CreateAgentOptions
            {
                SessionId = Sid("async-veto"),
                AgentOptions = Mock,
                Setup = (agentCtx, _) =>
                {
                    agentCtx.Effect(
                        () => new Effect.Disposer(() =>
                        {
                            order.Add("scope-disposed");
                            return ValueTask.CompletedTask;
                        }),
                        "test.scope");
                    return Task.FromResult<IAgentSetupCommit?>(null);
                },
            }));
        Assert.Same(reason, caught);

        Assert.Equal(["scope-disposed", "agent-disposed", "session-disposed"], order);
        Assert.Empty(stack.Agents.List());
        Assert.Empty(stack.Sessions.List());
        Assert.Equal(0, Assert.IsType<OkAdapter>(stack.Model).Calls);
        await stack.Loop.DisposeAsync();
    }

    /// <summary>
    /// <c>session/created</c> 监听器抛错时会收掉作用域（上游 <c>:934</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>那一格 <c>disposed</c> 是空数组，这是判据的重点。</b> 会话已经被 <c>Enter</c> 进去、
    /// 但代理<b>还没公告</b>——所以"代理被销毁"这条边不该出现（未公告的插入不发销毁）。
    /// 一个把公告当"先标记后分发"的实现会在这里多出一条不可能的边。
    /// </para>
    /// <para>
    /// <b>第二半是"重试能成并且作用域键还是代理"。</b> 回滚必须把作用域 fiber 也收掉，
    /// 否则第二次创建用的是同一个未收干的作用域，而它已经拒绝再注册（<c>inactive context</c>）。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task AThrowingSessionCreatedListenerDisposesTheScope()
    {
        var stack = await StartAsync();
        var boom = true;
        var disposed = new List<string>();
        _ = stack.Ctx.On(AgentEventNames.Disposed, args =>
        {
            disposed.Add(((AgentDisposedPayload)args[0]!).Agent.Id.Value);
            return null;
        });
        _ = stack.Ctx.On(SessionStore.CreatedEvent, _ =>
        {
            if (!boom)
            {
                return null;
            }

            boom = false;
            throw new InvalidOperationException("boom created");
        });

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            stack.Agents.CreateAsync(stack.Ctx, new CreateAgentOptions
            {
                SessionId = Sid("bad-s"),
                AgentOptions = Mock,
            }));
        Assert.Equal("boom created", error.Message);
        Assert.Null(stack.Agents.Get(Sid("bad-s")));
        Assert.Null(stack.Sessions.Get(Sid("bad-s")));
        Assert.Empty(disposed);

        var retry = await stack.Agents.CreateAsync(stack.Ctx, new CreateAgentOptions
        {
            SessionId = Sid("bad-s"),
            AgentOptions = Mock,
        });
        Assert.Same(retry.Agent, ScopeGraph.Of(retry.Agent.Ctx));
        await retry.Dispose();
        await stack.Loop.DisposeAsync();
    }

    /// <summary>
    /// 代理公告失败时两条公告成对收口（上游 <c>:954</c>）。
    /// </summary>
    /// <remarks>
    /// <b>期望值是那四格的顺序：</b> 会话建、代理建、代理销毁、会话销毁。
    /// 它钉住"撤下仍然能配平一条只交付了一半的边"——代理那条公告抛了，
    /// 但它的 <c>announced</c> 已经为真，所以销毁边照样要发。
    /// 少发的话，订阅者那边会留下一个永远开着的作用域。
    /// </remarks>
    [Fact]
    public async Task PairsAnnouncementsWhenCreationAbortsPublication()
    {
        var stack = await StartAsync();
        var lifecycle = new List<string>();
        _ = stack.Ctx.On(SessionStore.CreatedEvent, args =>
        {
            lifecycle.Add($"session-created:{((Session)args[0]!).Id}");
            return null;
        });
        _ = stack.Ctx.On(SessionStore.DisposedEvent, args =>
        {
            lifecycle.Add($"session-disposed:{((Session)args[0]!).Id}");
            return null;
        });
        _ = stack.Ctx.On(AgentEventNames.Created, args =>
        {
            lifecycle.Add($"agent-created:{((AgentCreatedPayload)args[0]!).Agent.Id}");
            throw new InvalidOperationException("agent observer failed");
        });
        _ = stack.Ctx.On(AgentEventNames.Disposed, args =>
        {
            lifecycle.Add($"agent-disposed:{((AgentDisposedPayload)args[0]!).Agent.Id}");
            return null;
        });

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            stack.Agents.CreateAsync(stack.Ctx, new CreateAgentOptions
            {
                SessionId = Sid("partial-session"),
                AgentOptions = Mock,
            }));
        Assert.Equal("agent observer failed", error.Message);

        Assert.Equal(
            [
                "session-created:partial-session",
                "agent-created:partial-session",
                "agent-disposed:partial-session",
                "session-disposed:partial-session",
            ],
            lifecycle);
        Assert.Null(stack.Agents.Get(Sid("partial-session")));
        Assert.Null(stack.Sessions.Get(Sid("partial-session")));
        await stack.Loop.DisposeAsync();
    }

    /// <summary>
    /// owner 卸载遵守文档里的拆除顺序：先排干，再摘登记，最后摘会话（上游 <c>:1016</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>三格的顺序就是契约。</b> <c>turn-end</c> 在前证明"排干在摘登记之前"——
    /// 反过来会把一个正在跑的回合的收尾事件丢给一个已经没有代理的注册表。
    /// 中间那格 <c>listed=false</c> 与 <c>session-still-stored=true</c> 一起证明
    /// <b>代理条目先于会话条目</b>离开。
    /// </para>
    /// <para>
    /// <b>它必须真的开一个回合。</b> 没有活跃工作时"排干"是空操作，于是这条判据
    /// 会退化成"两个条目先后消失"——那件事在任何顺序下都成立。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task OwnerUnloadDrainsBeforeUnregisteringAndBeforeDetachingTheSession()
    {
        // ⚠️ **必须是会挂住的模型。** 用"立刻说完"那个假适配器时回合在
        // `turn/start` 与 `owner.dispose()` 之间就自己跑完了 —— 于是"排干"变成空操作，
        // 「先排干再摘登记」这条判据退化成「两个条目先后消失」（那件事任何顺序都成立）。
        // 第一版就是那样：变异 M6（拆除不取消驱动器）打上去**照样绿**。
        var stack = await StartAsync(new HangingAdapter());
        var (owner, ownerCtx) = await StartChildAsync(stack.Ctx);
        var handle = await stack.Agents.CreateAsync(ownerCtx, new CreateAgentOptions
        {
            SessionId = Sid("o1-s"),
            AgentOptions = Mock,
        });
        var id = handle.Agent.Id;

        var order = new List<string>();
        _ = stack.Ctx.On(SessionStore.EventEvent, args =>
        {
            if (args[1] is TurnEndEvent)
            {
                order.Add("turn-end");
            }

            return null;
        });
        _ = stack.Ctx.On(AgentEventNames.Disposed, _ =>
        {
            order.Add($"disposed(listed={(stack.Agents.Get(id) is not null ? "true" : "false")})");
            order.Add($"session-still-stored={(stack.Sessions.Get(id) is not null ? "true" : "false")}");
            return null;
        });

        var turnOpen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = stack.Ctx.On(SessionStore.EventEvent, args =>
        {
            if (args[1] is TurnStartEvent)
            {
                turnOpen.TrySetResult();
            }

            return null;
        });

        handle.Agent.Followup(Messages.CreateUserMessage([new TextBlock("work")]));
        await Promptly(turnOpen.Task);
        await Promptly(owner.DisposeAsync());

        Assert.Equal(["turn-end", "disposed(listed=false)", "session-still-stored=true"], order);
        Assert.Null(stack.Sessions.Get(id));
        await stack.Loop.DisposeAsync();
    }

    /// <summary>
    /// 前一次私有作用域收干之后同一个 id 能重开（上游 <c>:1118</c>）。
    /// </summary>
    /// <remarks>
    /// <b>它判的是"条目的寿命包住作用的静默"。</b> 拆除动作里的 <c>own cleanup</c> 还没跑完时
    /// 两个条目都还必须查得到（否则并发重开会在作用域还没收干时就撞上同一个 id），
    /// 收干之后才允许重开。判据用一道闸门把那个中间态钉住。
    /// </remarks>
    [Fact]
    public async Task ReopensIdsOnlyAfterThePriorPrivateScopeFinishesQuiescing()
    {
        var stack = await StartAsync();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cleanupStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sessionId = Sid("quiescent-reuse");

        var first = await stack.Agents.CreateAsync(stack.Ctx, new CreateAgentOptions
        {
            SessionId = sessionId,
            AgentOptions = Mock,
            Setup = (agentCtx, _) =>
            {
                agentCtx.Effect(
                    () => new Effect.Disposer(() => new ValueTask(HoldCleanupAsync(gate, cleanupStarted))),
                    "test.slow-cleanup");
                return Task.FromResult<IAgentSetupCommit?>(null);
            },
        });

        var disposing = first.Dispose();
        await Promptly(cleanupStarted.Task);
        Assert.Same(first.Agent, stack.Agents.Get(sessionId));
        Assert.Same(first.Agent.Session, stack.Sessions.Get(sessionId));

        gate.TrySetResult();
        await Promptly(disposing);
        Assert.Null(stack.Agents.Get(sessionId));
        Assert.Null(stack.Sessions.Get(sessionId));

        var replacement = await stack.Agents.CreateAsync(stack.Ctx, new CreateAgentOptions
        {
            SessionId = sessionId,
            AgentOptions = Mock,
        });
        Assert.Same(replacement.Agent, stack.Agents.Get(sessionId));
        Assert.Same(replacement.Agent.Session, stack.Sessions.Get(sessionId));
        await replacement.Dispose();
        await stack.Loop.DisposeAsync();
    }

    // ── 夹具 ────────────────────────────────────────────────────────────────

    /// <summary>装好的工厂与它那一套服务。</summary>
    private sealed record Stack(
        Context Ctx,
        AgentLoop Loop,
        SessionStore Sessions,
        AgentRegistry Agents,
        SessionProjectionRegistry Projections,
        PromptService Prompt,
        OkAdapter? Model);

    private static async Task<Stack> StartAsync(LlmAdapter? adapter = null)
    {
        var ctx = new Context();
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
        await ctx.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();
        await ctx.Plugin(AgentRegistry.Plugin).AwaitAsync();

        var sessions = Assert.IsType<SessionStore>(ctx.Get<SessionStore>(SessionStore.ServiceName));
        var projections = Assert.IsType<SessionProjectionRegistry>(
            ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName));
        var agents = Assert.IsType<AgentRegistry>(ctx.Get<AgentRegistry>(AgentRegistry.ServiceName));

        // ⚠️ 假适配器注册在**真**运行时上：本片不判模型，但"装配失败时一次请求都没发"
        // 那一格要靠它数。
        var llm = new LlmRuntime(ctx);
        var model = (OkAdapter?)null;
        if (adapter is null)
        {
            model = new OkAdapter();
            _ = llm.RegisterAdapter(["mock"], model);
        }
        else
        {
            _ = llm.RegisterAdapter(["mock"], adapter);
        }

        var prompt = new PromptService(ctx, new SystemPromptConfig());
        var loop = new AgentLoop(ctx, new AgentLoopConfig(), sessions, agents, projections, llm, prompt);

        return new Stack(ctx, loop, sessions, agents, projections, prompt, model);
    }

    /// <summary>开一个真插件 fiber，返回它和它的上下文（"访问 agents 的那一层"）。</summary>
    private static async Task<(Fiber Fiber, Context Inner)> StartChildAsync(Context ctx)
    {
        Context? inner = null;
        var fiber = ctx.Plugin(
            new Plugin(
                (child, _) =>
                {
                    inner = child;
                    return Effect.None.Instance;
                },
                "agent-loop-factory-tests.caller"));
        await fiber.AwaitAsync();
        return (fiber, Assert.IsType<Context>(inner));
    }

    /// <summary>让"挂住"变成一条失败的断言，而不是等到整轮超时。</summary>
    private static async Task Promptly(Task task)
    {
        var winner = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.Same(task, winner);
        await task;
    }

    /// <summary>等一个结果；失败时返回异常而不是抛（用来数"成功几个、失败几个"）。</summary>
    private static async Task<object> Settle(Task<AgentHandle> task)
    {
        try
        {
            return await task;
        }
        catch (Exception error)
        {
            return error;
        }
    }

    /// <summary>有界地等一个条件成立（上游 <c>expect.poll</c>）。</summary>
    private static async Task Eventually(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                Assert.Fail("the condition never held");
            }

            await Task.Delay(10);
        }
    }

    /// <summary>有界地等一个条件在顺序表上成立。</summary>
    private static async Task WaitUntil(Func<bool> condition) => await Eventually(condition);

    /// <summary>一个挂住的 <c>agent/created</c> 监听器（上游那条 async listener）。</summary>
    private static async Task<object?> HoldAsync(
        TaskCompletionSource entered,
        TaskCompletionSource release,
        List<string> order)
    {
        order.Add("created:start");
        entered.TrySetResult();
        await release.Task;
        order.Add("created:end");
        return null;
    }

    /// <summary>一段挂住的作用域清理（判"条目的寿命包住静默"）。</summary>
    private static async Task HoldCleanupAsync(TaskCompletionSource gate, TaskCompletionSource started)
    {
        started.TrySetResult();
        await gate.Task;
    }

    /// <summary>说半句就挂住的假适配器（"拆除时回合还开着"的那个现场）。</summary>
    /// <remarks>
    /// <b>它挂在请求信号上，不是挂在 <c>Task.Yield</c> 上。</b> 后者的续体被排到线程池，
    /// 另一个线程可能抢在拆除之前把它跑完 ⇒ 那个窗口根本不存在（§237 记过同一形状）。
    /// </remarks>
    private sealed class HangingAdapter : LlmAdapter
    {
        /// <inheritdoc />
        public override async IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options)
        {
            yield return new TextDeltaChunk(0, "work");
            await Task.Delay(Timeout.Infinite, options.Signal).ConfigureAwait(false);
            yield return new FinishChunk(StopFinish.Instance);
        }
    }

    /// <summary>立刻说一句话然后正常收尾的假适配器（本片只需要它不挂）。</summary>
    private sealed class OkAdapter : LlmAdapter
    {
        private int _calls;

        /// <summary>跑过的趟数。</summary>
        public int Calls => Volatile.Read(ref _calls);

        /// <inheritdoc />
        public override async IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options)
        {
            _ = Interlocked.Increment(ref _calls);
            yield return new TextDeltaChunk(0, "ok");
            yield return new FinishChunk(StopFinish.Instance);
            await Task.CompletedTask.ConfigureAwait(false);
        }
    }
}
