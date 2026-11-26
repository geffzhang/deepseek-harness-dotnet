namespace Dsh.Goal.Service;

using Dsh.AgentLoop;
using Dsh.Cordis;
using Dsh.Goal.Domain;
using Dsh.Schema;
using Dsh.Session;
using Dsh.Session.Format;
using Dsh.Session.Json;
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

        // goal 来源要能落盘：注册一次它的编解码（进程级字节格式表，HMR 重载时不重复注册）。
        RegisterRoundSourceCodec();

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

    /// <summary>注册 <see cref="GoalRoundSource"/> 的 JSONL 编解码（幂等）。</summary>
    /// <remarks>
    /// <b>不注册的后果是"回合落不了盘"而不是"落错了"。</b> 未注册的 kind 回落成
    /// <see cref="OpaqueMessageSource"/>，而 <see cref="GoalEvents"/> 读回合时要求来源是强类型
    /// 的 <see cref="GoalRoundSource"/>——回放一份从磁盘读回的日志时，那条回合会被判
    /// "goal message source is invalid"，整段会话回放失败。内存里的判据永远看不到这一步
    /// （不经过写盘读盘），所以这条注册必须由服务装载时做，且要有一条过真 JSONL 的判据（`N035` 同族）。
    /// </remarks>
    private static void RegisterRoundSourceCodec()
    {
        MessageSourceCodecs.EnsureRegistered(
            GoalRoundSource.KindValue,
            static source => SessionJson.Object(
                ("kind", new SessionJsonString(GoalRoundSource.KindValue)),
                ("goalId", new SessionJsonString(((GoalRoundSource)source).GoalId.Value)),
                ("revision", SessionJsonNumber.Of(((GoalRoundSource)source).Revision)),
                ("round", SessionJsonNumber.Of(((GoalRoundSource)source).Round))),
            static (declared, _) =>
            {
                if (declared.Get("kind") is not SessionJsonString kind
                    || !string.Equals(kind.Value, GoalRoundSource.KindValue, StringComparison.Ordinal))
                {
                    return null;
                }

                if (declared.Get("goalId") is not SessionJsonString goalId
                    || goalId.Value.Length == 0
                    || declared.Get("revision") is not SessionJsonNumber revision
                    || revision.Value < 1
                    || revision.Value > int.MaxValue
                    || declared.Get("round") is not SessionJsonNumber round
                    || round.Value < 1
                    || round.Value > int.MaxValue)
                {
                    return null;
                }

                return new GoalRoundSource(new GoalId(goalId.Value), (int)revision.Value, (int)round.Value);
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

    // ── 阶段变更（上游 edit/pause/resume/complete/block/clear） ─────────────

    /// <summary>改文案与/或回合预算，不动阶段；至少给一个字段。</summary>
    /// <exception cref="GoalError">ref 过期、无可改字段、或输入不合法。</exception>
    public GoalView Edit(IAgent agent, GoalRef reference, EditGoalRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var (state, runtime) = PrepareMutation(agent);
        var currentState = ExpectCurrent(state, reference);
        var current = currentState.Goal;
        if (request.Objective is null && request.MaxGoalRounds is null)
        {
            throw new GoalError(
                "goal edit requires objective and/or maxGoalRounds",
                GoalErrorCodes.InvalidEdit);
        }

        var objective = request.Objective is null ? current.Objective : GoalValidation.ResolveObjective(request.Objective);
        var max = request.MaxGoalRounds is { } cap
            ? GoalValidation.ResolveMaxGoalRounds(cap)
            : current.MaxGoalRounds;
        var goal = current with { Revision = current.Revision + 1, Objective = objective, MaxGoalRounds = max };
        return CommitCurrent(agent, currentState, runtime, "edit", goal, runtime.Activation);
    }

    /// <summary>暂停一个 active 目标并撤下自动续跑。</summary>
    /// <exception cref="GoalError">ref 过期或阶段不是 active。</exception>
    public GoalView Pause(IAgent agent, GoalRef reference) =>
        Transition(agent, reference, "pause", [GoalPhase.Active], GoalPhase.Paused, GoalActivation.Disarmed);

    /// <summary>恢复并武装一个已停止的目标；active 目标在会话启动边沿之后也可重新武装（预算有余量时）。</summary>
    /// <exception cref="GoalError">ref 过期、阶段不可恢复、已武装、或回合预算耗尽。</exception>
    public GoalView Resume(IAgent agent, GoalRef reference)
    {
        var (state, runtime) = PrepareMutation(agent);
        var currentState = ExpectCurrent(state, reference);
        var current = currentState.Goal;
        GoalPhase[] resumable = [GoalPhase.Active, GoalPhase.Paused, GoalPhase.Blocked];
        if (!resumable.Contains(current.Phase))
        {
            throw TransitionError(current, "resume", resumable);
        }

        if (current.Phase == GoalPhase.Active && runtime.Activation == GoalActivation.Armed)
        {
            throw new GoalError(
                $"goal \"{current.Id}\" is already active and armed",
                GoalErrorCodes.InvalidTransition);
        }

        if (currentState.RoundsStarted >= current.MaxGoalRounds)
        {
            throw new GoalError(
                $"goal \"{current.Id}\" exhausted {current.MaxGoalRounds} goal rounds; "
                + "increase maxGoalRounds before resuming",
                GoalErrorCodes.InvalidTransition);
        }

        return CommitCurrent(agent, currentState, runtime, "resume", WithPhase(current, GoalPhase.Active), GoalActivation.Armed);
    }

    /// <summary>把一个未完成的目标标成完成并撤下续跑。</summary>
    /// <exception cref="GoalError">ref 过期或阶段不可完成。</exception>
    public GoalView Complete(IAgent agent, GoalRef reference) =>
        Transition(
            agent,
            reference,
            "complete",
            [GoalPhase.Active, GoalPhase.Paused, GoalPhase.Blocked],
            GoalPhase.Complete,
            GoalActivation.Disarmed);

    /// <summary>把一个 active 目标标成阻断并撤下续跑，记下策略自有的理由。</summary>
    /// <exception cref="GoalError">ref 过期、阶段不是 active、或理由不合法。</exception>
    public GoalView Block(IAgent agent, GoalRef reference, object? reason)
    {
        var (state, runtime) = PrepareMutation(agent);
        var currentState = ExpectCurrent(state, reference);
        var current = currentState.Goal;
        if (current.Phase != GoalPhase.Active)
        {
            throw TransitionError(current, "block", [GoalPhase.Active]);
        }

        var blocked = WithPhase(current, GoalPhase.Blocked) with
        {
            BlockedReason = GoalValidation.ResolveBlockReason(reason),
        };
        return CommitCurrent(agent, currentState, runtime, "block", blocked, GoalActivation.Disarmed);
    }

    /// <summary>清除当前目标，保留墓碑与历史；返回修订前进一版的墓碑 ref。</summary>
    /// <exception cref="GoalError">ref 过期或没有当前目标。</exception>
    public GoalRef Clear(IAgent agent, GoalRef reference)
    {
        var (state, runtime) = PrepareMutation(agent);
        var currentState = ExpectCurrent(state, reference);
        var current = currentState.Goal;
        var tombstone = new GoalRef(current.Id, current.Revision + 1);
        var change = new GoalChange.Clear(new GoalClearChange(tombstone, NextMutationTime(currentState)));
        Commit(agent, runtime, change, GoalActivation.Disarmed);
        return tombstone;
    }

    /// <summary>一个可被拦截的阶段转移的共享实现。</summary>
    private GoalView Transition(
        IAgent agent,
        GoalRef reference,
        string operation,
        GoalPhase[] allowed,
        GoalPhase phase,
        GoalActivation activation)
    {
        var (state, runtime) = PrepareMutation(agent);
        var currentState = ExpectCurrent(state, reference);
        var current = currentState.Goal;
        if (!allowed.Contains(current.Phase))
        {
            throw TransitionError(current, operation, allowed);
        }

        return CommitCurrent(agent, currentState, runtime, operation, WithPhase(current, phase), activation);
    }

    /// <summary>造一句稳定的非法转移错误。</summary>
    private static GoalError TransitionError(GoalSnapshot current, string operation, GoalPhase[] allowed) =>
        new(
            $"cannot {operation} goal \"{current.Id}\" from phase \"{PhaseText(current.Phase)}\"; "
            + $"expected {string.Join(" or ", allowed.Select(PhaseText))}",
            GoalErrorCodes.InvalidTransition);

    /// <summary>拒绝过期或缺失的当前状态 ref。</summary>
    private GoalProjection ExpectCurrent(GoalProjection? state, GoalRef reference)
    {
        ArgumentNullException.ThrowIfNull(reference);

        if (state is null)
        {
            throw new GoalError("no current goal", GoalErrorCodes.NotFound);
        }

        var current = state.Goal;
        if (reference.Id != current.Id || reference.Revision != current.Revision)
        {
            throw new GoalError(
                $"stale goal ref \"{reference.Id.Value}\" revision {reference.Revision}; "
                + $"current is \"{current.Id.Value}\" revision {current.Revision}",
                GoalErrorCodes.StaleRevision);
        }

        return state;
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
    /// <remarks>
    /// <b>必须丢掉 <c>blockedReason</c>，不能 <c>with</c>。</b> 上游这里造的是一个只有五个字段的
    /// 新字面量：从 blocked 走出去（resume/complete）时理由随之消失，而持久化解码器在非 blocked
    /// 阶段要求字段集合**恰好**是那五个——留着它会让下一条变更在回放时被判"字段多了一个"。
    /// </remarks>
    private static GoalSnapshot WithPhase(GoalSnapshot current, GoalPhase phase) => new(
        current.Id,
        current.Revision + 1,
        current.Objective,
        phase,
        current.MaxGoalRounds);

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
            var evt = agent.Session.Append(GoalChangeEvents.Create(GoalChangeData(change)));

            // 与上游一致：不按变更种类分流——clear 也要落定 disarmed。会话启动期那条
            // session/event 监听会先按 pendingActivation 走一遍 SetActivation，这里再按
            // 提交到的 seq 复核一次，两处结论必然一致（pendingActivation 在 finally 清掉）。
            if (evt.Seq == expectedSeq)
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
