namespace Dsh.Goal.Service;

using Dsh.AgentLoop;
using Dsh.Cordis;
using Dsh.Goal.Domain;
using Dsh.Schema;
using Dsh.Session;
using Dsh.Session.Projection;

/// <summary>
/// goal 服务本体（上游 <c>ctx.goals</c> 的 <c>GoalService</c>）：同会话的
/// 事件溯源状态、compare-and-set 变更、以及进程本地的续跑资格。
/// </summary>
/// <remarks>
/// <para>
/// <b>权威状态只有一处：拥有它的会话日志。</b> 服务不缓存目标——每次读都从
/// <see cref="SessionProjectionRegistry"/> 的 <c>goal</c> 投影取，而那个投影由
/// <see cref="GoalProjectionUnit"/> 从会话事件折出来。服务自己只持有**进程本地**的
/// 续跑资格（<see cref="_runtimeStates"/>，一个按会话索引的表），它永远不落盘。
/// </para>
/// <para>
/// <b>一处失败分给两种人格看。</b> 投影把第一条坏的自有事件记进 <c>failure</c> 而不抛；
/// 服务读到 <c>failure</c> 就把整个状态判成不可用（<see cref="State"/> 抛）——
/// 于是宿主拒绝访问，而客户端视图停在最后一个合法目标。这两半合起来才是上游的行为。
/// </para>
/// </remarks>
public sealed class GoalService
{
    /// <summary>服务名（<c>ctx.get('goals')</c>）。</summary>
    public const string ServiceName = "goals";

    /// <summary>续跑资格变化事件名（上游 <c>goal/activation-changed</c>）。</summary>
    public const string ActivationChangedEvent = "goal/activation-changed";

    /// <summary>一次变更的代理级通知事件名（上游 <c>goal/changed</c>）。</summary>
    public const string ChangedEvent = "goal/changed";

    /// <summary>作为 cordis 插件加载（上游 <c>static inject</c> ＋ 构造期 <c>super(ctx,'goals')</c>）。</summary>
    /// <remarks>
    /// <b><c>inject</c> 与 <c>config</c> 都不能省。</b> 少 <c>inject</c> 的话投影注册表还没装好就要
    /// 注册单元（构造函数里那句会抛）；少 <c>config</c> 的话一个坏的 <c>defaultMaxGoalRounds</c>
    /// 会一路走到构造函数里才被拒——删掉它就没有"加载期失败"这条路径了。
    /// </remarks>
    public static readonly Plugin Plugin = new(
        static (ctx, config) =>
        {
            _ = new GoalService(ctx, GoalServiceConfigSchema.Parse(config));
            return Effect.None.Instance;
        },
        "goal",
        new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [AgentRegistry.ServiceName] = null,
            [SessionProjectionRegistry.ServiceName] = null,
        },
        GoalServiceConfigSchema.Node);

    private readonly Context _ctx;
    private readonly AgentRegistry _agents;
    private readonly SessionProjectionRegistry _projections;
    private readonly int _defaultMaxGoalRounds;
    private readonly Dictionary<SessionId, GoalRuntimeState> _runtimeStates = [];

    /// <summary>构造服务、注册投影单元，并挂上两条生命周期监听。</summary>
    /// <param name="ctx">挂载上下文。</param>
    /// <param name="config">已规范化的部署配置。</param>
    /// <exception cref="InvalidOperationException">投影注册表没装。</exception>
    /// <remarks>
    /// <b>顺序有讲究：先解析配置（失败的加载期抛）、再取两个必需服务、再 provide、最后挂监听。</b>
    /// </remarks>
    public GoalService(Context ctx, GoalServiceConfig config)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(config);

        _ctx = ctx;
        _defaultMaxGoalRounds = GoalValidation.ResolveDefaultMaxGoalRounds(config.DefaultMaxGoalRounds);

        _agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)
            ?? throw new InvalidOperationException(
                "goal requires the agents service; load AgentRegistry first");
        _projections = ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName)
            ?? throw new InvalidOperationException(
                "goal requires the sessionProjections service; load SessionProjectionRegistry first");

        ctx.Provide(ServiceName, this);

        // caller: ctx —— 这次注册跟着本插件的 fiber 走，卸载时键一起消失。
        _ = _projections.Register(GoalProjectionUnit.Instance, ctx);

        // 新建代理：资格从未知回到 disarmed（新会话不该自己续跑）。
        _ = ctx.On(AgentEventNames.Created, args =>
        {
            if (args is [AgentCreatedPayload created])
            {
                SetActivation(created.Agent.Session, GoalActivation.Disarmed);
            }

            return null;
        });

        // 每一条 goal/change 提交：按"是否正是这次待处理的边沿"决定资格。
        _ = ctx.On(SessionStore.EventEvent, args =>
        {
            if (args is not [Session session, SessionEvent { } sessionEvent])
            {
                return null;
            }

            if (!GoalEvents.IsGoalChange(sessionEvent))
            {
                return null;
            }

            var runtime = RuntimeState(session);
            var activation = runtime.PendingActivation is { } pending
                && pending.Offset == sessionEvent.Seq
                ? pending.Activation
                : GoalActivation.Disarmed;
            SetActivation(session, activation);
            return null;
        });
    }

    /// <summary>部署默认回合上限。</summary>
    public int DefaultMaxGoalRounds => _defaultMaxGoalRounds;

    // ── 读与资格 ────────────────────────────────────────────────────────────

    /// <summary>读一个精确活代理当前的目标；没有则 <see langword="null"/>。</summary>
    /// <exception cref="GoalError">代理不是注册表里的那一份，或投影留住了回放失败。</exception>
    public GoalView? Get(IAgent agent)
    {
        AssertLive(agent);
        return View(State(agent.Session), RuntimeState(agent.Session));
    }

    /// <summary>撤下进程本地续跑资格、不改持久阶段与修订（生命周期拥有者在卸载驱动前调用）。</summary>
    /// <exception cref="GoalError">代理不是注册表里的那一份。</exception>
    public GoalView? Disarm(IAgent agent)
    {
        AssertLive(agent);
        SetActivation(agent.Session, GoalActivation.Disarmed);
        return View(State(agent.Session), RuntimeState(agent.Session));
    }

    // ── 创建 ────────────────────────────────────────────────────────────────

    /// <summary>创建并武装一个目标；已完成的目标可以被替换，其余阶段必须先 clear 或 resume。</summary>
    /// <exception cref="GoalError">代理不活、目标已存在且未完成、或输入不合法。</exception>
    public GoalView Create(IAgent agent, CreateGoalRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var spec = GoalValidation.ResolveCreateGoal(request.Objective, request.MaxGoalRounds, _defaultMaxGoalRounds);
        var (state, runtime) = PrepareMutation(agent);
        var current = state?.Goal;
        if (current is not null && current.Phase != GoalPhase.Complete)
        {
            throw new GoalError(
                $"goal \"{current.Id}\" already exists with phase \"{PhaseText(current.Phase)}\"",
                GoalErrorCodes.AlreadyExists);
        }

        var now = _now();
        var goal = new GoalSnapshot(
            new GoalId($"goal-{Guid.NewGuid()}"),
            1,
            spec.Objective,
            GoalPhase.Active,
            spec.MaxGoalRounds);
        return CommitSnapshot(agent, runtime, "create", goal, 0, now, now, GoalActivation.Armed);
    }

    /// <summary>创建并把精确 ref 交回（上游 <c>remoteExportCreate</c>）。</summary>
    /// <exception cref="GoalError">同 <see cref="Create"/>。</exception>
    public CreateGoalResult RemoteExportCreate(IAgent agent, CreateGoalRequest request)
    {
        var view = Create(agent, request);
        return new CreateGoalResult(new GoalRef(view.Id, view.Revision));
    }

    // ── 变更机制（子类片共用） ──────────────────────────────────────────────

    /// <summary>解析一次变更要用的持久状态与进程本地状态。</summary>
    private (GoalProjection? State, GoalRuntimeState Runtime) PrepareMutation(IAgent agent)
    {
        AssertLive(agent);
        return (State(agent.Session), RuntimeState(agent.Session));
    }

    /// <summary>精确活代理身份：不能只信 id 相同。</summary>
    private void AssertLive(IAgent agent)
    {
        ArgumentNullException.ThrowIfNull(agent);
        if (!ReferenceEquals(_agents.Get(agent.Id), agent))
        {
            throw new GoalError(
                $"agent \"{agent.Id.Value}\" is not live in this registry",
                GoalErrorCodes.AgentNotLive);
        }
    }

    /// <summary>读投影维护的当前持久状态；投影留住失败则拒绝访问。</summary>
    private GoalProjection? State(Session session)
    {
        if (!_projections.TryGetState(session, GoalProjectionUnit.ProjectionKey, out var json))
        {
            throw new InvalidOperationException("goal projection is not registered");
        }

        var state = GoalProjectionStateCodec.FromJson(json ?? GoalProjectionStateCodec.ToJson(GoalProjectionState.Empty()));
        if (state.Failure is not null)
        {
            throw new InvalidOperationException(state.Failure);
        }

        return state.Current;
    }

    private GoalRuntimeState RuntimeState(Session session)
    {
        if (_runtimeStates.TryGetValue(session.Id, out var runtime))
        {
            return runtime;
        }

        runtime = new GoalRuntimeState();
        _runtimeStates[session.Id] = runtime;
        return runtime;
    }

    /// <summary>资格真正变化时才发一条边沿。</summary>
    private void SetActivation(Session session, GoalActivation activation)
    {
        var runtime = RuntimeState(session);
        if (runtime.Activation == activation)
        {
            return;
        }

        runtime.Activation = activation;

        if (!_projections.TryGetState(session, GoalProjectionUnit.ProjectionKey, out var json))
        {
            return;
        }

        var state = GoalProjectionStateCodec.FromJson(json ?? GoalProjectionStateCodec.ToJson(GoalProjectionState.Empty()));
        if (state.Failure is not null)
        {
            return;
        }

        var goal = View(state.Current, runtime);
        _ctx.Emit(
            ActivationChangedEvent,
            goal is null
                ? new GoalActivationChanged(session.Id)
                : new GoalActivationChanged(
                    session.Id,
                    new GoalActivationRef(goal.Id, goal.Revision, goal.Activation)));
    }

    /// <summary>造一版新快照，只换阶段。</summary>
    private static GoalSnapshot WithPhase(GoalSnapshot current, GoalPhase phase) => current with
    {
        Revision = current.Revision + 1,
        Phase = phase,
    };

    /// <summary>提交一次保留当前计数/时间的完整快照变更。</summary>
    private GoalView CommitCurrent(
        IAgent agent,
        GoalProjection state,
        GoalRuntimeState runtime,
        string operation,
        GoalSnapshot goal,
        GoalActivation activation) =>
        CommitSnapshot(
            agent,
            runtime,
            operation,
            goal,
            state.RoundsStarted,
            state.CreatedAt!.Value,
            NextMutationTime(state),
            activation);

    /// <summary>把下一次变更的时间戳夹在墙钟与当前更新时刻之间（墙钟倒退时保持单调）。</summary>
    private long NextMutationTime(GoalProjection state) => Math.Max(_now(), state.UpdatedAt!.Value);

    /// <summary>提交一次完整快照变更：写日志、定资格、发通知。</summary>
    private GoalView CommitSnapshot(
        IAgent agent,
        GoalRuntimeState runtime,
        string operation,
        GoalSnapshot goal,
        int roundsStarted,
        long createdAt,
        long updatedAt,
        GoalActivation activation)
    {
        var change = new GoalSnapshotChange(operation, goal, roundsStarted, createdAt, updatedAt);
        Commit(agent, runtime, new GoalChange.Snapshot(change), activation);
        return new GoalView(
            goal.Id,
            goal.Revision,
            goal.Objective,
            goal.Phase,
            goal.MaxGoalRounds,
            roundsStarted,
            createdAt,
            updatedAt,
            runtime.Activation,
            goal.BlockedReason);
    }

    /// <summary>把一条变更写进 goal 日志并驱动续跑资格边沿。</summary>
    private void Commit(IAgent agent, GoalRuntimeState runtime, GoalChange change, GoalActivation activation)
    {
        var reference = GoalFold.ChangeRef(change);
        var expectedSeq = new SessionSeq(agent.Session.Seq.Value);
        runtime.PendingActivation = (expectedSeq, activation);
        try
        {
            var snapshotChange = change switch
            {
                GoalChange.Snapshot snapshot => snapshot.Value,
                GoalChange.Clear clear => null,
                _ => null,
            };
            var evt = agent.Session.Append(GoalChangeEvents.Create(GoalChangeData(change)));
            if (snapshotChange is not null && evt.Seq == expectedSeq)
            {
                runtime.Activation = activation;
            }
        }
        finally
        {
            runtime.PendingActivation = null;
        }

        var goal = View(State(agent.Session), runtime);
        var notification = goal is null
            ? new GoalChanged(change is GoalChange.Clear ? "clear" : OperationOf(change), reference)
            : new GoalChanged(OperationOf(change), reference, goal);
        AgentEvents.For(_ctx, agent).EmitNamed(ChangedEvent, notification);
    }

    /// <summary>造一个分离的当前视图。</summary>
    private GoalView? View(GoalProjection? state, GoalRuntimeState runtime)
    {
        if (state is null)
        {
            return null;
        }

        return new GoalView(
            state.Goal.Id,
            state.Goal.Revision,
            state.Goal.Objective,
            state.Goal.Phase,
            state.Goal.MaxGoalRounds,
            state.RoundsStarted,
            state.CreatedAt ?? 0,
            state.UpdatedAt ?? 0,
            runtime.Activation,
            state.Goal.BlockedReason);
    }

    private static string PhaseText(GoalPhase phase) => phase switch
    {
        GoalPhase.Active => "active",
        GoalPhase.Paused => "paused",
        GoalPhase.Blocked => "blocked",
        GoalPhase.Complete => "complete",
        _ => throw new ArgumentOutOfRangeException(nameof(phase), phase, "unknown goal phase"),
    };

    private static string OperationOf(GoalChange change) => change switch
    {
        GoalChange.Snapshot snapshot => snapshot.Value.Operation,
        GoalChange.Clear => "clear",
        _ => throw new InvalidOperationException("unknown goal change kind"),
    };

    private Func<long> _now = static () => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    /// <summary>测试用的时钟替换（上游用 <c>vi.setSystemTime</c>）。</summary>
    internal void UseClock(Func<long> now)
    {
        ArgumentNullException.ThrowIfNull(now);
        _now = now;
    }

    private static object? GoalChangeData(GoalChange change) => change switch
    {
        GoalChange.Snapshot snapshot => SnapshotData(snapshot.Value),
        GoalChange.Clear clear => ClearData(clear.Value),
        _ => null,
    };

    private static Dictionary<string, object?> SnapshotData(GoalSnapshotChange change)
    {
        var goal = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["id"] = change.Goal.Id.Value,
            ["revision"] = change.Goal.Revision,
            ["objective"] = change.Goal.Objective,
            ["phase"] = PhaseText(change.Goal.Phase),
            ["maxGoalRounds"] = change.Goal.MaxGoalRounds,
        };
        if (change.Goal.BlockedReason is { } reason)
        {
            goal["blockedReason"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["code"] = reason.Code,
                ["message"] = reason.Message,
            };
        }

        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["kind"] = "goal/change",
            ["version"] = GoalChanges.ChangeVersion,
            ["operation"] = change.Operation,
            ["goal"] = goal,
            ["roundsStarted"] = change.RoundsStarted,
            ["createdAt"] = change.CreatedAt,
            ["updatedAt"] = change.UpdatedAt,
        };
    }

    private static Dictionary<string, object?> ClearData(GoalClearChange change) => new(StringComparer.Ordinal)
    {
        ["kind"] = "goal/change",
        ["version"] = GoalChanges.ChangeVersion,
        ["operation"] = "clear",
        ["cleared"] = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["id"] = change.Cleared.Id.Value,
            ["revision"] = change.Cleared.Revision,
        },
        ["clearedAt"] = change.ClearedAt,
    };

    /// <summary>一个会话的进程本地状态（上游 <c>GoalRuntimeState</c>）。</summary>
    private sealed class GoalRuntimeState
    {
        public GoalActivation Activation { get; set; } = GoalActivation.Disarmed;

        public (SessionSeq Offset, GoalActivation Activation)? PendingActivation { get; set; }
    }
}
