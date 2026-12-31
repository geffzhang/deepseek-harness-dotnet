namespace Dsh.AgentLoop.Tests;

using System.Text.Json.Nodes;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Session;
using Dsh.Session.Projection;

/// <summary>
/// 归档准入的 <c>subagent</c> 一族（上游 <c>tests/archive-admission.spec.ts</c> 的
/// <c>Subagent archive admission</c> 三段六条 ＋ 本仓补 1 条生产装配判据）。
/// </summary>
/// <remarks>
/// <para>
/// <b>上游经 <c>ctx.agents.register(agent)</c> 与 <c>sessionQuery</c> 铺场景；本仓这一片照
/// <c>turn</c> 一族的老办法先立判据——给 <see cref="ArchiveAdmission.InstallSubagentArchiveAdmission"/>
/// 直接喂一个枚举委托，替身代理自带头字段与描述符事件。标签直接读活会话自己的事件
/// （上游经 <c>sessionQuery.observeSession</c> 的观察切片），等价后果相同、形态差按 §198 记边界。
/// </para>
/// <para>
/// <b>生产装配在 <see cref="SubagentRuntime"/> 的构造里</b>（上游是
/// <c>ctx.inject(['agents'], agentsCtx => install(agentsCtx))</c>），由
/// <see cref="SubagentRuntimeInstallsTheFamilyAgainstTheLiveRegistry"/> 直呼真装配钉住。
/// </para>
/// </remarks>
public sealed class SubagentArchiveAdmissionTests
{
    /// <summary>按耐久血缘报任意深度的在跑后代、带描述符标签；fork 永远不进这一族。</summary>
    /// <remarks>
    /// <b>四问一答。</b> 孙辈在跑而子辈空闲判"逐深度收集"；子辈翻成在跑后带标签判"标签来自
    /// 耐久描述符"；fork 在跑判"origin 缺席的独立会话不拖住来源"；冷会话判静默放行。
    /// </remarks>
    [Fact]
    public async Task ReportsRunningDescendantsByDurableLineageAtAnyDepthWithLabelsButNeverForks()
    {
        var ctx = new Context();
        var parent = new SessionId("parent");
        var childSession = ChildSession("child", parent);
        childSession.Append(DescriptorEvent("reviewer"));
        var child = new TestAgent("child", session: childSession);
        var grandchild = new TestAgent("grandchild", session: ChildSession("grandchild", child.Id));
        grandchild.SetStatus(AgentStatus.Running);
        var fork = new TestAgent("fork", session: ChildSession("fork", parent, origin: false));
        fork.SetStatus(AgentStatus.Running);
        ArchiveAdmission.InstallSubagentArchiveAdmission(ctx, () => new IAgent[] { child, grandchild, fork });
        RegisterProbe(ctx);

        var answer = await AskAsync(ctx, parent);
        Assert.Equal(2, answer.Count);
        AssertSubagentActivity(answer[0], ("grandchild", null));
        Assert.Equal(ProbeKind, answer[1].Kind);

        child.SetStatus(AgentStatus.Running);
        var again = await AskAsync(ctx, parent);
        Assert.Equal(2, again.Count);
        AssertSubagentActivity(again[0], ("child", "reviewer"), ("grandchild", null));
        Assert.Equal(ProbeKind, again[1].Kind);

        Assert.Equal(new[] { ProbeKind }, (await AskAsync(ctx, fork.Id)).Select(activity => activity.Kind).ToArray());
        Assert.Equal(
            new[] { ProbeKind },
            (await AskAsync(ctx, new SessionId("cold-or-unknown"))).Select(activity => activity.Kind).ToArray());
    }

    /// <summary>描述符损坏时只按 id 点名，报告不能陪着数据一起坏掉。</summary>
    /// <remarks>
    /// <b>损坏方式对齐上游第二条：</b> 当前版本的载荷、但 label 不是字符串——解析必须抛，
    /// 抛了也被活动条目吃掉、退回 id-only。缺席描述符的 id-only 由上一判据的孙辈覆盖。
    /// </remarks>
    [Fact]
    public async Task NamesAChildByIdAloneWithADamagedDescriptor()
    {
        var ctx = new Context();
        var parent = new SessionId("damaged-parent");
        var damagedSession = ChildSession("damaged-child", parent);
        damagedSession.Append(new UnknownSessionEvent(
            SubagentDescriptors.EventType,
            JsonNodes.From(new JsonObject
            {
                ["version"] = SubagentDescriptors.Version,
                ["mode"] = "continuable",
                ["provider"] = "spawn",
                ["label"] = 7,
            })));
        var damaged = new TestAgent("damaged-child", session: damagedSession);
        damaged.SetStatus(AgentStatus.Running);
        ArchiveAdmission.InstallSubagentArchiveAdmission(ctx, () => [damaged]);

        AssertSubagentActivity(Assert.Single(await AskAsync(ctx, parent)), ("damaged-child", null));
    }

    /// <summary>互相把对方当父的损坏头链只访问一次：报告要终止，不能挂死。</summary>
    [Fact]
    public async Task VisitsADamagedLineageThatLoopsOnlyOnce()
    {
        var ctx = new Context();
        var first = new TestAgent("loop-a", session: ChildSession("loop-a", new SessionId("loop-b")));
        var second = new TestAgent("loop-b", session: ChildSession("loop-b", new SessionId("loop-a")));
        second.SetStatus(AgentStatus.Running);
        ArchiveAdmission.InstallSubagentArchiveAdmission(ctx, () => new IAgent[] { first, second });

        AssertSubagentActivity(Assert.Single(await AskAsync(ctx, first.Id)), ("loop-b", null));
    }

    /// <summary>按父代理的方式取消在跑后代；空闲孩子与 fork 都不碰。</summary>
    /// <remarks>
    /// <b>三个代理一次判完，外加一个无主会话。</b> 取消原因必须是 <see cref="ParentAgentCancel"/>
    /// （不是 <see cref="UserAgentCancel"/>——那是 <c>turn</c> 族对父自己回合的语义）、
    /// 不带取消选项；空闲与 fork 一次都不能有。
    /// </remarks>
    [Fact]
    public async Task CancelsRunningDescendantsAsTheirParentAndLeavesIdleChildrenAndForksAlone()
    {
        var ctx = new Context();
        var parent = new SessionId("stop-me");
        var runningChild = new TestAgent("stop-child", session: ChildSession("stop-child", parent));
        runningChild.SetStatus(AgentStatus.Running);
        var idleChild = new TestAgent("idle-child", session: ChildSession("idle-child", parent));
        var fork = new TestAgent("stop-fork", session: ChildSession("stop-fork", parent, origin: false));
        fork.SetStatus(AgentStatus.Running);
        ArchiveAdmission.InstallSubagentArchiveAdmission(ctx, () => new IAgent[] { runningChild, idleChild, fork });

        await StopAsync(ctx, parent);
        await StopAsync(ctx, new SessionId("nobody"));

        var cancel = Assert.Single(runningChild.Cancels);
        Assert.IsType<ParentAgentCancel>(cancel.Cause);
        Assert.Null(cancel.Options);
        Assert.Empty(idleChild.Cancels);
        Assert.Empty(fork.Cancels);
    }

    /// <summary>一个孩子拒绝取消，其余的仍要被请停，并留一条警告。</summary>
    [Fact]
    public async Task KeepsAskingTheRemainingDescendantsToStopWhenOneCancelThrows()
    {
        var ctx = new Context();
        var parent = new SessionId("stubborn");
        var stubborn = new TestAgent("stubborn-child", session: ChildSession("stubborn-child", parent),
            throwsOnCancel: true);
        stubborn.SetStatus(AgentStatus.Running);
        var quiet = new TestAgent("quiet-child", session: ChildSession("quiet-child", parent));
        quiet.SetStatus(AgentStatus.Running);
        ArchiveAdmission.InstallSubagentArchiveAdmission(ctx, () => new IAgent[] { stubborn, quiet });

        await StopAsync(ctx, parent);

        var cancel = Assert.Single(quiet.Cancels);
        Assert.IsType<ParentAgentCancel>(cancel.Cause);
        Assert.Contains(
            ctx.Logger.Errors,
            entry => entry.Level == LogLevel.Warning
                && entry.Message.Contains("cancelling \"stubborn-child\"", StringComparison.Ordinal));
    }

    /// <summary>注册它的那个 fiber 一拆，两条事件都不再有人应。</summary>
    [Fact]
    public async Task StopsAnsweringOnceTheRegisteringFiberIsDisposed()
    {
        var ctx = new Context();
        var parent = new SessionId("watched");
        var child = new TestAgent("watched-child", session: ChildSession("watched-child", parent));
        child.SetStatus(AgentStatus.Running);
        var fiber = ctx.Plugin(new Plugin(
            (inner, _) =>
            {
                ArchiveAdmission.InstallSubagentArchiveAdmission(inner, () => [child]);
                return Effect.None.Instance;
            },
            "subagent-archive-admission"));
        await fiber.AwaitAsync();

        AssertSubagentActivity(Assert.Single(await AskAsync(ctx, parent)), ("watched-child", null));

        await fiber.DisposeAsync();

        Assert.Empty(await AskAsync(ctx, parent));
        await StopAsync(ctx, parent);
        Assert.Empty(child.Cancels);
    }

    /// <summary>生产装配直呼：<see cref="SubagentRuntime"/> 构造即把这一族挂上，按注册表报在跑后代。</summary>
    /// <remarks>
    /// <b>这一条判的是"装配"而不是"行为"。</b> 行为六条都在委托直呼上；少了它，
    /// 忘掉在构造里挂 <c>install</c> 也能全绿——而桌面宿主是经 <see cref="SubagentRuntime.Plugin"/>
    /// 装的，监听器寿命跟着那个 fiber，正是上游 <c>ctx.inject(['agents'], …)</c> 的等价位置。
    /// </remarks>
    [Fact]
    public async Task SubagentRuntimeInstallsTheFamilyAgainstTheLiveRegistry()
    {
        var ctx = new Context();
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
        await ctx.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();
        await ctx.Plugin(AgentRegistry.Plugin).AwaitAsync();
        var registry = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
        _ = new SubagentRuntime(ctx);
        var parent = new SessionId("wired-parent");
        var child = new TestAgent("wired-child", session: ChildSession("wired-child", parent));
        child.SetStatus(AgentStatus.Running);
        registry.Enter(child, owner: null);

        AssertSubagentActivity(Assert.Single(await AskAsync(ctx, parent)), ("wired-child", null));
    }

    /// <summary>探针族的名字。上游靠声明合并给 <c>SessionActivityKindMap</c> 加一个 <c>probe</c>。</summary>
    private const string ProbeKind = "probe";

    /// <summary>
    /// 断言一条 <c>subagent</c> 族活动：族名与逐条 (id, label)。
    /// </summary>
    /// <remarks>
    /// <see cref="SessionActivity"/> 是记录，但它的 <see cref="SessionActivity.Items"/> 是列表——
    /// 记录相等对列表走引用比较，所以逐字段比，与 <c>turn</c> 族判据"Items 为 null 才能整记录比"互补。
    /// </remarks>
    private static void AssertSubagentActivity(SessionActivity activity, params (string Id, string? Label)[] items)
    {
        Assert.Equal(SessionActivityKinds.Subagent, activity.Kind);
        Assert.Equal(items, activity.Items!.Select(item => (item.Id, (string?)item.Label)));
    }

    /// <summary>造一个带耐久血缘头的子会话（上游 <c>childOf</c> 的头部分）。</summary>
    private static Session ChildSession(string id, SessionId parent, bool origin = true) =>
        Session.Create(new SessionId(id), header: new SessionHeader
        {
            Id = new SessionId(id),
            CreatedAt = 0,
            IsSeeded = false,
            ParentSession = parent,
            IsSubagentOrigin = origin,
        });

    /// <summary>造一条带标签的描述符事件（上游 <c>childOf</c> 的 append 部分）。</summary>
    private static UnknownSessionEvent DescriptorEvent(string label)
    {
        var descriptor = SubagentDescriptors.Snapshot(new SubagentDescriptor
        {
            Mode = SubagentDescriptorMode.Continuable,
            Provider = "spawn",
            Label = label,
        });
        return new UnknownSessionEvent(
            SubagentDescriptors.EventType,
            JsonNodes.From(SubagentDescriptors.ToPayload(descriptor)));
    }

    /// <summary>挂一个更靠内层的提供方，把自己的族接在别人的条目后面。</summary>
    private static void RegisterProbe(Context ctx)
    {
        ctx.On(
            WorkspaceEventNames.SessionActivity,
            args =>
            {
                var next = (Func<object?>)args[^1]!;
                return AppendProbeAsync(next);
            });
    }

    private static async Task<object?> AppendProbeAsync(Func<object?> next)
    {
        var rest = await AgentEvents
            .SettleAsync<IReadOnlyList<SessionActivity>>(next())
            .ConfigureAwait(false);
        var composed = new List<SessionActivity>(rest) { new() { Kind = ProbeKind } };
        return composed;
    }

    /// <summary>问一次"这个会话还有什么在跑"（上游的 <c>ctx.waterfall(…)</c>）。</summary>
    private static Task<IReadOnlyList<SessionActivity>> AskAsync(Context ctx, SessionId sessionId) =>
        AgentEvents.SettleAsync<IReadOnlyList<SessionActivity>>(
            ctx.Waterfall(
                WorkspaceEventNames.SessionActivity,
                [new SessionActivityRequest(sessionId)],
                static () => Task.FromResult<IReadOnlyList<SessionActivity>>([])));

    /// <summary>请各提供方停掉自己那一族（上游的 <c>ctx.parallel(…)</c>）。</summary>
    private static Task StopAsync(Context ctx, SessionId sessionId) =>
        ctx.ParallelAsync(WorkspaceEventNames.SessionStop, new SessionActivityRequest(sessionId));
}
