namespace Dsh.Goal.Domain.Tests;

using System.Text.Json.Nodes;

using Dsh.Ai;
using Dsh.Schema;
using Dsh.Session;

/// <summary>
/// goal 投影单元的判据（上游 <c>projection.spec.ts:151-233</c>
/// <c>retains strict replay failures without throwing from the projection drive</c> 整块逐条反推）。
/// </summary>
/// <remarks>
/// <b>纯函数判据，不需要 service harness。</b> 这一块上游直接造 <c>state</c>／<c>event</c>
/// 调 <c>applyGoalProjection</c>；本片同样只造 JsonNode 与 SessionEvent。
/// 需要真注册表与 <c>ctx.goals</c> 的那几条（tailValues／HMR 卸载）留给 service 片。
/// </remarks>
public sealed class GoalProjectionTests
{
    private const int SeqOfChange = 1;

    private static GoalSnapshot Snapshot(GoalPhase phase = GoalPhase.Active, int max = 4) => new(
        new GoalId("g1"), 1, "x", phase, max,
        phase == GoalPhase.Blocked ? new GoalBlockReason("test-blocker", "Blocked.") : null);

    private static Dictionary<string, object?> Change(object? data, int seq = 1) => new(StringComparer.Ordinal)
    {
        ["kind"] = "goal/change",
        ["version"] = 1,
        ["operation"] = "create",
        ["goal"] = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["id"] = "g1",
            ["revision"] = 1,
            ["objective"] = "x",
            ["phase"] = "active",
            ["maxGoalRounds"] = 4,
        },
        ["roundsStarted"] = 0,
        ["createdAt"] = 1,
        ["updatedAt"] = 1,
    };

    private static UnknownSessionEvent ChangeEvent(object? data, int seq = SeqOfChange) =>
        new(GoalEvents.GoalChangeType, data) { Seq = new SessionSeq(seq) };

    private static GoalProjectionState State(GoalSnapshot? goal = null, int rounds = 0) => new(
        goal is null ? null : new GoalProjection(goal, rounds, 1, 1),
        [new GoalId("g1")],
        null);

    private static JsonNode StateJson(GoalProjectionState? state = null) =>
        GoalProjectionStateCodec.ToJson(state ?? State(Snapshot()));

    private static UserMessageEvent Round(int round, string kind = "goal", bool goalIdMatch = true) =>
        new(Messages.CreateUserMessage(
            [new TextBlock("continue")],
            kind == "goal"
                ? new GoalRoundSource(goalIdMatch ? new GoalId("g1") : new GoalId("other"), 1, round)
                : UserMessageSource.Instance))
        {
            Seq = new SessionSeq(2),
            SurfaceOp = SurfaceOp.Append,
        };

    // ── ① stateSchema：合法状态与三条 superRefine ──────────────────────────

    [Fact]
    public void StateSchemaAcceptsACanonicalState()
    {
        var state = StateJson();
        var result = GoalProjectionStateSchema.Instance.Validate(state);
        Assert.Empty(result.Issues ?? []);
        Assert.NotNull(result.Value);
    }

    [Fact]
    public void StateSchemaRejectsAMissingSeenGoalId()
    {
        var json = StateJson();
        json["seenGoalIds"] = new JsonArray();
        var result = GoalProjectionStateSchema.Instance.Validate(json);
        Assert.Contains(result.Issues ?? [], issue => issue.Message.Contains("retained among seen", StringComparison.Ordinal));
    }

    [Fact]
    public void StateSchemaRejectsAnUpdateBeforeCreation()
    {
        var json = StateJson();
        json["current"]!["updatedAt"] = JsonValue.Create(0);
        var result = GoalProjectionStateSchema.Instance.Validate(json);
        Assert.Contains(result.Issues ?? [], issue => issue.Message.Contains("precede its creation", StringComparison.Ordinal));
    }

    [Fact]
    public void StateSchemaRejectsRoundsBeyondTheBudget()
    {
        var json = StateJson();
        json["current"]!["roundsStarted"] = JsonValue.Create(5);
        var result = GoalProjectionStateSchema.Instance.Validate(json);
        Assert.Contains(result.Issues ?? [], issue => issue.Message.Contains("exceed its configured limit", StringComparison.Ordinal));
    }

    [Fact]
    public void InitStatePassesTheSchema()
    {
        var json = GoalProjectionStateCodec.ToJson(GoalProjectionState.Empty());
        var result = GoalProjectionStateSchema.Instance.Validate(json);
        Assert.Empty(result.Issues ?? []);
    }

    // ── ② applyGoalProjection：无关事件透明 ───────────────────────────────

    [Fact]
    public void APlainUserMessageKeepsTheSameState()
    {
        var state = GoalProjectionState.Empty();
        var next = GoalProjectionApply.Apply(state, Round(1, kind: "user"));
        Assert.Same(state, next);
    }

    [Fact]
    public void AIrrelevantEventKeepsTheSameState()
    {
        var state = State(Snapshot());
        var turn = new TurnStartEvent(1) { Seq = new SessionSeq(3) };
        Assert.Same(state, GoalProjectionApply.Apply(state, turn));
    }

    [Fact]
    public void AFailedStateShortCircuitsEveryEvent()
    {
        var failed = State(Snapshot()) with { Failure = "stop replay" };
        Assert.Same(failed, GoalProjectionApply.Apply(failed, ChangeEvent(new Dictionary<string, object?>())));
    }

    // ── ③ 合法回合推进与伪装成 spliced 的回合 ──────────────────────────────

    [Fact]
    public void AnAdmittedRoundAdvancesTheProjectionCounter()
    {
        var state = State(Snapshot());
        var next = GoalProjectionApply.Apply(state, Round(1));
        Assert.NotSame(state, next);
        Assert.Equal(1, next.Current!.RoundsStarted);
        Assert.Equal(1, next.Current.CreatedAt);
        Assert.Equal(1, next.Current.UpdatedAt);
    }

    [Fact]
    public void AQueuedRoundInAnInboxSpliceIsIgnored()
    {
        // 上游把 goal 来源塞进 agent/inbox/spliced 的 user 消息里：投影不该认。
        var state = State(Snapshot());
        var splice = new AgentInboxSplicedEvent(
            InboxTarget.NextStep, 0,
            [Messages.CreateUserMessage([new TextBlock("later round")], new GoalRoundSource(new GoalId("g1"), 1, 1))])
        {
            Seq = new SessionSeq(3),
        };
        Assert.Same(state, GoalProjectionApply.Apply(state, splice));
    }

    // ── ④ 严格回放失败记进 failure，不抛出 ────────────────────────────────

    [Fact]
    public void AMalformedGoalChangeRetainsAFailure()
    {
        // 上游 `{ kind:'goal/change', version:1, operation:'create' }`（缺字段）。
        var malformed = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["kind"] = "goal/change",
            ["version"] = 1,
            ["operation"] = "create",
        };
        var next = GoalProjectionApply.Apply(State(Snapshot()), ChangeEvent(malformed));
        Assert.NotNull(next.Failure);
        Assert.Contains("goal replay failed at session event 1", next.Failure, StringComparison.Ordinal);
        Assert.Contains("fields must be exactly", next.Failure, StringComparison.Ordinal);
    }

    [Fact]
    public void AMalformedGoalChangeOnAnEmptyStateRetainsAFailure()
    {
        var malformed = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["kind"] = "goal/change",
            ["version"] = 1,
            ["operation"] = "create",
        };
        var next = GoalProjectionApply.Apply(GoalProjectionState.Empty(), ChangeEvent(malformed));
        Assert.NotNull(next.Failure);
        Assert.Contains("fields must be exactly", next.Failure, StringComparison.Ordinal);
    }

    [Fact]
    public void ADeclaredGoalChangeWithAForeignKindRetainsAFailure()
    {
        var next = GoalProjectionApply.Apply(
            State(Snapshot()),
            ChangeEvent(new Dictionary<string, object?>(StringComparer.Ordinal) { ["kind"] = "not-a-goal-change" }, 4));
        Assert.NotNull(next.Failure);
        Assert.Contains("invalid kind", next.Failure, StringComparison.Ordinal);
    }

    [Fact]
    public void MissingTimestampsRetainAFailure()
    {
        // 上游用 `as never` 造「有 goal 但没时间戳」的状态；本仓用可空时间戳表达。
        var broken = new GoalProjectionState(
            new GoalProjection(Snapshot(), 0, null, null), [new GoalId("g1")], null);
        var next = GoalProjectionApply.Apply(broken, Round(1));
        Assert.NotNull(next.Failure);
        Assert.Contains("current goal fold lacks timestamps", next.Failure, StringComparison.Ordinal);
    }

    // ── ⑤ 投影单元元数据 ──────────────────────────────────────────────────

    [Fact]
    public void TheUnitCarriesTheGoalKeyAndCheckpointVersion()
    {
        Assert.Equal("goal", GoalProjectionUnit.Instance.Key);
        Assert.Equal(6, GoalProjectionUnit.Instance.StateVersion);
        Assert.Same(GoalProjectionStateSchema.Instance, GoalProjectionUnit.Instance.StateSchema);
    }

    [Fact]
    public void TheWireCropsTheStateToItsCurrentValue()
    {
        var state = StateJson();
        var view = GoalProjectionUnit.Instance.Wire.View(state);
        Assert.NotNull(view);
        Assert.Equal("g1", view["goal"]!["id"]!.GetValue<string>());
        Assert.Null(view["seenGoalIds"]);
        Assert.Empty(GoalProjectionViewSchema.Instance.Validate(view).Issues ?? []);
    }

    [Fact]
    public void TheWireViewRejectsTheWholeStateAsACurrentValue()
    {
        var whole = StateJson();
        var result = GoalProjectionViewSchema.Instance.Validate(whole);
        Assert.Contains(result.Issues ?? [], issue => issue.Message.Contains("unknown fields", StringComparison.Ordinal));
        Assert.Empty(GoalProjectionViewSchema.Instance.Validate(null).Issues ?? []);
    }
}
