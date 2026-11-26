namespace Dsh.Goal.Service.Tests;

using Dsh.AgentLoop;
using Dsh.Cordis;
using Dsh.Goal.Domain;
using Dsh.Session;

/// <summary>
/// GoalService 变更的判据（上游 <c>goal.spec.ts:312-553</c>
/// <c>describe('GoalService mutations')</c> 逐条反推）。
/// </summary>
/// <remarks>
/// <b>要真 harness。</b> 每条都经过"写日志 → 投影驱动 → 读状态"整条链；回合预算那条还要
/// 真的追加平衡回合（<see cref="GoalHarness.AppendRound"/>）。
/// </remarks>
public sealed class GoalServiceMutationTests
{
    [Fact]
    public async Task AdaptsRemoteCreationAndReusesBusinessMethods()
    {
        var (harness, agent) = await GoalHarness.StartAsync();
        var created = harness.Service.RemoteExportCreate(agent, new CreateGoalRequest("remote lifecycle"));

        var edited = harness.Service.Edit(agent, created.Ref, new EditGoalRequest(Objective: "edited remotely"));
        var paused = harness.Service.Pause(agent, new GoalRef(edited.Id, edited.Revision));
        var resumed = harness.Service.Resume(agent, new GoalRef(paused.Id, paused.Revision));
        var completed = harness.Service.Complete(agent, new GoalRef(resumed.Id, resumed.Revision));
        var cleared = harness.Service.Clear(agent, new GoalRef(completed.Id, completed.Revision));

        Assert.Equal("edited remotely", edited.Objective);
        Assert.Equal(2, edited.Revision);
        Assert.Equal(GoalPhase.Paused, paused.Phase);
        Assert.Equal(3, paused.Revision);
        Assert.Equal(GoalPhase.Active, resumed.Phase);
        Assert.Equal(4, resumed.Revision);
        Assert.Equal(GoalPhase.Complete, completed.Phase);
        Assert.Equal(5, completed.Revision);
        Assert.Equal(created.Ref.Id, cleared.Id);
        Assert.Equal(6, cleared.Revision);
    }

    [Fact]
    public async Task EditsWithCompareAndSetRevisionsAndRejectsEmptyEdits()
    {
        var (harness, agent) = await GoalHarness.StartAsync();
        var created = harness.Service.Create(agent, new CreateGoalRequest("old", 4));
        var reference = new GoalRef(created.Id, created.Revision);

        var empty = Assert.Throws<GoalError>(() => harness.Service.Edit(agent, reference, new EditGoalRequest()));
        Assert.Equal(GoalErrorCodes.InvalidEdit, empty.Code);

        var objective = harness.Service.Edit(agent, reference, new EditGoalRequest(Objective: " new "));
        Assert.Equal("new", objective.Objective);
        Assert.Equal(4, objective.MaxGoalRounds);
        Assert.Equal(2, objective.Revision);
        Assert.Equal(GoalActivation.Armed, objective.Activation);

        // 用过期的 ref 再改一次：revision 1 已经不是当前的了。
        var stale = Assert.Throws<GoalError>(() => harness.Service.Edit(agent, reference, new EditGoalRequest(MaxGoalRounds: 8)));
        Assert.Equal(GoalErrorCodes.StaleRevision, stale.Code);

        var cap = harness.Service.Edit(agent, new GoalRef(objective.Id, objective.Revision), new EditGoalRequest(MaxGoalRounds: 8));
        Assert.Equal("new", cap.Objective);
        Assert.Equal(8, cap.MaxGoalRounds);
        Assert.Equal(3, cap.Revision);

        var blank = Assert.Throws<GoalError>(
            () => harness.Service.Edit(agent, new GoalRef(cap.Id, cap.Revision), new EditGoalRequest(Objective: " ")));
        Assert.Equal(GoalErrorCodes.InvalidObjective, blank.Code);
    }

    [Fact]
    public async Task SupportsPauseResumeBlockAndCompletionTransitions()
    {
        var (harness, agent) = await GoalHarness.StartAsync();
        var goal = harness.Service.Create(agent, new CreateGoalRequest("lifecycle"));

        goal = harness.Service.Pause(agent, new GoalRef(goal.Id, goal.Revision));
        Assert.Equal(GoalPhase.Paused, goal.Phase);
        Assert.Equal(GoalActivation.Disarmed, goal.Activation);
        Assert.Equal(2, goal.Revision);

        goal = harness.Service.Resume(agent, new GoalRef(goal.Id, goal.Revision));
        Assert.Equal(GoalPhase.Active, goal.Phase);
        Assert.Equal(GoalActivation.Armed, goal.Activation);
        Assert.Equal(3, goal.Revision);

        goal = harness.Service.Block(
            agent,
            new GoalRef(goal.Id, goal.Revision),
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["code"] = "needs-input",
                ["message"] = "A choice is required.",
            });
        Assert.Equal(GoalPhase.Blocked, goal.Phase);
        Assert.Equal(new GoalBlockReason("needs-input", "A choice is required."), goal.BlockedReason);
        Assert.Equal(GoalActivation.Disarmed, goal.Activation);

        goal = harness.Service.Resume(agent, new GoalRef(goal.Id, goal.Revision));
        goal = harness.Service.Pause(agent, new GoalRef(goal.Id, goal.Revision));
        goal = harness.Service.Complete(agent, new GoalRef(goal.Id, goal.Revision));
        Assert.Equal(GoalPhase.Complete, goal.Phase);
        Assert.Equal(GoalActivation.Disarmed, goal.Activation);

        var invalid = Assert.Throws<GoalError>(() => harness.Service.Resume(agent, new GoalRef(goal.Id, goal.Revision)));
        Assert.Equal(GoalErrorCodes.InvalidTransition, invalid.Code);
    }

    [Fact]
    public async Task AllowsCompletionFromEveryStoppedPhase()
    {
        foreach (var stop in new[] { "paused", "blocked" })
        {
            var (harness, agent) = await GoalHarness.StartAsync();
            var goal = harness.Service.Create(agent, new CreateGoalRequest(stop));
            goal = stop == "paused"
                ? harness.Service.Pause(agent, new GoalRef(goal.Id, goal.Revision))
                : harness.Service.Block(
                    agent,
                    new GoalRef(goal.Id, goal.Revision),
                    new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["code"] = "test-blocker",
                        ["message"] = "Blocked for the test.",
                    });

            var complete = harness.Service.Complete(agent, new GoalRef(goal.Id, goal.Revision));
            var replacement = harness.Service.Create(agent, new CreateGoalRequest($"after {stop}"));
            Assert.Equal(GoalPhase.Complete, complete.Phase);
            Assert.NotEqual(complete.Id, replacement.Id);
            Assert.Equal(1, replacement.Revision);
        }
    }

    [Fact]
    public async Task RejectsReplacementAndInvalidTransitionsWhileResumable()
    {
        var (harness, agent) = await GoalHarness.StartAsync();
        var goal = harness.Service.Create(agent, new CreateGoalRequest("still active"));

        var exists = Assert.Throws<GoalError>(() => harness.Service.Create(agent, new CreateGoalRequest("replacement")));
        Assert.Equal(GoalErrorCodes.AlreadyExists, exists.Code);

        var resumeActive = Assert.Throws<GoalError>(() => harness.Service.Resume(agent, new GoalRef(goal.Id, goal.Revision)));
        Assert.Equal(GoalErrorCodes.InvalidTransition, resumeActive.Code);

        var paused = harness.Service.Pause(agent, new GoalRef(goal.Id, goal.Revision));
        var pausePaused = Assert.Throws<GoalError>(() => harness.Service.Pause(agent, new GoalRef(paused.Id, paused.Revision)));
        Assert.Equal(GoalErrorCodes.InvalidTransition, pausePaused.Code);

        var blockPaused = Assert.Throws<GoalError>(() => harness.Service.Block(
            agent,
            new GoalRef(paused.Id, paused.Revision),
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["code"] = "test-blocker",
                ["message"] = "Blocked for the test.",
            }));
        Assert.Equal(GoalErrorCodes.InvalidTransition, blockPaused.Code);
    }

    [Fact]
    public async Task RecordsCanonicalBlockerReasonsAndEnforcesTheRoundCapOnResume()
    {
        var (harness, agent) = await GoalHarness.StartAsync();
        var goal = harness.Service.Create(agent, new CreateGoalRequest("bounded", 2));
        var reference = new GoalRef(goal.Id, goal.Revision);

        foreach (var bad in new object?[]
        {
            null,
            new string[] { "blocked" },
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["code"] = 1, ["message"] = "invalid code" },
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["code"] = "round-limit", ["message"] = 1 },
        })
        {
            var error = Assert.Throws<GoalError>(() => harness.Service.Block(agent, reference, bad));
            Assert.Equal(GoalErrorCodes.InvalidBlockReason, error.Code);
        }

        var nonCanonical = Assert.Throws<GoalError>(() => harness.Service.Block(
            agent, reference,
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["code"] = "Not Canonical", ["message"] = "invalid code" }));
        Assert.Equal(GoalErrorCodes.InvalidBlockReason, nonCanonical.Code);

        var blank = Assert.Throws<GoalError>(() => harness.Service.Block(
            agent, reference,
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["code"] = "round-limit", ["message"] = "   " }));
        Assert.Equal(GoalErrorCodes.InvalidBlockReason, blank.Code);

        harness.AppendRound(agent, reference, 1);
        Assert.Equal(1, harness.Service.Get(agent)!.RoundsStarted);
        harness.AppendRound(agent, reference, 2);

        goal = harness.Service.Block(
            agent, reference,
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["code"] = "round-limit",
                ["message"] = "  Goal round limit reached.  ",
            });
        Assert.Equal(GoalPhase.Blocked, goal.Phase);
        Assert.Equal(new GoalBlockReason("round-limit", "Goal round limit reached."), goal.BlockedReason);
        Assert.Equal(2, goal.RoundsStarted);
        Assert.Equal(GoalActivation.Disarmed, goal.Activation);

        // 预算耗尽：resume 必须拒。
        var exhausted = Assert.Throws<GoalError>(() => harness.Service.Resume(agent, new GoalRef(goal.Id, goal.Revision)));
        Assert.Equal(GoalErrorCodes.InvalidTransition, exhausted.Code);

        // 提高预算后可以恢复，且阻断理由消失。
        goal = harness.Service.Edit(agent, new GoalRef(goal.Id, goal.Revision), new EditGoalRequest(MaxGoalRounds: 3));
        Assert.Equal(new GoalBlockReason("round-limit", "Goal round limit reached."), goal.BlockedReason);
        goal = harness.Service.Resume(agent, new GoalRef(goal.Id, goal.Revision));
        Assert.Equal(GoalPhase.Active, goal.Phase);
        Assert.Equal(3, goal.MaxGoalRounds);
        Assert.Equal(GoalActivation.Armed, goal.Activation);
        Assert.Null(goal.BlockedReason);

        harness.AppendRound(agent, new GoalRef(goal.Id, goal.Revision), 3);
        goal = harness.Service.Block(
            agent, new GoalRef(goal.Id, goal.Revision),
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["code"] = "round-limit",
                ["message"] = "Goal round limit reached.",
            });
        Assert.Equal(GoalPhase.Complete, harness.Service.Complete(agent, new GoalRef(goal.Id, goal.Revision)).Phase);
    }

    [Fact]
    public async Task ClearsThroughARevisionedTombstoneAndPermitsAFreshGoal()
    {
        var (harness, agent) = await GoalHarness.StartAsync();
        var goal = harness.Service.Create(agent, new CreateGoalRequest("temporary"));

        var tombstone = harness.Service.Clear(agent, new GoalRef(goal.Id, goal.Revision));
        Assert.Equal(goal.Id, tombstone.Id);
        Assert.Equal(2, tombstone.Revision);
        Assert.Null(harness.Service.Get(agent));

        var folded = GoalEvents.Fold(agent.Session.SnapshotEvents());
        Assert.Equal(0, folded.RoundsStarted);
        Assert.Equal(tombstone, folded.LastRef);

        var missing = Assert.Throws<GoalError>(() => harness.Service.Clear(agent, new GoalRef(goal.Id, goal.Revision)));
        Assert.Equal(GoalErrorCodes.NotFound, missing.Code);

        var next = harness.Service.Create(agent, new CreateGoalRequest("fresh"));
        Assert.NotEqual(goal.Id, next.Id);
    }

    [Fact]
    public async Task KeepsPerGoalTimestampsMonotonicWhenTheWallClockMovesBackward()
    {
        var (harness, agent) = await GoalHarness.StartAsync();
        harness.Service.UseClock(static () => 100);
        var goal = harness.Service.Create(agent, new CreateGoalRequest("monotonic time"));

        harness.Service.UseClock(static () => 90);
        goal = harness.Service.Pause(agent, new GoalRef(goal.Id, goal.Revision));
        Assert.Equal(100, goal.UpdatedAt);

        harness.Service.UseClock(static () => 80);
        var tombstone = harness.Service.Clear(agent, new GoalRef(goal.Id, goal.Revision));

        var decoded = agent.Session.SnapshotEvents()
            .Select(GoalEvents.ChangeDataOf)
            .Select(GoalChanges.Decode)
            .ToList();
        var clear = Assert.IsType<GoalChange.Clear>(decoded.Last());
        Assert.Equal(100, clear.Value.ClearedAt);
        Assert.Equal(tombstone, clear.Value.Cleared);
        Assert.NotNull(GoalEvents.Fold(agent.Session.SnapshotEvents()));
    }

    [Fact]
    public async Task ContainsGoalNotificationFailuresAndPreservesLaterListeners()
    {
        var (harness, agent) = await GoalHarness.StartAsync();
        var seen = new List<string>();

        harness.Ctx.On(GoalService.ChangedEvent, _ => throw new InvalidOperationException("broken observer"));
        harness.Ctx.On(GoalService.ChangedEvent, args =>
        {
            seen.Add(((GoalChanged)args[0]!).Operation);
            return null;
        });

        var goal = harness.Service.Create(agent, new CreateGoalRequest("notify"));
        Assert.Equal(GoalPhase.Active, goal.Phase);
        Assert.Equal(["create"], seen);
    }

    [Fact]
    public async Task CommitsConsecutiveRevisionsThroughDurableGoalEvents()
    {
        var (harness, agent) = await GoalHarness.StartAsync();
        var goal = harness.Service.Create(agent, new CreateGoalRequest("deferred", 5));
        goal = harness.Service.Edit(agent, new GoalRef(goal.Id, goal.Revision), new EditGoalRequest(Objective: "deferred edit"));
        goal = harness.Service.Pause(agent, new GoalRef(goal.Id, goal.Revision));

        Assert.Equal(3, goal.Revision);
        Assert.Equal(GoalPhase.Paused, goal.Phase);
        Assert.Equal(GoalActivation.Disarmed, goal.Activation);
        Assert.Equal(
            [GoalEvents.GoalChangeType, GoalEvents.GoalChangeType, GoalEvents.GoalChangeType],
            agent.Session.SnapshotEvents().Select(static e => e.Type));

        var current = harness.Service.Get(agent);
        Assert.NotNull(current);
        Assert.Equal(3, current.Revision);
        Assert.Equal(GoalPhase.Paused, current.Phase);

        var folded = GoalEvents.Fold(agent.Session.SnapshotEvents());
        Assert.Equal(3, folded.Goal!.Revision);
        Assert.Equal(GoalPhase.Paused, folded.Goal.Phase);
    }

    [Fact]
    public async Task DoesNotDelegateGoalPersistenceToAgentInjection()
    {
        var (harness, agent) = await GoalHarness.StartAsync();
        var goal = harness.Service.Create(agent, new CreateGoalRequest("persist directly"));
        Assert.Equal("persist directly", goal.Objective);
        Assert.Equal(1, goal.Revision);
        Assert.Equal([GoalEvents.GoalChangeType], agent.Session.SnapshotEvents().Select(static e => e.Type));
    }

    [Fact]
    public async Task ObservesAnExternalGoalChangeAndDisarmsLocalActivation()
    {
        var (harness, agent) = await GoalHarness.StartAsync();
        var created = harness.Service.Create(agent, new CreateGoalRequest("before external edit", 4));
        Assert.Equal(GoalActivation.Armed, created.Activation);

        // 外部直接 append 一条一条 edit 变更（不经过本服务的 commit）。
        agent.Session.Append(GoalChangeEvents.Create(new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["kind"] = "goal/change",
            ["version"] = GoalChanges.ChangeVersion,
            ["operation"] = "edit",
            ["goal"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["id"] = created.Id.Value,
                ["revision"] = created.Revision + 1,
                ["objective"] = "observe external append",
                ["phase"] = "active",
                ["maxGoalRounds"] = 4,
            },
            ["roundsStarted"] = created.RoundsStarted,
            ["createdAt"] = created.CreatedAt,
            ["updatedAt"] = created.UpdatedAt,
        }));

        var current = harness.Service.Get(agent);
        Assert.NotNull(current);
        Assert.Equal(created.Id, current.Id);
        Assert.Equal("observe external append", current.Objective);
        Assert.Equal(GoalActivation.Disarmed, current.Activation);
    }

    [Fact]
    public async Task PublishesAMutationConsistentlyToAReentrantSessionObserver()
    {
        var (harness, agent) = await GoalHarness.StartAsync();
        GoalView? observed = null;
        harness.Ctx.On(SessionStore.EventEvent, args =>
        {
            if (args is [Session session, SessionEvent { } evt]
                && ReferenceEquals(session, agent.Session)
                && string.Equals(evt.Type, GoalEvents.GoalChangeType, StringComparison.Ordinal))
            {
                observed = harness.Service.Get(agent);
            }

            return null;
        });

        var created = harness.Service.Create(agent, new CreateGoalRequest("publish once"));
        Assert.NotNull(observed);
        Assert.Equal(created, observed);
        Assert.Equal(created, harness.Service.Get(agent));

        var folded = GoalEvents.Fold(agent.Session.SnapshotEvents());
        Assert.Equal(created.Id, folded.Goal!.Id);
        Assert.Equal(1, folded.Goal.Revision);
    }
}
