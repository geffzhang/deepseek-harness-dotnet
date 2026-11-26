namespace Dsh.Goal.Domain;

using Dsh.Ai;
using Dsh.Session;

/// <summary>回合推进的来源标签（上游 <c>{ kind: 'goal', goalId, revision, round }</c>）。</summary>
/// <remarks>
/// <b>⚠️ 它需要 §649 的 <c>MessageSourceCodecs</c> 注册才能真正落盘</b>
/// （service 那一片负责注册）；本片只判回放时怎么读它。
/// </remarks>
public sealed record GoalRoundSource(GoalId GoalId, int Revision, int Round) : MessageSource
{
    /// <summary>线上与持久记录里的来源标记。</summary>
    public const string KindValue = "goal";

    /// <inheritdoc />
    public override string Kind => KindValue;
}

/// <summary>
/// 把一条会话事件汇入严格 goal 折叠（上游 <c>fold.ts</c> 的
/// <c>goalSource</c>／<c>applyGoalEvent</c>／<c>foldGoal(events)</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 只有目标 agent -loop 派发出来的 <c>user/message</c> 才推进回合。</b>
/// 普通用户消息（source.kind 不是 <c>goal</c>）是透明的：不计数、不报错。
/// 这正与 §646 guard 的 untracked 透明同构——用户直接插话不应该被当成一次系统回合。
/// </para>
/// <para>
/// <b>⚠️ 带 goal 标签但字段不合法的消息是坏日志，必须抛。</b>
/// 上游原话：malformed goal source throws。把它当成普通消息静默跳过，
/// 会让坏日志在回放时少算一个回合却看不出任何错误。
/// </para>
/// <para>
/// <b>⚠️ 回合必须是"当前活跃目标的下一回合"。</b> 五项同时成立才接纳：
/// 有当前目标、phase 为 active、goalId 相同、revision 相同、round 恰好
/// <c>roundsStarted + 1</c> 且不超过预算。任一项不符都抛
/// <c>not the next admitted round</c>（上游同一句，不细分原因——
/// 细分理由会诱导调用方按错误文案做流程判断）。
/// </para>
/// </remarks>
public static class GoalEvents
{
    /// <summary>用户消息事件的判别字段（本仓常量）。</summary>
    public const string UserMessageType = "user/message";

    /// <summary>变更事件的判别字段（上游 declare module 扩展的 <c>goal/change</c>）。</summary>
    public const string GoalChangeType = "goal/change";

    /// <summary>取事件里携带的 goal 变更数据（如果这条事件自称 goal/change）。</summary>
    /// <param name="event">会话事件。</param>
    /// <returns>变更载荷；不是 goal/change 事件时为 <see langword="null"/>。</returns>
    public static object? ChangeDataOf(SessionEvent @event) =>
        IsGoalChange(@event) ? ((UnknownSessionEvent)@event).Data : null;

    /// <summary>这条事件是不是一次 goal 变更（上游 <c>event.type === 'goal/change'</c>）。</summary>
    /// <param name="event">会话事件。</param>
    /// <returns>是则为真。</returns>
    /// <remarks>
    /// <b>用 <see cref="UnknownSessionEvent"/> 这个开放载体，而不是新建一个 <c>SessionEvent</c> 子类。</b>
    /// 会话层的"快照规则"是一张封闭表（内部类型集合），而它属于 <c>Dsh.Session</c>——本工程引用
    /// 不到，也不该反向依赖。上游这里用 <c>declare module</c> 往 <c>SessionEventMap</c> 里加一格，
    /// 在 C# 就是"用一个认不出的 type 携带载荷"，正是 <see cref="UnknownSessionEvent"/> 的设计用途
    /// （`C110`：认不出的类型走它，不是兜底而是设计）。新建子类的后果是 <c>Session.Append</c>
    /// 在快照规则表上抛——而那条路径只有在真会话上才走得到，内存判据看不见（§647）。
    /// </remarks>
    public static bool IsGoalChange(SessionEvent @event) =>
        @event is UnknownSessionEvent unknown
        && string.Equals(unknown.Type, GoalChangeType, StringComparison.Ordinal);

    /// <summary>把一条会话事件汇入折叠状态。</summary>
    /// <param name="state">累加器。</param>
    /// <param name="event">会话事件。</param>
    /// <exception cref="InvalidOperationException">坏日志（非法来源或越界回合）。</exception>
    public static void Apply(GoalFoldState state, SessionEvent @event)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(@event);

        if (IsGoalChange(@event))
        {
            var decoded = GoalChanges.Decode(((UnknownSessionEvent)@event).Data)
                ?? throw new InvalidOperationException(
                    $"goal change at session event {@event.Seq.Value} has an invalid kind");
            GoalFold.Apply(state, decoded);
            return;
        }

        if (!string.Equals(@event.Type, UserMessageType, StringComparison.Ordinal)
            || @event is not UserMessageEvent message)
        {
            return;
        }

        var source = GoalSourceOf(message.Message.Source);
        if (source is null)
        {
            return;
        }

        var current = state.Goal;
        if (current is null
            || current.Phase != GoalPhase.Active
            || source.GoalId != current.Id
            || source.Revision != current.Revision
            || source.Round != state.RoundsStarted + 1
            || source.Round > current.MaxGoalRounds)
        {
            throw new InvalidOperationException(
                $"goal round at session event {@event.Seq.Value} is not the next admitted round of the active goal");
        }

        state.RoundsStarted = source.Round;
    }

    /// <summary>把一串会话事件折叠成持久投影（上游 <c>foldGoal(events)</c> 的入口）。</summary>
    public static FoldedGoal Fold(IEnumerable<SessionEvent> events)
    {
        ArgumentNullException.ThrowIfNull(events);

        var state = GoalFoldState.Empty();
        foreach (var @event in events)
        {
            Apply(state, @event);
        }

        return new FoldedGoal(
            state.Goal is { } goal ? goal with { } : null,
            state.RoundsStarted,
            state.CreatedAt,
            state.UpdatedAt,
            state.LastRef);
    }

    /// <summary>
    ///  Narrow 到一条合法的 goal 来源：无关来源返回 <see langword="null"/>，
    ///  带 goal 标签但字段不合法则抛。
    /// </summary>
    private static GoalRoundSource? GoalSourceOf(MessageSource source)
    {
        if (!string.Equals(source.Kind, GoalRoundSource.KindValue, StringComparison.Ordinal))
        {
            return null;
        }

        if (source is not GoalRoundSource typed
            || string.IsNullOrEmpty(typed.GoalId.Value)
            || typed.Revision < 1
            || typed.Round < 1)
        {
            throw new InvalidOperationException("goal message source is invalid");
        }

        return typed;
    }
}

/// <summary>
/// goal 变更在会话日志里的事件载体工厂（上游用 <c>declare module</c> 扩展的
/// <c>SessionEvent&lt;'goal/change', GoalChangeMeta&gt;</c> 的 C# 等价物）。
/// </summary>
/// <remarks>
/// <b>产出的是 <see cref="UnknownSessionEvent"/>，不是新的事件子类。</b> 理由见
/// <see cref="GoalEvents.IsGoalChange"/>：会话层的快照规则是封闭表，新子类在真会话上 append 会抛。
/// <see cref="UnknownSessionEvent.Ignorable"/> 保持 false —— 它是持久真相，读一方认不出时必须拒绝重建，
/// 不能当可跳过的插件记录。
/// </remarks>
public static class GoalChangeEvents
{
    /// <summary>造一条 <c>goal/change</c> 候选事件（<see cref="Session.Append{T}"/> 会覆写 seq/time）。</summary>
    /// <param name="data">变更载荷。</param>
    /// <returns>待追加的事件。</returns>
    public static UnknownSessionEvent Create(object? data) => new(GoalEvents.GoalChangeType, data);
}
