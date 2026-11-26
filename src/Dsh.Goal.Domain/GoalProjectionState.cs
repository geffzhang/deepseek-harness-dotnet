namespace Dsh.Goal.Domain;

using System.Text.Json.Nodes;

/// <summary>投影里的当前目标（上游 <c>GoalProjection</c>，activation 刻意缺席）。</summary>
/// <param name="Goal">当前持久快照。</param>
/// <param name="RoundsStarted">已接纳的最大回合号。</param>
/// <param name="CreatedAt">create 变更的时间戳；检查点里必须存在，手工构造的坏状态可为 <see langword="null"/>。</param>
/// <param name="UpdatedAt">最近一次变更的时间戳；同上。</param>
/// <remarks>
/// 上游 TypeScript 把 <c>createdAt</c>/<c>updatedAt</c> 声明成必填 <c>number</c>，
/// 但 <c>projection.spec.ts:214</c> 用 <c>as never</c> 造了一个「有目标却缺时间戳」的状态，
/// 钉的是 <c>goalProjectionState()</c> 抛 <c>current goal fold lacks timestamps</c> 那一条。
/// 本仓把这两个字段做成可空，正是为了让那条判据可达（schema 仍要求检查点里非空）。
/// </remarks>
public sealed record GoalProjection(
    GoalSnapshot Goal,
    int RoundsStarted,
    long? CreatedAt,
    long? UpdatedAt);

/// <summary>goal 投影的检查点安全状态（上游 <c>GoalProjectionState</c> 的 C# 等价物）。</summary>
/// <param name="Current">当前投影；首次 create 之前与 clear 之后是 <see langword="null"/>。</param>
/// <param name="SeenGoalIds">本会话创建过的目标身份（保留顺序，拒绝复用）。</param>
/// <param name="Failure">第一条严格回放失败；合法流为 <see langword="null"/>。</param>
public sealed record GoalProjectionState(
    GoalProjection? Current,
    IReadOnlyList<GoalId> SeenGoalIds,
    string? Failure)
{
    /// <summary>空日志对应的初始状态（上游 <c>init: () =&gt; ({ current: null, … })</c>）。</summary>
    public static GoalProjectionState Empty() => new(null, [], null);
}
