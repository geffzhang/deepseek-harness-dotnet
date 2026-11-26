namespace Dsh.Goal.Service.Tests;

using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Goal.Domain;
using Dsh.Session;
using Dsh.Scope;
using Dsh.Session.Projection;

/// <summary>
/// GoalService 创建与回放的判据（上游 <c>goal.spec.ts:114-311</c>
/// <c>describe('GoalService creation and replay')</c> 逐条反推）。
/// </summary>
/// <remarks>
/// <b>要真 harness。</b> 这里的判据都经过"写日志 → 投影驱动 → 读状态"整条链，
/// 所以夹具必须是真 <see cref="AgentRegistry"/> ＋ 真 <see cref="SessionProjectionRegistry"/>
/// ＋ <see cref="SessionStore"/> 创建的会话（分离会话没有发布接缝，§638）。
/// 依赖 resume/fork 的那几条留到 mutations 片。
/// </remarks>
public sealed class GoalServiceCreationTests
{
    [Fact]
    public async Task DoesNotActivateWithoutTheProjectionRegistry()
    {
        var ctx = new Context();
        await ctx.Plugin(AgentRegistry.Plugin).AwaitAsync();
        await ctx.Plugin(GoalService.Plugin).AwaitAsync();

        // ⚠️ 这是**只负向**的判据（与上游一致）：它只断言服务不在场。缺服务与构造函数里别处
        // 失败在"服务缺席"这个观察面上合成一格，而 fiber 会把构造异常连同 Provide 一起回滚、
        // 且不写日志 ⇒ "为什么不活"在本仓不可观察。正对照放在变异里：把 `?? throw` 换成
        // "现造一个注册表"，服务就会真的起来 ⇒ 本断言红（`mut_goal_service.py` 的 M1）。
        Assert.Null(ctx.Get<GoalService>(GoalService.ServiceName, strict: false));
    }

    [Fact]
    public async Task AppliesTheConfiguredDefaultAndWritesOneDurableGoalChange()
    {
        var (harness, agent) = await GoalHarness.StartAsync(17);
        harness.Service.UseClock(static () => 1_700_000_000_000);
        var seen = new List<string>();
        harness.Ctx.On(GoalService.ChangedEvent, args =>
        {
            seen.Add(((GoalChanged)args[0]!).Operation);
            return null;
        });

        var goal = harness.Service.Create(agent, new CreateGoalRequest("  finish the feature  "));

        Assert.Equal("finish the feature", goal.Objective);
        Assert.Equal(GoalPhase.Active, goal.Phase);
        Assert.Equal(1, goal.Revision);
        Assert.Equal(17, goal.MaxGoalRounds);
        Assert.Equal(0, goal.RoundsStarted);
        Assert.Equal(1_700_000_000_000, goal.CreatedAt);
        Assert.Equal(1_700_000_000_000, goal.UpdatedAt);
        Assert.Equal(GoalActivation.Armed, goal.Activation);
        Assert.StartsWith("goal-", goal.Id.Value, StringComparison.Ordinal);

        Assert.Equal(["create"], seen);

        var events = agent.Session.SnapshotEvents();
        Assert.Equal([GoalEvents.GoalChangeType], events.Select(static e => e.Type));
        var change = GoalChanges.Decode(((UnknownSessionEvent)events[0]).Data);
        Assert.NotNull(change);
        var snapshot = Assert.IsType<GoalChange.Snapshot>(change);
        Assert.Equal("create", snapshot.Value.Operation);
        Assert.Equal(goal.Id, snapshot.Value.Goal.Id);

        var folded = GoalEvents.Fold(events);
        Assert.Equal(goal.Id, folded.Goal!.Id);
        Assert.Equal(0, folded.RoundsStarted);
    }

    [Fact]
    public async Task Uses256RoundsByDefaultAndValidatesCreateInputInsideCreate()
    {
        var (harness, agent) = await GoalHarness.StartAsync();

        var blank = Assert.Throws<GoalError>(() => harness.Service.Create(agent, new CreateGoalRequest("   ")));
        Assert.Equal(GoalErrorCodes.InvalidObjective, blank.Code);

        var zero = Assert.Throws<GoalError>(() => harness.Service.Create(agent, new CreateGoalRequest("x", 0)));
        Assert.Equal(GoalErrorCodes.InvalidMaxRounds, zero.Code);

        var fractional = Assert.Throws<GoalError>(() => harness.Service.Create(agent, new CreateGoalRequest("x", 1.5)));
        Assert.Equal(GoalErrorCodes.InvalidMaxRounds, fractional.Code);
        Assert.IsAssignableFrom<HarnessError>(fractional);

        var huge = Assert.Throws<GoalError>(
            () => harness.Service.Create(agent, new CreateGoalRequest("x", 9007199254740992d)));
        Assert.Equal(GoalErrorCodes.InvalidMaxRounds, huge.Code);

        Assert.Equal(256, harness.Service.Create(agent, new CreateGoalRequest("x")).MaxGoalRounds);
    }

    [Fact]
    public async Task RejectsInvalidDirectConfiguration()
    {
        var ctx = new Context();
        await ctx.Plugin(AgentRegistry.Plugin).AwaitAsync();
        await ctx.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();

        var config = new Dictionary<string, object?>(StringComparer.Ordinal) { ["defaultMaxGoalRounds"] = -1d };
        var error = await Assert.ThrowsAnyAsync<GoalError>(() =>
            ctx.Plugin(GoalService.Plugin, config).AwaitAsync());
        Assert.Equal(GoalErrorCodes.InvalidMaxRounds, error.Code);
    }

    [Fact]
    public async Task ReadsTheWholeCurrentGoalAndDisarmsWithoutARevision()
    {
        var (harness, agent) = await GoalHarness.StartAsync();
        var goal = harness.Service.Create(agent, new CreateGoalRequest("survive reload"));
        var before = agent.Session.SnapshotEvents().Count;

        var current = harness.Service.Get(agent);
        Assert.NotNull(current);
        Assert.Equal(goal.Id, current.Id);
        Assert.Equal(GoalActivation.Armed, current.Activation);

        var disarmed = harness.Service.Disarm(agent);
        Assert.NotNull(disarmed);
        Assert.Equal(goal.Revision, disarmed.Revision);
        Assert.Equal(GoalPhase.Active, disarmed.Phase);
        Assert.Equal(GoalActivation.Disarmed, disarmed.Activation);

        // 撤资格不写持久修订。
        Assert.Equal(before, agent.Session.SnapshotEvents().Count);
    }

    [Fact]
    public async Task DisarmsLiveActivationOnTheSessionStartEdge()
    {
        var (harness, agent) = await GoalHarness.StartAsync();
        var goal = harness.Service.Create(agent, new CreateGoalRequest("stay stopped"));
        Assert.Equal(GoalActivation.Armed, goal.Activation);

        await harness.Ctx
            .Filtered(ScopedCarrier.Target(agent, agent).Admits)
            .SerialAsync(
                AgentEventNames.Created,
                new AgentCreatedPayload
                {
                    Agent = agent,
                    Source = SessionStartSource.Resume,
                    Signal = CancellationToken.None,
                });

        var current = harness.Service.Get(agent);
        Assert.NotNull(current);
        Assert.Equal(GoalActivation.Disarmed, current.Activation);
        Assert.Equal(goal.Revision, current.Revision);
    }

    [Fact]
    public async Task RequiresTheExactLiveRegistryInstance()
    {
        var (harness, agent) = await GoalHarness.StartAsync();

        // 同 id、不同对象：活身份检查必须拒它，哪怕 id 一样。
        var impostor = new GoalTestAgent(agent.Id, Session.Create(agent.Id), harness.Ctx);

        var getError = Assert.Throws<GoalError>(() => harness.Service.Get(impostor));
        Assert.Equal(GoalErrorCodes.AgentNotLive, getError.Code);

        var createError = Assert.Throws<GoalError>(() => harness.Service.Create(impostor, new CreateGoalRequest("no")));
        Assert.Equal(GoalErrorCodes.AgentNotLive, createError.Code);
    }

    [Fact]
    public async Task EmitsOneActivationEdgeWhenTheGoalIsCreated()
    {
        var (harness, agent) = await GoalHarness.StartAsync();
        var edges = new List<GoalActivationChanged>();
        harness.Ctx.On(GoalService.ActivationChangedEvent, args =>
        {
            edges.Add((GoalActivationChanged)args[0]!);
            return null;
        });

        var goal = harness.Service.Create(agent, new CreateGoalRequest("arm on create"));

        var edge = Assert.Single(edges);
        Assert.Equal(agent.Id, edge.SessionId);
        Assert.NotNull(edge.Goal);
        Assert.Equal(goal.Id, edge.Goal.Id);
        Assert.Equal(1, edge.Goal.Revision);
        Assert.Equal(GoalActivation.Armed, edge.Goal.Activation);
    }

    [Fact]
    public async Task SuppressesAnActivationEdgeThatDoesNotChangeTheValue()
    {
        var (harness, agent) = await GoalHarness.StartAsync();
        harness.Service.Create(agent, new CreateGoalRequest("arm once"));

        var edges = new List<GoalActivationChanged>();
        harness.Ctx.On(GoalService.ActivationChangedEvent, args =>
        {
            edges.Add((GoalActivationChanged)args[0]!);
            return null;
        });

        // 两次 disarm：第一次 armed→disarmed 变，第二次 disarmed→disarmed 不变 ⇒ 只有一条边沿。
        harness.Service.Disarm(agent);
        harness.Service.Disarm(agent);

        var edge = Assert.Single(edges);
        Assert.Equal(GoalActivation.Disarmed, edge.Goal!.Activation);
    }
}
