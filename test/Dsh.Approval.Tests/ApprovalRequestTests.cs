namespace Dsh.Approval.Tests;

using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Scope;
using Dsh.Session;

/// <summary>
/// <c>ApprovalService.request</c>：回合包住、一对审计、单槽决策、路由、归一化、取消竞速。
/// </summary>
/// <remarks>
/// <para>
/// <b>上游 20 条，逐条 1:1。</b> 除了编号之外还钉住三处**判据自己的形状**：
/// 期望值一律抄上游字面量（那句话在 spec 里是私有常量，不是从源码 import 的）；
/// 审计那一对的顺序与配对是两条不同的事实；"没有第二个人被问"要配正对照
/// （<see cref="Request_ReturnsTheFirstAnsweringListenerOutcome"/> 里第二个监听器装的是
/// 一个**会跑起来就会留下痕迹**的副作用）。
/// </para>
/// <para>
/// <b>两处上游判据在本仓必须换落点，理由都写在各自的 remarks 里：</b>
/// 第 4 条（可选键缺席）只有落在**落盘字节**上才有牙齿，因此它在
/// <c>Dsh.Session.Json.Tests</c> 的 `ApprovalEventJsonTests`；第 8 条（append 失败要抛）
/// 造不出"磁盘写失败"，改用本仓唯一可达的提交点前失败——重入守卫。
/// </para>
/// </remarks>
public sealed class ApprovalRequestTests
{
    /// <summary>上游逐字：不在回合内提问时抛的那句话（它给的三段理由都在里面）。</summary>
    private const string OutsideTurnMessage =
        "approval.request() outside an open turn: the approval/asked + approval/decided audit pair "
        + "must be turn-enclosed (a bare event between turns is crash-tail garbage on reload). "
        + "Ask from inside the turn that needs the decision.";

    /// <summary>夹具默认种子有两条事件（<c>turn/start</c> ＋ <c>user/message</c>），审计从第 2 格起。</summary>
    private const int SeedLength = 2;

    /// <summary>第 1 条：从没开过回合 ⇒ 抛，而且**一个字都没写进日志**。</summary>
    /// <remarks>
    /// <b>顺序是这条判据的全部内容。</b> 先写 <c>approval/asked</c> 再检查回合会让日志里留下
    /// 一个永远配不上对的半边；上游的两条断言（抛 ＋ 零条追加）合起来才判住这件事。
    /// </remarks>
    [Fact]
    public async Task Request_ThrowsBeforeAppendingAnythingWhenNoTurnHasEverOpened()
    {
        var ctx = await Harness.MountedAsync();
        var agent = Harness.IdleAgent();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Harness.Approval(ctx).RequestAsync(Harness.Request(agent)));

        Assert.Equal(OutsideTurnMessage, error.Message);
        Assert.Empty(agent.Session.SnapshotEvents());
    }

    /// <summary>第 2 条：回合之间 ⇒ 同样抛。关掉的回合不满足"被回合包住"。</summary>
    [Fact]
    public async Task Request_ThrowsBetweenTurnsBecauseAClosedTurnDoesNotEncloseThePair()
    {
        var ctx = await Harness.MountedAsync();
        var agent = Harness.ClosedAgent();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Harness.Approval(ctx).RequestAsync(Harness.Request(agent)));

        Assert.Equal(OutsideTurnMessage, error.Message);
        Assert.Empty(Harness.Audit(agent.Session));
    }

    /// <summary>第 3 条：没人应答 ⇒ 失败关闭，但仍然写出成对的两条审计。</summary>
    /// <remarks>
    /// <b>`unavailable` 也是一个"结局"。</b> 它与"日志里只有半边"必须分得开：前者是
    /// "问过了、没人应"，后者是"进程在提问中途死了"。这条判据同时判两件事，缺一条都会让
    /// 事后排障把两种故障混成一种。
    /// </remarks>
    [Fact]
    public async Task Request_FailsClosedToUnavailableWhenNobodyListensAndAuditsThePair()
    {
        var ctx = await Harness.MountedAsync();
        var agent = Harness.Agent();

        var outcome = await Harness.Approval(ctx).RequestAsync(
            Harness.Request(agent, callId: "call-1", reason: "hook says ask"));

        Assert.Equal(ApprovalOutcome.Unavailable, outcome);
        var audit = Harness.Audit(agent.Session, SeedLength);
        Assert.Equal(["approval/asked", "approval/decided"], audit.Select(@event => @event.Type));

        var asked = Assert.IsType<ApprovalAskedEvent>(audit[0]);
        Assert.Equal("echo", asked.ToolName);
        Assert.Equal("call-1", asked.CallId!.Value.Value);
        Assert.Equal("hook says ask", asked.Reason);

        var decided = Assert.IsType<ApprovalDecidedEvent>(audit[1]);
        Assert.Equal(ApprovalOutcome.Unavailable, decided.Outcome);
        Assert.Equal(asked.Id, decided.Id);
    }

    /// <summary>第 4 条（本仓这一半）：提问方没有工具调用时，服务**不编**这两个字段。</summary>
    /// <remarks>
    /// <b>这条在这里只能钉住"服务没编"，落盘那一半在 <c>Dsh.Session.Json.Tests</c>。</b>
    /// 上游判的是 <c>Object.keys(appended[0].data)</c>——JS 的"缺席"与 <c>null</c> 在对象上
    /// 分得开；本仓的 record 上 <see cref="ApprovalAskedEvent.CallId"/> 永远是 <see langword="null"/>
    /// 这一格，"键不存在"只存在于写出去的那份字节里。所以两半各判一次，缺任一半都有人能改坏它。
    /// </remarks>
    [Fact]
    public async Task Request_LeavesTheAbsentOptionalFieldsAbsent()
    {
        var ctx = await Harness.MountedAsync();
        var agent = Harness.Agent();

        await Harness.Approval(ctx).RequestAsync(Harness.Request(agent));

        var asked = Assert.IsType<ApprovalAskedEvent>(Harness.Audit(agent.Session, SeedLength)[0]);
        Assert.Null(asked.CallId);
        Assert.Null(asked.Reason);
    }

    /// <summary>第 5 条：派发与记账借的是**同一个**请求实例，作用域内的监听器收得到。</summary>
    /// <remarks>
    /// <b>判的是 <c>Assert.Same</c>，不是 <c>Equal</c>。</b> 上游的断言也是 <c>toBe</c>：
    /// 中间任何一次"为了安全复制一份"都会让 UI 那一侧看到的 id 与日志里的 id 来源不同，
    /// 而这种漂移在值相等时完全看不出来。
    /// </remarks>
    [Fact]
    public async Task Request_BorrowsTheExactReadonlyRequestForScopedDispatchAndAudit()
    {
        var ctx = await Harness.MountedAsync();
        var agent = Harness.Agent();
        Scope? scope = null;
        var fiber = await ctx.Inject(
            new Dictionary<string, object?>(StringComparer.Ordinal) { [ApprovalService.ServiceName] = null },
            (inner, _) =>
            {
                scope = Scope.Mint(inner, agent);
                return Effect.None.Instance;
            },
            "approval/scope-test").AwaitAsync();

        ApprovalRequest? received = null;
        scope!.Ctx.On(ApprovalService.RequestEvent, args =>
        {
            received = (ApprovalRequest)args[0]!;
            return Task.FromResult(ApprovalOutcome.AllowedOnce);
        });

        var request = Harness.Request(agent, "scoped-tool", "scoped-call", "scoped reason");

        Assert.Equal(ApprovalOutcome.AllowedOnce, await Harness.Approval(ctx).RequestAsync(request));
        Assert.Same(request, received);

        var audit = Harness.Audit(agent.Session, SeedLength);
        Assert.Equal(2, audit.Count);
        var asked = Assert.IsType<ApprovalAskedEvent>(audit[0]);
        Assert.Equal("scoped-tool", asked.ToolName);
        Assert.Equal("scoped-call", asked.CallId!.Value.Value);
        Assert.Equal("scoped reason", asked.Reason);

        var decided = Assert.IsType<ApprovalDecidedEvent>(audit[1]);
        Assert.Equal(ApprovalOutcome.AllowedOnce, decided.Outcome);
        Assert.Equal(asked.Id, decided.Id);

        await fiber.DisposeAsync();
        await scope.DisposeAsync();
    }

    /// <summary>第 6 条：<c>approval/asked</c> 的观察者抛错被容纳，那一对仍然写完。</summary>
    /// <remarks>
    /// <b>这条判的是"提交点之后的失败不许把请求变红"。</b> 上游还断言了一句警告进了日志——
    /// 那句文案在本仓的渲染里是 <c>InvalidOperationException: …</c>（JS 是 <c>Error: …</c>），
    /// 判据钉住本仓的整行，免得"吞掉但不留痕"混过去。
    /// </remarks>
    [Fact]
    public async Task Request_ContainsAnAskedObserverThrowAfterAppendAndStillCompletesThePair()
    {
        var (ctx, store) = await Harness.StoreMountedAsync();
        var session = store.Create(id: new SessionId("asked-observer-throw"));
        session.Append(new TurnStartEvent(1));
        var agent = Harness.Over("asked-observer-throw", session);
        var warnings = Harness.WatchWarnings(ctx);

        ctx.On(SessionStore.EventEvent, args =>
        {
            if (args[1] is ApprovalAskedEvent)
            {
                throw new InvalidOperationException("observer failed after asked append");
            }

            return null;
        });
        ctx.On(ApprovalService.RequestEvent, _ => Task.FromResult(ApprovalOutcome.AllowedOnce));

        Assert.Equal(ApprovalOutcome.AllowedOnce, await Harness.Approval(ctx).RequestAsync(Harness.Request(agent)));

        var audit = Harness.Audit(session, 1);
        Assert.Equal(["approval/asked", "approval/decided"], audit.Select(@event => @event.Type));
        var asked = Assert.IsType<ApprovalAskedEvent>(audit[0]);
        var decided = Assert.IsType<ApprovalDecidedEvent>(audit[1]);
        Assert.Equal(asked.Id, decided.Id);
        Assert.Equal(
            "session \"asked-observer-throw\": session/event listener threw: "
            + "InvalidOperationException: observer failed after asked append",
            Assert.Single(warnings.Messages));
    }

    /// <summary>第 7 条：<c>approval/decided</c> 的观察者抛错同样被容纳，请求照常结算。</summary>
    [Fact]
    public async Task Request_ContainsADecidedObserverThrowAfterAppendAndStillResolves()
    {
        var (ctx, store) = await Harness.StoreMountedAsync();
        var session = store.Create(id: new SessionId("decided-observer-throw"));
        session.Append(new TurnStartEvent(1));
        var agent = Harness.Over("decided-observer-throw", session);
        var warnings = Harness.WatchWarnings(ctx);

        ctx.On(SessionStore.EventEvent, args =>
        {
            if (args[1] is ApprovalDecidedEvent)
            {
                throw new InvalidOperationException("observer failed after decided append");
            }

            return null;
        });
        ctx.On(ApprovalService.RequestEvent, _ => Task.FromResult(ApprovalOutcome.Rejected));

        Assert.Equal(ApprovalOutcome.Rejected, await Harness.Approval(ctx).RequestAsync(Harness.Request(agent)));

        var audit = Harness.Audit(session, 1);
        Assert.Equal(["approval/asked", "approval/decided"], audit.Select(@event => @event.Type));
        var asked = Assert.IsType<ApprovalAskedEvent>(audit[0]);
        var decided = Assert.IsType<ApprovalDecidedEvent>(audit[1]);
        Assert.Equal(asked.Id, decided.Id);
        Assert.Equal(ApprovalOutcome.Rejected, decided.Outcome);
        Assert.Equal(
            "session \"decided-observer-throw\": session/event listener threw: "
            + "InvalidOperationException: observer failed after decided append",
            Assert.Single(warnings.Messages));
    }

    /// <summary>第 8 条：提交点之前的 append 失败要**抛**，不许返回一个没被记下的决定。</summary>
    /// <remarks>
    /// <para>
    /// <b>上游用"磁盘写失败"造这一格，本仓造不出来。</b> <see cref="Session"/> 是封闭类型、
    /// 审批载荷没有可失败的校验，于是提交点之前唯一可达的失败是**重入守卫**：
    /// 在一次 <c>session/event</c> 分发里再 append 一次，`Session` 会在日志增长之前抛。
    /// 判的那件事没变——`RequestAsync` 不吞这个异常，而且日志里没有半边。
    /// </para>
    /// <para>
    /// <b>"没有半边"才是这条判据的牙齿。</b> 只判"抛了"的话，一个
    /// <c>try { append } catch { /* 记一笔算了 */ }</c> 仍然会抛在别处。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task Request_PropagatesAnAppendFailureThatPreventedAuditLogGrowth()
    {
        var (ctx, store) = await Harness.StoreMountedAsync();
        var session = store.Create(id: new SessionId("append-fails"));
        session.Append(new TurnStartEvent(1));
        var agent = Harness.Over("append-fails", session);
        var service = Harness.Approval(ctx);

        Task<ApprovalOutcome>? reentered = null;
        ctx.On(SessionStore.EventEvent, args =>
        {
            if (reentered is null && args[1] is UserMessageEvent)
            {
                reentered = service.RequestAsync(Harness.Request(agent));
            }

            return null;
        });

        session.Append(Harness.UserMessage("trigger"));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => reentered!);
        Assert.Contains("cannot reenter", error.Message, StringComparison.Ordinal);
        Assert.Empty(Harness.Audit(session, 1));
    }

    /// <summary>第 9 条：第一个应答者的结局就是结局，后面的人根本不会被跑到。</summary>
    /// <remarks>
    /// <b>第二个监听器的副作用是"它跑了吗"，不是一个结局。</b> 只判返回值的话，
    /// 一个"先问所有人再取第一个"的实现会照样绿——而它已经把问题问了两次。
    /// </remarks>
    [Fact]
    public async Task Request_ReturnsTheFirstAnsweringListenerOutcome()
    {
        var ctx = await Harness.MountedAsync();
        var agent = Harness.Agent();
        var secondRan = false;

        ctx.On(ApprovalService.RequestEvent, _ => Task.FromResult(ApprovalOutcome.AllowedOnce));
        ctx.On(ApprovalService.RequestEvent, _ =>
        {
            secondRan = true;
            return Task.FromResult(ApprovalOutcome.Rejected);
        });

        Assert.Equal(
            ApprovalOutcome.AllowedOnce,
            await Harness.Approval(ctx).RequestAsync(Harness.Request(agent)));
        Assert.False(secondRan);
    }

    /// <summary>第 10 条：不打算作答的监听器把链交下去，最内层是失败关闭的默认值。</summary>
    [Fact]
    public async Task Request_LetsANonOwningListenerDelegateDownToTheFailClosedDefault()
    {
        var ctx = await Harness.MountedAsync();
        var agent = Harness.Agent();

        ctx.On(ApprovalService.RequestEvent, args => Harness.Next(args)());

        Assert.Equal(
            ApprovalOutcome.Unavailable,
            await Harness.Approval(ctx).RequestAsync(Harness.Request(agent)));
    }

    /// <summary>第 11 条：全局监听器与**匹配的**作用域监听器都收到，别人的作用域收不到。</summary>
    /// <remarks>
    /// <b>顺序也在判据里</b>（<c>global:A</c>、<c>scoped:A</c>、<c>global:B</c>、<c>scoped:B</c>）：
    /// 上游那条 <c>toEqual</c> 是整表比较，于是"多问了一个作用域"与"问的顺序反了"都会红。
    /// </remarks>
    [Fact]
    public async Task Request_DispatchesToGlobalAndMatchingScopedListenersOnly()
    {
        var ctx = await Harness.MountedAsync();
        var agentA = Harness.Agent("agent-a");
        var agentB = Harness.Agent("agent-b");
        Scope? scopeA = null;
        Scope? scopeB = null;
        var fiber = await ctx.Inject(
            new Dictionary<string, object?>(StringComparer.Ordinal) { [ApprovalService.ServiceName] = null },
            (inner, _) =>
            {
                scopeA = Scope.Mint(inner, agentA);
                scopeB = Scope.Mint(inner, agentB);
                return Effect.None.Instance;
            },
            "approval/scopes").AwaitAsync();

        var heard = new List<string>();
        ctx.On(ApprovalService.RequestEvent, args =>
        {
            heard.Add(ReferenceEquals(((ApprovalRequest)args[0]!).Agent, agentA) ? "global:A" : "global:B");
            return Harness.Next(args)();
        });
        scopeA!.Ctx.On(ApprovalService.RequestEvent, args =>
        {
            heard.Add("scoped:A");
            return Harness.Next(args)();
        });
        scopeB!.Ctx.On(ApprovalService.RequestEvent, args =>
        {
            heard.Add("scoped:B");
            return Harness.Next(args)();
        });

        Assert.Equal(
            ApprovalOutcome.Unavailable,
            await Harness.Approval(ctx).RequestAsync(Harness.Request(agentA)));
        Assert.Equal(
            ApprovalOutcome.Unavailable,
            await Harness.Approval(ctx).RequestAsync(Harness.Request(agentB)));

        Assert.Equal(["global:A", "scoped:A", "global:B", "scoped:B"], heard);

        await fiber.DisposeAsync();
        await scopeA.DisposeAsync();
        await scopeB.DisposeAsync();
    }

    /// <summary>第 12 条：路由键是**那个**代理对象，于是只有它自己与它的祖先收得到。</summary>
    /// <remarks>
    /// <para>
    /// <b>上游这一条判的是 <c>carrierKeyOf(this) === agent</c>，本仓判不到。</b>
    /// 上游的监听器是个普通函数，cordis 把 <c>this</c> 绑成携带载体的那个上下文，
    /// 于是它能在监听器里把键读出来；本仓的 <see cref="EventCallback"/> 只收到参数数组，
    /// 载体不在里面（`C300`）。硬要读只能重建一遍服务内部的 <c>Filtered(...).Waterfall</c>——
    /// 那是判我自己的副本，不是判服务。
    /// </para>
    /// <para>
    /// <b>于是改判键的**后果**：自己收得到、祖先收得到、同一个 id 的另一个代理收不到。</b>
    /// 最后那一格是这条判据真正的牙齿——把键从"这个对象"换成"这个 id"，只有它会红。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task Request_KeysTheScopedDispatchToTheExactRequestAgent()
    {
        var ctx = await Harness.MountedAsync();
        var agent = Harness.Agent("agent");
        var twin = Harness.Agent("agent");
        var owner = new object();
        Scope? parent = null;
        Scope? own = null;
        Scope? sibling = null;
        var fiber = await ctx.Inject(
            new Dictionary<string, object?>(StringComparer.Ordinal) { [ApprovalService.ServiceName] = null },
            (inner, _) =>
            {
                parent = Scope.Mint(inner, owner);
                own = Scope.Mint(inner, agent, parent: owner);
                sibling = Scope.Mint(inner, twin);
                return Effect.None.Instance;
            },
            "approval/keyed").AwaitAsync();

        var heard = new List<string>();
        parent!.Ctx.On(ApprovalService.RequestEvent, args =>
        {
            heard.Add("parent");
            return Harness.Next(args)();
        });
        own!.Ctx.On(ApprovalService.RequestEvent, args =>
        {
            heard.Add("own");
            return Harness.Next(args)();
        });
        sibling!.Ctx.On(ApprovalService.RequestEvent, args =>
        {
            heard.Add("twin");
            return Harness.Next(args)();
        });

        Assert.Equal(
            ApprovalOutcome.Unavailable,
            await Harness.Approval(ctx).RequestAsync(Harness.Request(agent)));

        Assert.Equal(["parent", "own"], heard);

        await fiber.DisposeAsync();
        await parent.DisposeAsync();
        await own.DisposeAsync();
        await sibling.DisposeAsync();
    }

    /// <summary>第 13 条：异步抛的应答者 ⇒ <c>unavailable</c>，而且这一对仍然写完。</summary>
    [Fact]
    public async Task Request_ContainsAThrowingAnswererAsUnavailable()
    {
        var ctx = await Harness.MountedAsync();
        var agent = Harness.Agent();

        ctx.On(ApprovalService.RequestEvent, _ =>
            Task.FromException<ApprovalOutcome>(new InvalidOperationException("transport died")));

        Assert.Equal(
            ApprovalOutcome.Unavailable,
            await Harness.Approval(ctx).RequestAsync(Harness.Request(agent)));

        var decided = Assert.IsType<ApprovalDecidedEvent>(Harness.Audit(agent.Session, SeedLength)[1]);
        Assert.Equal(ApprovalOutcome.Unavailable, decided.Outcome);
    }

    /// <summary>第 14 条：回答一个不在词表里的值 ⇒ 归一成 <c>unavailable</c>，不泄漏进调用方。</summary>
    /// <remarks>
    /// <b>接缝不许把"外面随便答了什么"漏进调用方的穷尽 <c>switch</c>。</b>
    /// 上游的注释写得很直白：JS 的应答者可以返回任何东西。
    /// </remarks>
    [Fact]
    public async Task Request_NormalizesARogueNonVocabularyAnswerToUnavailable()
    {
        var ctx = await Harness.MountedAsync();
        var agent = Harness.Agent();

        ctx.On(ApprovalService.RequestEvent, _ => Task.FromResult<object?>("yolo"));

        Assert.Equal(
            ApprovalOutcome.Unavailable,
            await Harness.Approval(ctx).RequestAsync(Harness.Request(agent)));
    }

    /// <summary>第 15 条：信号已经中止 ⇒ 立刻结算 <c>cancelled</c>，**一个应答者都不问**。</summary>
    /// <remarks>
    /// <b>"没问"要配一个会留下痕迹的应答者。</b> 只判返回值的话，一个"先问了再丢掉答案"的
    /// 实现照样绿——而它已经把问题推送给了用户。
    /// </remarks>
    [Fact]
    public async Task Request_SettlesCancelledImmediatelyOnAnAlreadyAbortedSignalWithoutAskingAnyone()
    {
        var ctx = await Harness.MountedAsync();
        var agent = Harness.Agent();
        var asked = false;

        ctx.On(ApprovalService.RequestEvent, _ =>
        {
            asked = true;
            return Task.FromResult(ApprovalOutcome.AllowedOnce);
        });

        var controller = new AbortController();
        Assert.True(controller.Abort("withdrawn before asking"));

        var outcome = await Harness.Approval(ctx).RequestAsync(
            Harness.Request(agent, signal: controller.Signal));

        Assert.Equal(ApprovalOutcome.Cancelled, outcome);
        Assert.False(asked);
        var audit = Harness.Audit(agent.Session, SeedLength);
        Assert.Equal(["approval/asked", "approval/decided"], audit.Select(@event => @event.Type));
        Assert.Equal(ApprovalOutcome.Cancelled, Assert.IsType<ApprovalDecidedEvent>(audit[1]).Outcome);
    }

    /// <summary>第 16 条：问到一半被取消 ⇒ <c>cancelled</c>，**晚到的答案被丢弃**。</summary>
    /// <remarks>
    /// <b>"晚到的答案被丢弃"由构造保证，于是判据要给它一个确定的落地点。</b>
    /// 上游是 <c>settleLate?.(...)</c> 之后再排一个微任务；本仓的续体跑在线程池上，
    /// 所以这里等一小段时间——**只会等得更久，不会等到假绿**，而它会红的情形是
    /// "第二次落的 <c>approval/decided</c> 出现了"。
    /// </remarks>
    [Fact]
    public async Task Request_ResolvesCancelledWhenTheSignalAbortsMidQuestionAndDiscardsTheLateAnswer()
    {
        var ctx = await Harness.MountedAsync();
        var agent = Harness.Agent();
        var late = new TaskCompletionSource<ApprovalOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);

        ctx.On(ApprovalService.RequestEvent, _ => late.Task);

        var controller = new AbortController();
        var pending = Harness.Approval(ctx).RequestAsync(Harness.Request(agent, signal: controller.Signal));

        Assert.True(controller.Abort("the asker withdrew"));
        Assert.Equal(ApprovalOutcome.Cancelled, await pending);

        late.SetResult(ApprovalOutcome.AllowedOnce);
        await Task.Delay(50);

        var decided = Harness.Audit(agent.Session, SeedLength).OfType<ApprovalDecidedEvent>().ToArray();
        Assert.Single(decided);
        Assert.Equal(ApprovalOutcome.Cancelled, decided[0].Outcome);
    }

    /// <summary>第 17 条：取消之后**晚到的拒绝**同样被丢弃，而且不许把失败漏出来。</summary>
    /// <remarks>
    /// <b>"unhandled rejection" 在本仓没有对等物。</b> .NET 上一条没人等的失败任务只是
    /// 触发 <c>TaskScheduler.UnobservedTaskException</c>，不会像 Node 那样让进程退出，
    /// 也不在判据可及的范围内（`C301`）。于是这条在本仓判它可观测的那一半：
    /// 结局仍是 <c>cancelled</c>、审计仍只有一对、请求本身没变成失败。
    /// </remarks>
    [Fact]
    public async Task Request_DiscardsALateRejectionAfterAbort()
    {
        var ctx = await Harness.MountedAsync();
        var agent = Harness.Agent();
        var late = new TaskCompletionSource<ApprovalOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);

        ctx.On(ApprovalService.RequestEvent, _ => late.Task);

        var controller = new AbortController();
        var pending = Harness.Approval(ctx).RequestAsync(Harness.Request(agent, signal: controller.Signal));

        Assert.True(controller.Abort("withdrawn"));
        Assert.Equal(ApprovalOutcome.Cancelled, await pending);

        late.SetException(new InvalidOperationException("answered too late"));
        await Task.Delay(50);

        var audit = Harness.Audit(agent.Session, SeedLength);
        Assert.Equal(["approval/asked", "approval/decided"], audit.Select(@event => @event.Type));
        Assert.Equal(ApprovalOutcome.Cancelled, Assert.IsType<ApprovalDecidedEvent>(audit[1]).Outcome);
    }

    /// <summary>第 18 条：信号一直不中止 ⇒ 答案就是答案。</summary>
    /// <remarks>
    /// <b>这条是第 16/17 条的正对照。</b> "取消赢了"与"根本没有取消发生"必须分得开，
    /// 否则一个"只要挂了信号就返回 <c>cancelled</c>"的实现会同时通过那两条。
    /// </remarks>
    [Fact]
    public async Task Request_ResolvesTheAnswerWhenTheSignalNeverAborts()
    {
        var ctx = await Harness.MountedAsync();
        var agent = Harness.Agent();

        ctx.On(ApprovalService.RequestEvent, _ => Task.FromResult(ApprovalOutcome.Rejected));

        var controller = new AbortController();

        Assert.Equal(
            ApprovalOutcome.Rejected,
            await Harness.Approval(ctx).RequestAsync(Harness.Request(agent, signal: controller.Signal)));
    }

    /// <summary>第 19 条：每次提问一个新 id。</summary>
    /// <remarks>
    /// <b>两次提问来自同一条会话、同一个工具名。</b> 只判"两个 id 非空"没有牙齿——
    /// 要判的是它们**不相等**，否则两次重试会被记成同一对审计。
    /// </remarks>
    [Fact]
    public async Task Request_IssuesAFreshIdPerRequest()
    {
        var ctx = await Harness.MountedAsync();
        var agent = Harness.Agent();
        var service = Harness.Approval(ctx);

        await service.RequestAsync(Harness.Request(agent));
        await service.RequestAsync(Harness.Request(agent));

        var ids = Harness.Audit(agent.Session, SeedLength)
            .OfType<ApprovalAskedEvent>()
            .Select(asked => asked.Id)
            .ToArray();
        Assert.Equal(2, ids.Length);
        Assert.NotEqual(ids[0], ids[1]);
    }

    /// <summary>第 20 条：插件卸载之后它注册的应答者从链上消失（HMR 安全）。</summary>
    /// <remarks>
    /// <b>这条判的是"卸载真的摘干净了"，不是"卸载之后请求还能跑"。</b>
    /// 前者需要一次能成功作答的对照：先绿（有人答）、卸载、再问 ⇒ 失败关闭。
    /// </remarks>
    [Fact]
    public async Task Request_DropsADisposedPluginListenerFromTheChain()
    {
        var ctx = await Harness.MountedAsync();
        var agent = Harness.Agent();
        var fiber = await ctx.Plugin(
            new Plugin(
                (inner, _) =>
                {
                    inner.On(ApprovalService.RequestEvent, _ => Task.FromResult(ApprovalOutcome.AllowedOnce));
                    return Effect.None.Instance;
                },
                "approval/hmr-answerer")).AwaitAsync();

        Assert.Equal(
            ApprovalOutcome.AllowedOnce,
            await Harness.Approval(ctx).RequestAsync(Harness.Request(agent)));

        await fiber.DisposeAsync();

        Assert.Equal(
            ApprovalOutcome.Unavailable,
            await Harness.Approval(ctx).RequestAsync(Harness.Request(agent)));
    }

    /// <summary>本仓自有：应答者**同步**返回一个结局（不是任务）也要被采信。</summary>
    /// <remarks>
    /// <b>上游没有这条判据。</b> JS 那边 <c>waterfall</c> 的返回值可以是裸值，所以
    /// "监听器直接 <c>return 'allowed-once'</c>"是合法形状；上游的 20 条里没有一条走到它。
    /// 本仓的 <c>SettleAsync</c> 为它留了 <c>case ApprovalOutcome direct</c> 一支——
    /// 删掉那一支，这条判据是唯一会红的地方。
    /// </remarks>
    [Fact]
    public async Task Request_AcceptsASynchronousOutcomeFromAnAnswerer()
    {
        var ctx = await Harness.MountedAsync();
        var agent = Harness.Agent();

        ctx.On(ApprovalService.RequestEvent, _ => (object)ApprovalOutcome.AllowedOnce);

        Assert.Equal(
            ApprovalOutcome.AllowedOnce,
            await Harness.Approval(ctx).RequestAsync(Harness.Request(agent)));
    }

    /// <summary>本仓自有：应答者返回 <c>Task&lt;object?&gt;</c> 且里面装的是结局 ⇒ 采信。</summary>
    /// <remarks>
    /// <b><c>Task&lt;T&gt;</c> 不协变，所以这是与上一条**不同的**一支。</b>
    /// 本仓的监听器签名返回 <c>object?</c>，于是"装箱的 <c>Task&lt;object?&gt;</c>"是
    /// 最常见的写法（也是最容易被读成"没有决定"的那一种）。删掉 <c>Task&lt;object?&gt;</c>
    /// 那一支、或把它一律当 <c>unavailable</c>，这条判据是唯一会红的地方。
    /// </remarks>
    [Fact]
    public async Task Request_AcceptsAnOutcomeBoxedInsideATaskOfObject()
    {
        var ctx = await Harness.MountedAsync();
        var agent = Harness.Agent();

        ctx.On(ApprovalService.RequestEvent, _ => Task.FromResult<object?>((object)ApprovalOutcome.AllowedOnce));

        Assert.Equal(
            ApprovalOutcome.AllowedOnce,
            await Harness.Approval(ctx).RequestAsync(Harness.Request(agent)));
    }

    /// <summary>本仓自有：**强转出来的**枚举值不在词表里，同样归一成 <c>unavailable</c>。</summary>
    /// <remarks>
    /// <b>这是与上游第 14 条不同的输入。</b> 上游只有"回答了一个字符串"这一种越界方式；
    /// C# 的枚举没有封闭性，<c>(ApprovalOutcome)7</c> 是一个**类型正确、词表之外**的值。
    /// 判据落在 <c>ApprovalOutcomes.All.Contains</c> 上：把它改成"枚举一定合法"，这条红。
    /// </remarks>
    [Fact]
    public async Task Request_NormalizesACastEnumerationOutsideTheVocabulary()
    {
        var ctx = await Harness.MountedAsync();
        var agent = Harness.Agent();

        ctx.On(ApprovalService.RequestEvent, _ => Task.FromResult((ApprovalOutcome)7));

        Assert.Equal(
            ApprovalOutcome.Unavailable,
            await Harness.Approval(ctx).RequestAsync(Harness.Request(agent)));
    }
}
