namespace Dsh.AgentLoop.Tests;

using Dsh.AgentLoop;
using Dsh.Cordis;
using Dsh.Session;

/// <summary>
/// 归档准入的 <c>turn</c> 一族（上游 <c>tests/archive-admission.spec.ts</c> 的 3 条 ＋ 本仓补 2 条）。
/// </summary>
/// <remarks>
/// <para>
/// <b>上游那三条都是经过注册表走的</b>（<c>await ctx.plugin(AgentRegistry)</c> 之后用
/// <c>ctx.agents.register(agent)</c> 铺场景）。本仓这一片**先立判据**，所以那三条改成给
/// <see cref="ArchiveAdmission.InstallTurnArchiveAdmission"/> 直接喂一个查询委托——
/// 它们判的每一件事（报不报 <c>turn</c>、在不在最前、停不停、fibre 拆了还答不答）
/// 都只跟这个函数有关，注册表只是它的装配者。注册表本体那 14 条判据在下一片。
/// </para>
/// <para>
/// <b>两条自有判据各防一件上游判不到的事。</b>
/// </para>
/// <list type="bullet">
/// <item>
/// <see cref="AnswersWithTheStatusSnapshotTakenBeforeTheInnerProvidersRun"/>：上游那句
/// <c>const running = …</c> 写在 <c>await next()</c> 之前，但三条用例里**没有一个内层提供方会改状态**，
/// 所以把查询挪到 <c>next()</c> 之后照样全绿。
/// </item>
/// <item>
/// <see cref="AskingWhatRunsNeverStopsAnything"/>：上游从没断言过"答一次不动手"。
/// 把两个监听器合成一个（答的时候顺手按停止键）能让那三条全绿——而那正是"问"与"停"
/// 两条事件存在的理由。
/// </item>
/// </list>
/// </remarks>
public sealed class ArchiveAdmissionTests
{
    /// <summary>只在代理跑着时报 <c>turn</c>，而且报在更后面的提供方之前。</summary>
    /// <remarks>
    /// <b>四问一答，每一问都不能省。</b> 跑着的那个判"报不报"；空闲的那个判"只看
    /// <see cref="AgentStatus.Running"/>、不看'有没有这个代理'"；查不到的那个判冷会话必须静默放行；
    /// 最后再把跑着的那个翻成空闲、重问一次，判"这条答复不是缓存的"。
    /// </remarks>
    [Fact]
    public async Task ReportsTheTurnFamilyOnlyWhileTheSessionsAgentIsRunningAheadOfLaterProviders()
    {
        var busy = new TestAgent("busy");
        busy.SetStatus(AgentStatus.Running);
        var quiet = new TestAgent("quiet");
        var ctx = new Context();
        ArchiveAdmission.InstallTurnArchiveAdmission(ctx, Lookup(busy, quiet));

        // 一个更靠内层的提供方：它看到的是自己之后的结果，然后把自己的条目接在后面。
        RegisterProbe(ctx);

        Assert.Equal(
            [new SessionActivity { Kind = SessionActivityKinds.Turn }, new SessionActivity { Kind = ProbeKind }],
            await AskAsync(ctx, busy.Id));
        Assert.Equal([new SessionActivity { Kind = ProbeKind }], await AskAsync(ctx, quiet.Id));

        // 没有活代理的会话没有回合可跑。
        Assert.Equal([new SessionActivity { Kind = ProbeKind }], await AskAsync(ctx, new SessionId("cold-or-unknown")));

        busy.SetStatus(AgentStatus.Idle);
        Assert.Equal([new SessionActivity { Kind = ProbeKind }], await AskAsync(ctx, busy.Id));
    }

    /// <summary>取消跑着的回合时用用户原因、不保留待处理输入，而且不碰别的代理。</summary>
    /// <remarks>
    /// <b>三个代理一次判完。</b> 跑着的那个必须有且只有一次取消；空闲的那个与查不到的
    /// 那个都必须一次都没有——只判第一个会让"无条件取消"通过。
    /// </remarks>
    [Fact]
    public async Task CancelsARunningTurnWithTheUserCauseWithoutKeepingTheInboxAndLeavesTheRestAlone()
    {
        var running = new TestAgent("stop-me");
        running.SetStatus(AgentStatus.Running);
        var idle = new TestAgent("already-idle");
        var ctx = new Context();
        ArchiveAdmission.InstallTurnArchiveAdmission(ctx, Lookup(running, idle));

        await StopAsync(ctx, running.Id);
        await StopAsync(ctx, idle.Id);
        await StopAsync(ctx, new SessionId("nobody"));

        var cancel = Assert.Single(running.Cancels);
        Assert.IsType<UserAgentCancel>(cancel.Cause);

        // "没提 keepInbox"而不是"keepInbox 是 false"：归档丢掉排队输入的方式，
        // 与用户按停止键保留排队输入的方式，是两种不同的日志形状。
        Assert.Null(cancel.Options);
        Assert.Empty(idle.Cancels);
    }

    /// <summary>注册它的那个 fiber 一拆，两条事件都不再有人应。</summary>
    /// <remarks>
    /// <b>上游是把注册表整个卸掉</b>（<c>await fiber.dispose()</c>）；本仓这一片把两个监听器
    /// 挂在一个只装着它们的插件 fiber 上，判的是同一件事：监听器的寿命跟着 fiber，
    /// 不是跟着进程。
    /// </remarks>
    [Fact]
    public async Task StopsAnsweringOnceTheRegisteringFiberIsDisposed()
    {
        var watched = new TestAgent("watched");
        watched.SetStatus(AgentStatus.Running);
        var ctx = new Context();

        var fiber = ctx.Plugin(
            new Plugin(
                (inner, _) =>
                {
                    ArchiveAdmission.InstallTurnArchiveAdmission(inner, Lookup(watched));
                    return Effect.None.Instance;
                },
                "turn-archive-admission"));
        await fiber.AwaitAsync();

        Assert.Equal([new SessionActivity { Kind = SessionActivityKinds.Turn }], await AskAsync(ctx, watched.Id));

        await fiber.DisposeAsync();

        Assert.Equal([], await AskAsync(ctx, watched.Id));
        await StopAsync(ctx, watched.Id);
        Assert.Empty(watched.Cancels);
    }

    /// <summary>报的是"问到这一刻"的状态：内层提供方之后把回合收掉，也不改这次答复。</summary>
    /// <remarks>
    /// <para>
    /// <b>上游那句 <c>const running = …</c> 排在 <c>await next()</c> 前面，三条用例都判不到它。</b>
    /// 这里让内层提供方在跑的时候把代理翻成空闲：快照在前，答复里仍然有 <c>turn</c>；
    /// 快照在后，答复就是空表。
    /// </para>
    /// <para>
    /// <b>末尾那一句是夹具的正对照。</b> 少了它，"状态根本没被改"与"改了但答案侥幸没变"
    /// 在断言上长得一样。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task AnswersWithTheStatusSnapshotTakenBeforeTheInnerProvidersRun()
    {
        var busy = new TestAgent("snapshot");
        busy.SetStatus(AgentStatus.Running);
        var ctx = new Context();
        ArchiveAdmission.InstallTurnArchiveAdmission(ctx, Lookup(busy));

        ctx.On(
            WorkspaceEventNames.SessionActivity,
            _ =>
            {
                busy.SetStatus(AgentStatus.Idle);
                return Task.FromResult<IReadOnlyList<SessionActivity>>([]);
            });

        Assert.Equal([new SessionActivity { Kind = SessionActivityKinds.Turn }], await AskAsync(ctx, busy.Id));
        Assert.Equal(AgentStatus.Idle, busy.Status);
    }

    /// <summary>问"有什么在跑"永远不按停止键；同一个代理上真的停一次才会。</summary>
    /// <remarks>
    /// <b>末尾那次停止是正对照。</b> 只断言"问完没有取消"会让一个**根本没接上停止监听器**的
    /// 实现通过——那正是两条事件合流之后最容易出现的错法。
    /// </remarks>
    [Fact]
    public async Task AskingWhatRunsNeverStopsAnything()
    {
        var running = new TestAgent("asked");
        running.SetStatus(AgentStatus.Running);
        var idle = new TestAgent("asked-idle");
        var ctx = new Context();
        ArchiveAdmission.InstallTurnArchiveAdmission(ctx, Lookup(running, idle));

        _ = await AskAsync(ctx, running.Id);
        _ = await AskAsync(ctx, running.Id);
        _ = await AskAsync(ctx, idle.Id);
        _ = await AskAsync(ctx, new SessionId("nobody"));

        Assert.Empty(running.Cancels);
        Assert.Empty(idle.Cancels);

        await StopAsync(ctx, running.Id);
        Assert.Single(running.Cancels);
    }

    /// <summary>探针族的名字。上游靠声明合并给 <c>SessionActivityKindMap</c> 加一个 <c>probe</c>。</summary>
    private const string ProbeKind = "probe";

    /// <summary>造一个按 id 找代理的查询（上游每个用例里那个 <c>ctx.agents</c>）。</summary>
    /// <param name="agents">参与查询的代理。</param>
    /// <returns>查不到的 id 一律给 <see langword="null"/>。</returns>
    private static Func<SessionId, IAgent?> Lookup(params TestAgent[] agents)
    {
        var table = agents.ToDictionary(agent => agent.Id);
        return id => table.GetValueOrDefault(id);
    }

    /// <summary>挂一个更靠内层的提供方，把自己的族接在别人的条目后面。</summary>
    /// <param name="ctx">注册上下文。</param>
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
    /// <param name="ctx">分发上下文。</param>
    /// <param name="sessionId">被问的会话。</param>
    /// <returns>合成的活动清单。</returns>
    private static Task<IReadOnlyList<SessionActivity>> AskAsync(Context ctx, SessionId sessionId) =>
        AgentEvents.SettleAsync<IReadOnlyList<SessionActivity>>(
            ctx.Waterfall(
                WorkspaceEventNames.SessionActivity,
                [new SessionActivityRequest(sessionId)],
                static () => Task.FromResult<IReadOnlyList<SessionActivity>>([])));

    /// <summary>请各提供方停掉自己那一族（上游的 <c>ctx.parallel(…)</c>）。</summary>
    /// <param name="ctx">分发上下文。</param>
    /// <param name="sessionId">被停的会话。</param>
    /// <returns>全部分发完成。</returns>
    private static Task StopAsync(Context ctx, SessionId sessionId) =>
        ctx.ParallelAsync(WorkspaceEventNames.SessionStop, new SessionActivityRequest(sessionId));
}
