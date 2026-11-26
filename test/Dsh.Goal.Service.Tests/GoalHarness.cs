namespace Dsh.Goal.Service.Tests;

using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Goal.Domain;
using Dsh.Session;
using Dsh.Session.Projection;

/// <summary>判据用的活代理替身：只实现 goal 服务真正读到的那几格。</summary>
/// <remarks>
/// <b>会话是外面给的，不是自己 <c>Session.Create</c> 的。</b> 分离会话没有发布接缝 ⇒
/// <c>session/event</c> 根本不发 ⇒ 投影不被驱动（§638）。夹具必须让代理挂在一个
/// <see cref="SessionStore"/> 创建的会话上。
/// </remarks>
internal sealed class GoalTestAgent(SessionId id, Session session, Context ctx) : IAgent
{
    /// <inheritdoc />
    public SessionId Id { get; } = id;

    /// <inheritdoc />
    public AgentOptions Options { get; init; } = new();

    /// <inheritdoc />
    public Session Session { get; } = session;

    /// <inheritdoc />
    public IInbox Inbox => throw new NotSupportedException("goal tests hold no pending input");

    /// <inheritdoc />
    public AgentStatus Status => AgentStatus.Idle;

    /// <inheritdoc />
    public Context Ctx { get; } = ctx;

    /// <inheritdoc />
    public void Cancel(AgentCancelCause cause, CancelOptions? options = null) => throw new NotSupportedException();

    /// <inheritdoc />
    public Task WhenIdleAsync() => Task.CompletedTask;

    /// <inheritdoc />
    public Task<T> RunMaintenanceAsync<T>(Func<CancellationToken, Task<T>> task) => task(CancellationToken.None);

    /// <inheritdoc />
    public void Send(UserMessage message, InboxTarget target, bool wakeup) => throw new NotSupportedException();

    /// <inheritdoc />
    public void Followup(UserMessage message) => throw new NotSupportedException();

    /// <inheritdoc />
    public void Steer(UserMessage message) => throw new NotSupportedException();

    /// <inheritdoc />
    public void Inject(UserMessage message) => throw new NotSupportedException();
}

/// <summary>goal 服务的判据夹具：真 <see cref="AgentRegistry"/> ＋ 真投影注册表 ＋ 真会话存储。</summary>
internal sealed class GoalHarness
{
    private GoalHarness(Context ctx, SessionStore store, GoalService service, AgentRegistry agents)
    {
        Ctx = ctx;
        Store = store;
        Service = service;
        Agents = agents;
    }

    public Context Ctx { get; }

    public SessionStore Store { get; }

    public GoalService Service { get; }

    public AgentRegistry Agents { get; }

    /// <summary>装载全套但**保留 goal 的 fiber**（HMR 卸载判据要 <c>DisposeAsync</c> 它）。</summary>
    /// <param name="config">可选的部署默认上限。</param>
    public static async Task<(GoalHarness Harness, GoalTestAgent Agent, Fiber GoalFiber)> StartWithFiberAsync(
        double? defaultMaxGoalRounds = null)
    {
        var ctx = new Context();
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
        await ctx.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();
        await ctx.Plugin(AgentRegistry.Plugin).AwaitAsync();

        var config = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (defaultMaxGoalRounds is { } cap)
        {
            config["defaultMaxGoalRounds"] = cap;
        }

        var fiber = await ctx.Plugin(GoalService.Plugin, config).AwaitAsync();

        var service = ctx.Get<GoalService>(GoalService.ServiceName)
            ?? throw new InvalidOperationException("goal service is not registered");
        var store = ctx.Get<SessionStore>(SessionStore.ServiceName)
            ?? throw new InvalidOperationException("session store is not registered");
        var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)
            ?? throw new InvalidOperationException("agent registry is not registered");

        var harness = new GoalHarness(ctx, store, service, agents);
        var agent = await harness.AddAgentAsync("goal-hmr");
        return (harness, agent, fiber);
    }

    /// <summary>装载 registry / 投影 / goal，再挂一个真会话上的活代理。</summary>
    /// <param name="defaultMaxGoalRounds">部署默认上限；<see langword="null"/> 表示不写这一项。</param>
    public static async Task<(GoalHarness Harness, GoalTestAgent Agent)> StartAsync(
        double? defaultMaxGoalRounds = null)
    {
        var ctx = new Context();
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
        await ctx.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();
        await ctx.Plugin(AgentRegistry.Plugin).AwaitAsync();
        var config = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (defaultMaxGoalRounds is { } cap)
        {
            config["defaultMaxGoalRounds"] = cap;
        }

        await ctx.Plugin(GoalService.Plugin, config).AwaitAsync();

        var service = ctx.Get<GoalService>(GoalService.ServiceName)
            ?? throw new InvalidOperationException("goal service is not registered");
        var store = ctx.Get<SessionStore>(SessionStore.ServiceName)
            ?? throw new InvalidOperationException("session store is not registered");
        var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)
            ?? throw new InvalidOperationException("agent registry is not registered");

        var harness = new GoalHarness(ctx, store, service, agents);
        var agent = await harness.AddAgentAsync("goal-test");
        return (harness, agent);
    }

    /// <summary>在一个已存在的会话上挂一个活代理（用于 fork 出来的子会话）。</summary>
    /// <remarks><b>代理 id 必须等于会话 id</b>（<see cref="AgentRegistry"/> 的登记判据）；fork 出来的子会话自带 id。</remarks>
    public async Task<GoalTestAgent> AddAgentOnAsync(Session session)
    {
        var agent = new GoalTestAgent(session.Id, session, Ctx);
        var registration = Agents.Register(agent);
        await registration.Settled;
        return agent;
    }

    /// <summary>追加一条被接纳的 goal 回合（一个完整的 user-message 回合）。</summary>
    /// <param name="agent">目标会话所属的代理。</param>
    /// <param name="reference">当前目标 ref。</param>
    /// <param name="round">回合号。</param>
    /// <remarks>
    /// <b>必须是一个平衡的回合</b>（turn/start → user/message → turn/end）：goal 折叠只认
    /// 带 <c>goal</c> 来源的 <c>user/message</c>，而表面规则要求它处在一个已开的回合里。
    /// </remarks>
    public void AppendRound(GoalTestAgent agent, GoalRef reference, int round)
    {
        var session = agent.Session;
        var turn = NextTurn(session);
        session.Append(new TurnStartEvent(turn));
        session.Append(new UserMessageEvent(Messages.CreateUserMessage(
            [new TextBlock($"round {round}")],
            new GoalRoundSource(reference.Id, reference.Revision, round)))
        {
            SurfaceOp = SurfaceOp.Append,
        });
        session.Append(new TurnEndEvent(turn, new CompletedTurnEnd()));
    }

    private static long NextTurn(Session session)
    {
        long max = 0;
        foreach (var evt in session.SnapshotEvents())
        {
            if (evt is TurnStartEvent start && start.Turn > max)
            {
                max = start.Turn;
            }
        }

        return max + 1;
    }

    /// <summary>在 store 创建的会话上挂一个活代理（有发布接缝）。</summary>
    public async Task<GoalTestAgent> AddAgentAsync(string rawId)
    {
        var id = new SessionId(rawId);
        var session = Store.Create(Ctx, id);
        var agent = new GoalTestAgent(id, session, Ctx);
        var registration = Agents.Register(agent);
        await registration.Settled;
        return agent;
    }
}
