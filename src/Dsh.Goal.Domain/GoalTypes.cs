namespace Dsh.Goal.Domain;

/// <summary>一个 goal 跨其持久修订的身份（上游 <c>Branded&lt;'GoalId'&gt;</c> 的 C# 等价物）。</summary>
/// <remarks>
/// <b>上游用 TS 的 branded string（编译期标签、运行期就是 string）；本仓用 readonly struct</b>
/// （与 <c>SessionId</c>/<c>ToolCallId</c> 同款）：既不引新基座，也不把身份退化成裸 string。
/// </remarks>
public readonly record struct GoalId(string Value)
{
    /// <summary>造一个 goal id；空串是调用方的错误。</summary>
    public static GoalId Of(string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(value);
        return new GoalId(value);
    }

    /// <inheritdoc />
    public override string ToString() => Value;
}

/// <summary>精确修订的 compare-and-set 身份。</summary>
/// <param name="Id">稳定的 goal 身份。</param>
/// <param name="Revision">正修订号；每次持久变更递增。</param>
public sealed record GoalRef(GoalId Id, int Revision);

/// <summary>持久生命周期阶段（激活是进程本地的，不在这里）。</summary>
public enum GoalPhase
{
    Active,
    Paused,
    Blocked,
    Complete,
}

/// <summary>被阻断目标的机器可路由分类 + 人类可读解释。</summary>
/// <param name="Code">稳定小写短横线分类。</param>
/// <param name="Message">非空、已归一的解释。</param>
public sealed record GoalBlockReason(string Code, string Message);

/// <summary>每次非 clear 变更写入的完整持久状态。</summary>
public sealed record GoalSnapshot(
    GoalId Id,
    int Revision,
    string Objective,
    GoalPhase Phase,
    int MaxGoalRounds,
    GoalBlockReason? BlockedReason = null);

/// <summary>带快照的持久变更（<c>operation: clear</c> 之外的七种之一）。</summary>
public sealed record GoalSnapshotChange(
    string Operation,
    GoalSnapshot Goal,
    int RoundsStarted,
    long CreatedAt,
    long UpdatedAt);

/// <summary>clear 时留下的墓碑。</summary>
public sealed record GoalClearChange(GoalRef Cleared, long ClearedAt);

/// <summary>
/// 持久变更的判别式：要么带完整快照，要么是 clear 墓碑（上游
/// <c>GoalChangeMeta = GoalSnapshotChangeMeta | GoalClearChangeMeta</c>）。
/// </summary>
public abstract record GoalChange
{
    /// <summary>带快照的变更。</summary>
    public sealed record Snapshot(GoalSnapshotChange Value) : GoalChange;

    /// <summary>clear 墓碑。</summary>
    public sealed record Clear(GoalClearChange Value) : GoalChange;
}
