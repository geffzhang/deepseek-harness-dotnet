namespace Dsh.Goal.Domain.Tests;

/// <summary>
/// 状态转移折叠的判据（上游 <c>goal.spec.ts:554</c> 的 fold 用例：
/// <c>oneChange</c>/<c>foldPair</c> 与各项 phase transition 断言）。
/// </summary>
/// <remarks>
/// <b>⚠️ 本片判的是纯状态机</b>（解码之后的那半）：create 前置、精确一版递增、
/// 计数器/时间戳保持、定义字段只有 edit 可改、五种 phase 转移、回合预算、clear 墓碑。
/// 上游 <c>applyGoalEvent</c> 里 user/message 推进回合那条支需要 SessionEvent 夹具，
/// 随 service 那一片补。
/// </remarks>
public sealed class GoalFoldTests
{
    private static GoalSnapshot Snapshot(
        string id = "goal-1", int revision = 1, string objective = "ship it",
        GoalPhase phase = GoalPhase.Active, int maxRounds = 3,
        GoalBlockReason? reason = null) =>
        new(new GoalId(id), revision, objective, phase, maxRounds, reason);

    private static GoalChange.Snapshot Create(
        string id = "goal-1", int revision = 1, GoalPhase phase = GoalPhase.Active,
        int rounds = 0, int createdAt = 10, int updatedAt = 12) =>
        new(new GoalSnapshotChange(
            "create", Snapshot(id, revision, "ship it", phase), rounds, createdAt, updatedAt));

    private static GoalChange.Snapshot Mutate(
        string operation, GoalSnapshot goal, int rounds = 0, int createdAt = 10, int updatedAt = 12) =>
        new(new GoalSnapshotChange(operation, goal, rounds, createdAt, updatedAt));

    private static void Apply(params GoalChange[] changes)
    {
        var state = GoalFoldState.Empty();
        foreach (var change in changes)
        {
            GoalFold.Apply(state, change);
        }
    }

    // ── ① create 前置 ───────────────────────────────────────────────────────

    [Fact]
    public void AcceptsAFreshActiveRevisionOneCreateWithZeroRounds()
    {
        var folded = GoalFold.Fold([Create()]);

        Assert.Equal("goal-1", folded.Goal?.Id.Value);
        Assert.Equal(0, folded.RoundsStarted);
        Assert.Equal(10, folded.CreatedAt);
        Assert.Equal(12, folded.UpdatedAt);
        Assert.Equal(new GoalRef(new GoalId("goal-1"), 1), folded.LastRef);
    }

    [Theory]
    [InlineData(2, GoalPhase.Active, 0)]
    [InlineData(1, GoalPhase.Paused, 0)]
    [InlineData(1, GoalPhase.Active, 1)]
    public void RejectsAnInvalidCreate(int revision, GoalPhase phase, int rounds)
    {
        var failure = Assert.Throws<InvalidOperationException>(() => Apply(Create(revision: revision, phase: phase, rounds: rounds)));
        Assert.Contains("goal create requires", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsReusingAGoalIdentityAfterClear()
    {
        var first = Create();
        var clear = new GoalChange.Clear(
            new GoalClearChange(new GoalRef(new GoalId("goal-1"), 2), 14));

        var failure = Assert.Throws<InvalidOperationException>(
            () => Apply(first, clear, Create(createdAt: 20, updatedAt: 20)));
        Assert.Contains("goal create requires", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AllowsANewGoalAfterThePreviousOneIsComplete()
    {
        // create 的前置不是"没有任何旧目标"，而是"旧目标已 complete"。
        var complete = Mutate("complete", Snapshot(revision: 2, phase: GoalPhase.Complete), updatedAt: 14);
        Apply(Create(), complete, Create(id: "goal-2", createdAt: 20, updatedAt: 20));
    }

    // ── ② 非 create 必须有当前目标 ──────────────────────────────────────────

    [Fact]
    public void AnEditWithoutACurrentGoalFails()
    {
        var failure = Assert.Throws<InvalidOperationException>(
            () => Apply(Mutate("edit", Snapshot(revision: 1))));
        Assert.Contains("requires a current goal", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AClearWithoutACurrentGoalFails()
    {
        var failure = Assert.Throws<InvalidOperationException>(
            () => Apply(new GoalChange.Clear(
                new GoalClearChange(new GoalRef(new GoalId("goal-1"), 1), 12))));
        Assert.Contains("clear requires a current goal", failure.Message, StringComparison.Ordinal);
    }

    // ── ③ 精确一版递增 + 计数器保持 ─────────────────────────────────────────

    [Theory]
    [InlineData("stale-id", 2)]
    [InlineData("goal-1", 3)]
    public void RejectsStaleIdentityOrNonConsecutiveRevision(string id, int revision)
    {
        var failure = Assert.Throws<InvalidOperationException>(
            () => Apply(Create(), Mutate("edit", Snapshot(id, revision))));
        Assert.Contains("must advance the current goal by one revision", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsChangedCountersOrTimestamps()
    {
        var failure = Assert.Throws<InvalidOperationException>(
            () => Apply(Create(), Mutate("edit", Snapshot(revision: 2), rounds: 1)));
        Assert.Contains("does not preserve the current counters and timestamps", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsTimestampsGoingBackwards()
    {
        var failure = Assert.Throws<InvalidOperationException>(
            () => Apply(Create(), Mutate("edit", Snapshot(revision: 2), updatedAt: 9)));
        Assert.Contains("does not preserve the current counters and timestamps", failure.Message, StringComparison.Ordinal);
    }

    // ── ④ 定义字段与 phase 转移 ─────────────────────────────────────────────

    [Fact]
    public void OnlyEditCanChangeTheObjectiveOrRoundBudget()
    {
        var failure = Assert.Throws<InvalidOperationException>(
            () => Apply(Create(), Mutate("pause", Snapshot(revision: 2, objective: "changed"))));
        Assert.Contains("pause cannot change objective or maxGoalRounds", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnEditMayChangeTheObjectiveButNotThePhase()
    {
        Apply(Create(), Mutate("edit", Snapshot(revision: 2, objective: "changed")));
    }

    [Fact]
    public void AnEditCannotChangeThePhase()
    {
        var failure = Assert.Throws<InvalidOperationException>(
            () => Apply(Create(), Mutate("edit", Snapshot(revision: 2, phase: GoalPhase.Paused))));
        Assert.Contains("edit cannot change phase or blocked reason", failure.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(GoalPhase.Paused, GoalPhase.Paused)]
    [InlineData(GoalPhase.Blocked, GoalPhase.Paused)]
    public void RejectsAnInvalidPauseTransition(GoalPhase from, GoalPhase to)
    {
        var first = Create();
        var state = GoalFoldState.Empty();
        GoalFold.Apply(state, first);
        state.Goal = Snapshot(revision: 1, phase: from);

        var failure = Assert.Throws<InvalidOperationException>(
            () => GoalFold.Apply(state, Mutate("pause", Snapshot(revision: 2, phase: to))));
        Assert.Contains("pause has an invalid phase transition", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ResumeIsRejectedWhenTheRoundBudgetIsExhausted()
    {
        var state = GoalFoldState.Empty();
        GoalFold.Apply(state, Create());
        state.Goal = Snapshot(revision: 1, phase: GoalPhase.Paused, maxRounds: 2);
        state.RoundsStarted = 2;

        var failure = Assert.Throws<InvalidOperationException>(
            () => GoalFold.Apply(state, Mutate("resume", Snapshot(revision: 2, maxRounds: 2), rounds: 2)));
        Assert.Contains("exhausted round budget", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void CompleteCannotBeAppliedTwice()
    {
        var state = GoalFoldState.Empty();
        GoalFold.Apply(state, Create());
        state.Goal = Snapshot(revision: 1, phase: GoalPhase.Complete);

        var failure = Assert.Throws<InvalidOperationException>(
            () => GoalFold.Apply(state, Mutate("complete", Snapshot(revision: 2, phase: GoalPhase.Complete))));
        Assert.Contains("complete has an invalid phase transition", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void BlockRequiresAnActiveCurrentPhase()
    {
        var state = GoalFoldState.Empty();
        GoalFold.Apply(state, Create());
        state.Goal = Snapshot(revision: 1, phase: GoalPhase.Paused);

        var failure = Assert.Throws<InvalidOperationException>(
            () => GoalFold.Apply(state, Mutate("block", Snapshot(revision: 2, phase: GoalPhase.Blocked))));
        Assert.Contains("block has an invalid phase transition", failure.Message, StringComparison.Ordinal);
    }

    // ── ⑤ clear ─────────────────────────────────────────────────────────────

    [Fact]
    public void AClearReturnsTheFoldToItsEmptyShapeButKeepsTheTombstoneRef()
    {
        var folded = GoalFold.Fold([
            Create(),
            new GoalChange.Clear(new GoalClearChange(new GoalRef(new GoalId("goal-1"), 2), 14)),
        ]);

        Assert.Null(folded.Goal);
        Assert.Equal(0, folded.RoundsStarted);
        Assert.Null(folded.CreatedAt);
        Assert.Null(folded.UpdatedAt);
        Assert.Equal(new GoalRef(new GoalId("goal-1"), 2), folded.LastRef);
    }

    [Fact]
    public void AClearTimestampCannotPrecedeTheCurrentUpdate()
    {
        var failure = Assert.Throws<InvalidOperationException>(() => Apply(
            Create(),
            new GoalChange.Clear(new GoalClearChange(new GoalRef(new GoalId("goal-1"), 2), 11))));
        Assert.Contains("clear timestamp cannot precede", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AClearMustAdvanceExactlyOneRevision()
    {
        var failure = Assert.Throws<InvalidOperationException>(() => Apply(
            Create(),
            new GoalChange.Clear(new GoalClearChange(new GoalRef(new GoalId("goal-1"), 3), 14))));
        Assert.Contains("must advance the current goal by one revision", failure.Message, StringComparison.Ordinal);
    }
}
