namespace Dsh.Goal.Domain;

/// <summary>
/// 一条持久 goal 变更汇入后的可变累加器（上游 <c>GoalFoldState</c>）。
/// </summary>
public sealed class GoalFoldState
{
    /// <summary>当前目标（clear 之后与首次 create 之前缺席）。</summary>
    public GoalSnapshot? Goal { get; set; }

    /// <summary>已接纳的最大回合号。</summary>
    public int RoundsStarted { get; set; }

    /// <summary>create 变更的时间戳。</summary>
    public long? CreatedAt { get; set; }

    /// <summary>最近一次变更的时间戳。</summary>
    public long? UpdatedAt { get; set; }

    /// <summary>最近一次变更携带的 ref（含 clear 墓碑）。</summary>
    public GoalRef? LastRef { get; set; }

    /// <summary>本会话里已经创建过的 goal 身份（拒绝复用）。</summary>
    public HashSet<GoalId> SeenGoalIds { get; } = [];

    /// <summary>造一个空累加器。</summary>
    public static GoalFoldState Empty() => new();
}

/// <summary>持久状态投影（上游 <c>FoldedGoal</c>）：仅含持久事实，activation 刻意缺席。</summary>
public sealed record FoldedGoal(
    GoalSnapshot? Goal,
    int RoundsStarted,
    long? CreatedAt,
    long? UpdatedAt,
    GoalRef? LastRef);

/// <summary>
/// 严格的持久变更折叠（上游 <c>fold.ts</c> 的
/// <c>goalChangeRef</c>/<c>applyGoalChange</c>/<c>foldGoal</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这是状态机，不是"把变更抄进当前值"。</b> 每个操作都带前置条件：
/// create 必须是全新的 active 一版零回合；非 create 必须精确前进一版；
/// 计数器与时间戳不得倒退；定义字段（objective/maxGoalRounds）只有 edit 能改。
/// 任一条不成立都抛——静默接受会让坏日志日后被当成合法状态回放。
/// </para>
/// <para>
/// <b>⚠️ 回合预算在 resume 里校验，而不是在 create 里。</b> 上游 resume 的条件包含
/// <c>state.roundsStarted &gt;= next.maxGoalRounds</c>：预算耗尽后目标仍可 pause/complete，
/// 只是不能再被恢复。判据要对这个分支单独下刀。
/// </para>
/// </remarks>
public static class GoalFold
{
    /// <summary>取一条变更携带的 ref（墓碑或快照）。</summary>
    public static GoalRef ChangeRef(GoalChange change) => change switch
    {
        GoalChange.Clear clear => clear.Value.Cleared,
        GoalChange.Snapshot snapshot => new GoalRef(snapshot.Value.Goal.Id, snapshot.Value.Goal.Revision),
        _ => throw new InvalidOperationException("unknown goal change kind"),
    };

    /// <summary>把一条已解码的变更汇入累加器。</summary>
    /// <param name="state">前一条变更之后的累加器。</param>
    /// <param name="change">已解码的变更。</param>
    /// <exception cref="InvalidOperationException">状态转移不合法（fail-loud）。</exception>
    public static void Apply(GoalFoldState state, GoalChange change)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(change);

        var reference = ChangeRef(change);
        if (change is GoalChange.Clear clear)
        {
            ApplyClear(state, clear.Value, reference);
            return;
        }

        var snapshotChange = ((GoalChange.Snapshot)change).Value;
        var next = snapshotChange.Goal;
        if (string.Equals(snapshotChange.Operation, "create", StringComparison.Ordinal))
        {
            ApplyCreate(state, snapshotChange);
        }
        else
        {
            if (state.Goal is null)
            {
                throw new InvalidOperationException($"goal {snapshotChange.Operation} requires a current goal");
            }

            ValidateTransition(state, snapshotChange, state.Goal);
        }

        state.Goal = next;
        state.RoundsStarted = snapshotChange.RoundsStarted;
        state.CreatedAt = snapshotChange.CreatedAt;
        state.UpdatedAt = snapshotChange.UpdatedAt;
        state.LastRef = reference;
    }

    /// <summary>把一串已解码的变更折叠成持久投影。</summary>
    public static FoldedGoal Fold(IEnumerable<GoalChange> changes)
    {
        ArgumentNullException.ThrowIfNull(changes);

        var state = GoalFoldState.Empty();
        foreach (var change in changes)
        {
            Apply(state, change);
        }

        return new FoldedGoal(
            state.Goal is { } goal ? goal with { } : null,
            state.RoundsStarted,
            state.CreatedAt,
            state.UpdatedAt,
            state.LastRef);
    }

    private static void ApplyClear(GoalFoldState state, GoalClearChange change, GoalRef reference)
    {
        var current = state.Goal
            ?? throw new InvalidOperationException("goal clear requires a current goal");
        RequireNextRevision(current, change.Cleared, "clear");
        if (state.UpdatedAt is null)
        {
            throw new InvalidOperationException("current goal fold lacks updatedAt");
        }

        if (change.ClearedAt < state.UpdatedAt)
        {
            throw new InvalidOperationException("goal clear timestamp cannot precede the current goal update");
        }

        state.Goal = null;
        state.RoundsStarted = 0;
        state.CreatedAt = null;
        state.UpdatedAt = null;
        state.LastRef = reference;
    }

    private static void ApplyCreate(GoalFoldState state, GoalSnapshotChange change)
    {
        var goal = change.Goal;
        if (goal.Revision != 1
            || goal.Phase != GoalPhase.Active
            || change.RoundsStarted != 0
            || (state.Goal is { } current && current.Phase != GoalPhase.Complete)
            || state.SeenGoalIds.Contains(goal.Id))
        {
            throw new InvalidOperationException(
                "goal create requires a fresh active revision-one goal with zero rounds");
        }

        state.SeenGoalIds.Add(goal.Id);
    }

    private static void ValidateTransition(
        GoalFoldState state, GoalSnapshotChange change, GoalSnapshot current)
    {
        var next = change.Goal;
        RequireNextRevision(current, new GoalRef(next.Id, next.Revision), change.Operation);

        if (state.UpdatedAt is null)
        {
            throw new InvalidOperationException("current goal fold lacks updatedAt");
        }

        if (change.CreatedAt != state.CreatedAt
            || change.UpdatedAt < state.UpdatedAt
            || change.RoundsStarted != state.RoundsStarted)
        {
            throw new InvalidOperationException(
                $"goal {change.Operation} does not preserve the current counters and timestamps");
        }

        switch (change.Operation)
        {
            case "edit":
                if (next.Phase != current.Phase || !Equals(next.BlockedReason, current.BlockedReason))
                {
                    throw new InvalidOperationException("goal edit cannot change phase or blocked reason");
                }

                break;

            case "pause":
                RequireSameDefinition(current, next, "pause");
                if (current.Phase != GoalPhase.Active || next.Phase != GoalPhase.Paused)
                {
                    throw new InvalidOperationException("goal pause has an invalid phase transition");
                }

                break;

            case "resume":
            {
                RequireSameDefinition(current, next, "resume");
                var resumable = current.Phase is GoalPhase.Active or GoalPhase.Paused or GoalPhase.Blocked;
                if (!resumable
                    || next.Phase != GoalPhase.Active
                    || state.RoundsStarted >= next.MaxGoalRounds)
                {
                    throw new InvalidOperationException(
                        "goal resume has an invalid phase transition or exhausted round budget");
                }

                break;
            }

            case "complete":
                RequireSameDefinition(current, next, "complete");
                if (current.Phase == GoalPhase.Complete || next.Phase != GoalPhase.Complete)
                {
                    throw new InvalidOperationException("goal complete has an invalid phase transition");
                }

                break;

            case "block":
                RequireSameDefinition(current, next, "block");
                if (current.Phase != GoalPhase.Active || next.Phase != GoalPhase.Blocked)
                {
                    throw new InvalidOperationException("goal block has an invalid phase transition");
                }

                break;

            case "create":
                throw new InvalidOperationException("goal create cannot be validated as a current-goal transition");

            default:
                throw new InvalidOperationException($"unknown goal snapshot operation {change.Operation}");
        }
    }

    private static void RequireNextRevision(GoalSnapshot current, GoalRef next, string operation)
    {
        if (next.Id != current.Id || next.Revision != current.Revision + 1)
        {
            throw new InvalidOperationException(
                $"goal {operation} must advance the current goal by one revision");
        }
    }

    private static void RequireSameDefinition(GoalSnapshot current, GoalSnapshot next, string operation)
    {
        if (!string.Equals(next.Objective, current.Objective, StringComparison.Ordinal)
            || next.MaxGoalRounds != current.MaxGoalRounds)
        {
            throw new InvalidOperationException($"goal {operation} cannot change objective or maxGoalRounds");
        }
    }
}
