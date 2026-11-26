namespace Dsh.Goal.Service;

using Dsh.Goal.Domain;
using Dsh.Session;

/// <summary>进程本地的续跑资格（上游 <c>GoalActivation = 'armed' | 'disarmed'</c>）。</summary>
/// <remarks>
/// <b>它永远不落盘。</b> 用户意图（<see cref="GoalPhase"/>）是持久的，而"现在要不要自动续跑"
/// 是进程本地的：重建一个会话之后，即使目标还是 active，也不该自己跑起来——必须先有一次
/// 人工 resume。把它写进投影缓存会让进程本地状态被持久化。
/// </remarks>
public enum GoalActivation
{
    /// <summary>可以自动续跑。</summary>
    Armed,

    /// <summary>不续跑（暂停、完成、阻断、或刚重建）。</summary>
    Disarmed,
}

/// <summary>进程内的续跑资格边沿（上游 <c>GoalActivationChanged</c>）。</summary>
/// <param name="SessionId">资格变了的会话。</param>
/// <param name="Goal">当前目标的三元组；没有当前目标时缺席。</param>
public sealed record GoalActivationChanged(SessionId SessionId, GoalActivationRef? Goal = null);

/// <summary>一次资格边沿里的目标三元组。</summary>
/// <param name="Id">目标身份。</param>
/// <param name="Revision">目标修订。</param>
/// <param name="Activation">新的资格。</param>
public sealed record GoalActivationRef(GoalId Id, int Revision, GoalActivation Activation);

/// <summary>客户端看到的目标视图（上游 <c>GoalView</c>：快照 ＋ 派生计数 ＋ 进程本地资格）。</summary>
/// <param name="Id">目标身份。</param>
/// <param name="Revision">目标修订（CAS 的依据）。</param>
/// <param name="Objective">目标文案。</param>
/// <param name="Phase">持久阶段。</param>
/// <param name="MaxGoalRounds">回合预算。</param>
/// <param name="RoundsStarted">已接纳的最大回合号。</param>
/// <param name="CreatedAt">create 的时间戳。</param>
/// <param name="UpdatedAt">最近一次变更的时间戳。</param>
/// <param name="Activation">进程本地续跑资格。</param>
/// <param name="BlockedReason">阻断理由；仅 <see cref="GoalPhase.Blocked"/> 有。</param>
public sealed record GoalView(
    GoalId Id,
    int Revision,
    string Objective,
    GoalPhase Phase,
    int MaxGoalRounds,
    int RoundsStarted,
    long CreatedAt,
    long UpdatedAt,
    GoalActivation Activation,
    GoalBlockReason? BlockedReason = null);

/// <summary>一次创建请求（上游 <c>CreateGoalRequest</c>）。</summary>
/// <param name="Objective">目标文案（调用方给，边界处归一）。</param>
/// <param name="MaxGoalRounds">自带回合上限；缺省取部署默认。</param>
/// <remarks>
/// <b><see cref="MaxGoalRounds"/> 是 <see cref="double"/> 不是 <see cref="int"/>。</b>
/// 上游判据钉了 <c>1.5</c> 与 <c>2^53</c> 都要被拒，收窄会让这两条在到达解析前就丢失（`C263`/`C381`）。
/// </remarks>
public sealed record CreateGoalRequest(string Objective, double? MaxGoalRounds = null);

/// <summary>创建结果（上游 <c>CreateGoalResult</c> 的 remote 形状）。</summary>
/// <param name="Ref">新目标的精确 ref。</param>
public sealed record CreateGoalResult(GoalRef Ref);

/// <summary>一次编辑请求（上游 <c>EditGoalRequest</c>：至少给一个字段）。</summary>
/// <param name="Objective">替换文案；<see langword="null"/> 表示不改。</param>
/// <param name="MaxGoalRounds">替换上限；<see langword="null"/> 表示不改。</param>
public sealed record EditGoalRequest(string? Objective = null, double? MaxGoalRounds = null);

/// <summary>一次变更的代理级通知（上游 <c>GoalChanged</c>）。</summary>
/// <param name="Operation">操作名（create/edit/pause/resume/complete/block/clear）。</param>
/// <param name="Ref">这次变更落定的 ref。</param>
/// <param name="Goal">变更后的视图；clear 之后缺席。</param>
public sealed record GoalChanged(string Operation, GoalRef Ref, GoalView? Goal = null);
