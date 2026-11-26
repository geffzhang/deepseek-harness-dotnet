namespace Dsh.Goal.Domain;

using System.Text.Json.Nodes;

using Dsh.Schema;
using Dsh.Session;
using Dsh.Session.Projection;

/// <summary>
/// 把一条已提交会话事件折进 goal 投影，且<b>不把严格回放失败抛给投影注册表</b>
/// （上游 <c>applyGoalProjection</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>失败是状态，不是异常。</b> 第一条坏的自有事件被记进 <c>failure</c>，宿主侧 goal 访问
/// 据此拒绝（见 service 片的 <c>state()</c>），而客户端视图停在最后一个合法目标上。
/// 若把异常抛出去，投影驱动会把整个会话当成"没有 goal"，用户静默丢失目标。
/// </para>
/// <para>
/// <b>无关事件必须返回同一引用。</b> 上游的 <c>apply</c> 用它跳过下游全部工作；本仓
/// <see cref="ProjectionIdentity.Same"/> 同样按引用判，返回一个内容相同的新对象会让
/// 每次重放都触发一轮无谓通知。
/// </para>
/// </remarks>
public static class GoalProjectionApply
{
    /// <summary>折叠一条事件；无关事件或已失败状态返回 <paramref name="state"/> 本身。</summary>
    public static GoalProjectionState Apply(GoalProjectionState state, SessionEvent @event)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(@event);

        if (state.Failure is not null)
        {
            return state;
        }

        if (!GoalEvents.IsGoalChange(@event)
            && !(@event is UserMessageEvent message
                && string.Equals(message.Message.Source.Kind, GoalRoundSource.KindValue, StringComparison.Ordinal)))
        {
            return state;
        }

        var folded = ToFoldState(state);
        try
        {
            GoalEvents.Apply(folded, @event);
            return FromFoldState(folded);
        }
        catch (Exception error)
        {
            var text = error is GoalError goalError ? goalError.Message : error.Message;
            return state with { Failure = $"goal replay failed at session event {@event.Seq.Value}: {text}" };
        }
    }

    private static GoalFoldState ToFoldState(GoalProjectionState state)
    {
        var folded = GoalFoldState.Empty();
        if (state.Current is { } current)
        {
            folded.Goal = current.Goal;
            folded.RoundsStarted = current.RoundsStarted;
            folded.CreatedAt = current.CreatedAt;
            folded.UpdatedAt = current.UpdatedAt;
        }

        foreach (var id in state.SeenGoalIds)
        {
            folded.SeenGoalIds.Add(id);
        }

        return folded;
    }

    private static GoalProjectionState FromFoldState(GoalFoldState folded)
    {
        GoalProjection? current = null;
        if (folded.Goal is { } goal)
        {
            var createdAt = folded.CreatedAt
                ?? throw new InvalidOperationException("current goal fold lacks timestamps");
            var updatedAt = folded.UpdatedAt
                ?? throw new InvalidOperationException("current goal fold lacks timestamps");
            current = new GoalProjection(goal, folded.RoundsStarted, createdAt, updatedAt);
        }

        return new GoalProjectionState(current, [.. folded.SeenGoalIds], null);
    }
}

/// <summary>
/// <c>goal</c> 投影单元（上游 <c>goalProjectionDefinition</c>，<c>stateVersion: 6</c>）。
/// </summary>
/// <remarks>
/// <b>视图是 <c>state.current</c>，不是整个状态。</b> 上游
/// <c>wire: { viewSchema: goalProjectionSchema, view: state =&gt; state.current }</c>，
/// 客户端从投影快照读到的只有当前目标（或 null），<c>seenGoalIds</c> 与 <c>failure</c>
/// 是宿主内部字段。service 的 <c>get</c> 再按 <c>GoalView</c> 补上进程本地 activation——
/// activation 绝不能进投影缓存，否则进程本地状态会被持久化。
/// </remarks>
public sealed class GoalProjectionUnit : ProjectionUnit
{
    public const string ProjectionKey = "goal";

    /// <summary>上游 <c>stateVersion: 6</c>；序列化或折叠语义一变就要加一。</summary>
    public const int ProjectionStateVersion = 6;

    public static GoalProjectionUnit Instance { get; } = new();

    public override string Key => ProjectionKey;

    public override IConfigSchema StateSchema => GoalProjectionStateSchema.Instance;

    public override int StateVersion => ProjectionStateVersion;

    /// <summary>客户端视图 = <c>state.current</c>（上游 <c>wire.view</c>）。</summary>
    public override ProjectionWire Wire { get; } = new(
        GoalProjectionViewSchema.Instance,
        static state => state is JsonObject record ? record["current"]?.DeepClone() : null);

    public override JsonNode? Init(SessionHeader header, SessionLogOffset inheritedEventCount) =>
        GoalProjectionStateCodec.ToJson(GoalProjectionState.Empty());

    public override JsonNode? Apply(JsonNode? state, SessionEvent sessionEvent)
    {
        ArgumentNullException.ThrowIfNull(sessionEvent);

        var typed = state is null ? GoalProjectionState.Empty() : GoalProjectionStateCodec.FromJson(state);
        var next = GoalProjectionApply.Apply(typed, sessionEvent);
        return ReferenceEquals(next, typed) ? state : GoalProjectionStateCodec.ToJson(next);
    }
}
