namespace Dsh.Goal.Domain.Tests;

using Dsh.Ai;
using Dsh.Session;

/// <summary>
/// 会话事件侧的 goal 折叠判据（上游 <c>goal.spec.ts:631-652</c> 的
/// <c>ignores unrelated metadata</c>／<c>rejects rounds attributed to another goal</c>，
/// 以及 <c>appendRound</c> 的合法/越界分支）。
/// </summary>
public sealed class GoalEventsTests
{
    private static UserMessageEvent Round(
        GoalId id, int revision, int round, int seq = 1, bool normalSource = false)
    {
        MessageSource source = normalSource
            ? UserMessageSource.Instance
            : new GoalRoundSource(id, revision, round);
        return new UserMessageEvent(
            Messages.CreateUserMessage([new TextBlock("continue")], source))
        {
            Seq = new SessionSeq(seq),
            SurfaceOp = SurfaceOp.Append,
        };
    }

    private static UnknownSessionEvent Change(object? data, int seq = 1) => new(GoalEvents.GoalChangeType, data)
    {
        Seq = new SessionSeq(seq),
    };

    private static Dictionary<string, object?> SnapshotChange() => new(StringComparer.Ordinal)
    {
        ["kind"] = "goal/change",
        ["version"] = 1,
        ["operation"] = "create",
        ["goal"] = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["id"] = "goal-1",
            ["revision"] = 1,
            ["objective"] = "ship it",
            ["phase"] = "active",
            ["maxGoalRounds"] = 3,
        },
        ["roundsStarted"] = 0,
        ["createdAt"] = 10,
        ["updatedAt"] = 12,
    };

    private static GoalFoldState Active(GoalId? id = null, int revision = 1, int rounds = 0, int max = 3)
    {
        var state = GoalFoldState.Empty();
        GoalFold.Apply(state, new GoalChange.Snapshot(new GoalSnapshotChange(
            "create",
            new GoalSnapshot(id ?? new GoalId("goal-1"), revision, "ship it", GoalPhase.Active, max),
            rounds, 10, 12)));
        return state;
    }

    // ── ① 无关事件透明 ──────────────────────────────────────────────────────

    [Fact]
    public void IgnoresUnrelatedMessagesAndEvents()
    {
        var state = Active();
        GoalEvents.Apply(state, Round(new GoalId("goal-1"), 1, 1, normalSource: true));

        Assert.Equal(0, state.RoundsStarted);
    }

    [Fact]
    public void AMalformedGoalSourceFailsLoud()
    {
        var state = Active();
        // kind 是 goal 但字段不合法：Opaque 也带这个 kind，读侧必须拒，不能当普通消息跳过。
        var bad = new UserMessageEvent(Messages.CreateUserMessage(
            [new TextBlock("continue")],
            new OpaqueMessageSource("goal", "{\"kind\":\"goal\"}")))
        {
            Seq = new SessionSeq(1),
            SurfaceOp = SurfaceOp.Append,
        };

        var failure = Assert.Throws<InvalidOperationException>(() => GoalEvents.Apply(state, bad));
        Assert.Contains("goal message source is invalid", failure.Message, StringComparison.Ordinal);
    }

    // ── ② 合法回合推进 ──────────────────────────────────────────────────────

    [Fact]
    public void AnAdmittedRoundAdvancesTheCounter()
    {
        var state = Active();
        GoalEvents.Apply(state, Round(new GoalId("goal-1"), 1, 1));
        Assert.Equal(1, state.RoundsStarted);

        // 第二次回合必须带同一 goal 的下一版 revision；这里沿用 revision=1 是为了单测状态机，
        // 真实 service 每次回合后都会推进 revision（见 service 片的判据）。
        GoalEvents.Apply(state, Round(new GoalId("goal-1"), 1, 2));
        Assert.Equal(2, state.RoundsStarted);
    }

    [Fact]
    public void AFoldOverEventsAdvancesRoundsAfterCreate()
    {
        var folded = GoalEvents.Fold([
            Change(SnapshotChange(), 1),
            Round(new GoalId("goal-1"), 1, 1, 2),
        ]);

        Assert.Equal(1, folded.RoundsStarted);
        Assert.Equal("goal-1", folded.Goal?.Id.Value);
    }

    // ── ③ 越界回合 ──────────────────────────────────────────────────────────

    [Fact]
    public void RejectsRoundsAttributedToAnotherGoal()
    {
        var state = Active();

        var failure = Assert.Throws<InvalidOperationException>(
            () => GoalEvents.Apply(state, Round(new GoalId("goal-other"), 1, 1)));
        Assert.Contains("not the next admitted round", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsASkippedRoundNumber()
    {
        var state = Active();

        Assert.Throws<InvalidOperationException>(
            () => GoalEvents.Apply(state, Round(new GoalId("goal-1"), 1, 2)));
    }

    [Fact]
    public void RejectsARoundAgainstAStaleRevision()
    {
        var state = Active();

        Assert.Throws<InvalidOperationException>(
            () => GoalEvents.Apply(state, Round(new GoalId("goal-1"), 2, 1)));
    }

    [Fact]
    public void RejectsARoundBeyondTheBudget()
    {
        var state = Active(max: 1);
        state.RoundsStarted = 1; // 唯一一回合已用掉

        Assert.Throws<InvalidOperationException>(
            () => GoalEvents.Apply(state, Round(new GoalId("goal-1"), 1, 2)));
    }

    [Fact]
    public void RejectsARoundWhenTheGoalIsPaused()
    {
        var state = Active();
        state.Goal = state.Goal! with { Phase = GoalPhase.Paused };

        Assert.Throws<InvalidOperationException>(
            () => GoalEvents.Apply(state, Round(new GoalId("goal-1"), 1, 1)));
    }

    [Fact]
    public void RejectsARoundBeforeAnyGoalExists()
    {
        var state = GoalFoldState.Empty();

        Assert.Throws<InvalidOperationException>(
            () => GoalEvents.Apply(state, Round(new GoalId("goal-1"), 1, 1)));
    }

    // ── ④ goal/change 事件 ──────────────────────────────────────────────────

    [Fact]
    public void AGoalChangeEventIsDecodedAndApplied()
    {
        var state = GoalFoldState.Empty();
        GoalEvents.Apply(state, Change(SnapshotChange()));

        Assert.Equal("goal-1", state.Goal?.Id.Value);
        Assert.Equal(1, state.Goal?.Revision);
        Assert.Equal(new GoalRef(new GoalId("goal-1"), 1), state.LastRef);
    }

    [Fact]
    public void AGoalChangeEventWithUnrelatedDataFailsLoud()
    {
        var state = GoalFoldState.Empty();

        var failure = Assert.Throws<InvalidOperationException>(
            () => GoalEvents.Apply(state, Change(new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["kind"] = "other",
            })));
        Assert.Contains("invalid kind", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AMalformedGoalChangeEventPropagatesTheDecoderFailure()
    {
        var state = GoalFoldState.Empty();
        var value = SnapshotChange();
        value["version"] = 2;

        Assert.Throws<FormatException>(() => GoalEvents.Apply(state, Change(value)));
    }
}
