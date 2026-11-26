namespace Dsh.Goal.Command.Tests;

using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Commands;
using Dsh.Cordis;
using Dsh.Goal.Domain;
using Dsh.Goal.Service;
using Dsh.Session;
using Dsh.Session.Projection;

/// <summary>判据用的活代理替身：只实现命令链路真正读到的那几格。</summary>
/// <remarks>
/// <b>会话是外面给的，不是自己 <c>Session.Create</c> 的。</b> 分离会话没有发布接缝 ⇒
/// <c>session/event</c> 根本不发 ⇒ 投影不被驱动（§638）。`/goal` 的执行体读的就是投影，
/// 于是夹具必须让代理挂在一个 <see cref="SessionStore"/> 创建的会话上。
/// </remarks>
internal sealed class CommandTestAgent(SessionId id, Session session, Context ctx) : IAgent
{
    /// <inheritdoc />
    public SessionId Id { get; } = id;

    /// <inheritdoc />
    public AgentOptions Options { get; init; } = new();

    /// <inheritdoc />
    public Session Session { get; } = session;

    /// <inheritdoc />
    public IInbox Inbox => throw new NotSupportedException("command tests hold no pending input");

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

/// <summary>
/// <c>/goal</c> 的判据夹具：真命令注册表 ＋ 真 goal 服务 ＋ 真会话存储。
/// </summary>
/// <remarks>
/// <para>
/// <b>命令走的是注册表边界，不是直接调 <see cref="GoalCommandExecutor"/>。</b>
/// 上游 <c>run()</c> 也是 <c>ctx.commands.execute(...)</c>——直接调执行体会绕过
/// "命令名能不能解析到处理器"这一环，而那正是本片要验的接线。
/// </para>
/// <para>
/// <b>作用域键就是代理本身。</b> 上游 <c>commands.execute(agent, ...)</c>；
/// 本仓 <see cref="CommandRegistry.ExecuteAsync"/> 的作用域是 <see cref="object"/>（`C3xx`），
/// 传代理让作用域语义与上游一致（虽然本片只注册全局层）。
/// </para>
/// </remarks>
internal sealed class GoalCommandHarness
{
    private GoalCommandHarness(
        Context ctx,
        GoalService goals,
        AgentRegistry agents,
        CommandRegistry registry,
        CommandTestAgent agent,
        IEffectHandle registration)
    {
        Ctx = ctx;
        Goals = goals;
        Agents = agents;
        Registry = registry;
        Agent = agent;
        Registration = registration;
    }

    public Context Ctx { get; }

    public GoalService Goals { get; }

    public AgentRegistry Agents { get; }

    public CommandRegistry Registry { get; }

    public CommandTestAgent Agent { get; }

    /// <summary>这次 <c>/goal</c> 注册的撤销句柄（上游 <c>plugin.dispose()</c> 的对应物）。</summary>
    public IEffectHandle Registration { get; }

    public Session Session => Agent.Session;

    /// <summary>装载会话/投影/代理/goal，再注册 <c>/goal</c>，最后挂一个真会话上的活代理。</summary>
    /// <param name="defaultMaxGoalRounds">部署默认上限；<see langword="null"/> 表示不写这一项。</param>
    public static async Task<GoalCommandHarness> StartAsync(double? defaultMaxGoalRounds = null)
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

        var goals = ctx.Get<GoalService>(GoalService.ServiceName)
            ?? throw new InvalidOperationException("goal service is not registered");
        var store = ctx.Get<SessionStore>(SessionStore.ServiceName)
            ?? throw new InvalidOperationException("session store is not registered");
        var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)
            ?? throw new InvalidOperationException("agent registry is not registered");

        var registry = new CommandRegistry();

        // ⚠️ 注册上下文用根 ctx ⇒ 落在全局层 ⇒ 任何作用域都看得见（上游 `ctx.commands.register`）。
        var registration = GoalCommandRegistration.Register(registry, ctx, goals, agents);

        var id = new SessionId("goal-command-test");
        var agent = new CommandTestAgent(id, store.Create(ctx, id), ctx);
        await agents.Register(agent).Settled;

        return new GoalCommandHarness(ctx, goals, agents, registry, agent, registration);
    }

    /// <summary>像一个 UI 适配器那样通过注册表执行 <c>/goal</c>。</summary>
    /// <param name="suffix">命令名之后的原文（含分隔空白）。</param>
    /// <returns>命令结果。</returns>
    /// <exception cref="InvalidOperationException">命令没注册（解析不到处理器）。</exception>
    public async Task<CommandResult> RunAsync(string suffix = "")
    {
        var execution = await Registry
            .ExecuteAsync(Agent, Session, $"/goal{suffix}")
            .ConfigureAwait(false);

        return execution is null
            ? throw new InvalidOperationException("goal command was not registered")
            : execution.Result;
    }

    /// <summary>
    /// 去掉执行器自有的命令生命周期记账之后的日志（goal 断言只关心领域事件）。
    /// </summary>
    /// <returns>领域事件，按日志顺序。</returns>
    /// <remarks>
    /// <b>与上游 <c>domainEvents</c> 同构。</b> 一条 <c>command/run</c>／<c>command/done</c>
    /// 外面套着一对零步 <c>turn/start</c>／<c>turn/end</c>，那也是记账——把它们留下，
    /// "show 不改日志"这条判据就会被自己写下的生命周期事件顶掉。
    /// </remarks>
    public IReadOnlyList<SessionEvent> DomainEvents()
    {
        // 按**位置**判相邻，不按 seq 算术：位置一定连续，seq 的起点是会话层的实现细节。
        var all = Session.SnapshotEvents();
        var lifecycle = new HashSet<int>();
        for (var i = 0; i < all.Count; i++)
        {
            // ⚠️ 按类型标签判，不按 C# 类型：`command/run` 落进日志时是
            //    `UnknownSessionEvent`（`CommandRun.ToSessionEvent()` 的产物）。
            if (!IsCommandLifecycle(all[i]))
            {
                continue;
            }

            lifecycle.Add(i);
            if (i > 0 && all[i - 1] is TurnStartEvent)
            {
                lifecycle.Add(i - 1);
            }

            if (i + 1 < all.Count && all[i + 1] is TurnEndEvent)
            {
                lifecycle.Add(i + 1);
            }
        }

        var domain = new List<SessionEvent>(all.Count);
        for (var i = 0; i < all.Count; i++)
        {
            if (!lifecycle.Contains(i))
            {
                domain.Add(all[i]);
            }
        }

        return domain;
    }

    /// <summary>领域事件里 goal 变更的条数。</summary>
    public int GoalChangeCount() => DomainEvents().Count(GoalEvents.IsGoalChange);

    /// <summary>这条事件是不是执行器自己记的命令生命周期记账。</summary>
    private static bool IsCommandLifecycle(SessionEvent @event) =>
        string.Equals(@event.Type, CommandRun.EventType, StringComparison.Ordinal)
        || string.Equals(@event.Type, CommandDone.EventType, StringComparison.Ordinal);

    /// <summary>往会话里追加一条**解不开**的 goal 变更（造一次投影回放失败）。</summary>
    /// <remarks>
    /// <b>它是"意外的实现故障"而不是"可预期的命令拒绝"。</b> 上游用
    /// <c>vi.spyOn(goals,'get').mockImplementationOnce(() =&gt; { throw new Error('unexpected failure') })</c>
    /// 造同一件事；本仓 <see cref="GoalService"/> 是封闭类、方法不可虚，
    /// 于是从**真实的读取路径**造一个非 <see cref="GoalError"/> 的失败——
    /// 投影把坏事件记进 <c>failure</c>（§655），`Get` 随即抛
    /// <see cref="InvalidOperationException"/>。判据观察的东西相同：
    /// 非领域拒绝必须冒出去，不能被翻成一句"命令此刻不合法"。
    /// </remarks>
    public void AppendMalformedGoalChange()
    {
        Session.Append(new UnknownSessionEvent(GoalEvents.GoalChangeType, 42));
    }
}
