namespace Dsh.Goal.Service.Tests;

using Dsh.AgentLoop;
using Dsh.Goal.Domain;
using Dsh.Session;
using Dsh.Session.Format;
using Dsh.Session.Json;
using Dsh.Session.Projection;

/// <summary>
/// goal 的可持久化与生命周期判据（上游 <c>goal.spec.ts</c> 的 fork／HMR 两条，
/// 以及 <c>GoalRoundSource</c> 编解码注册这一格）。
/// </summary>
/// <remarks>
/// <b>这两类判据只有接真会话才测得到。</b> fork 要 <see cref="SessionStore.Fork(Session, SessionSeq?, SessionId?, Cordis.Context?)"/>、
/// HMR 要 `fiber.DisposeAsync()`、来源编解码要真 JSONL 往返——分离会话或纯内存路径都验证不了（§647）。
/// </remarks>
public sealed class GoalLifecycleTests
{
    [Fact]
    public async Task RegistersTheGoalRoundSourceCodecIdempotently()
    {
        // 装载服务会注册一次。
        await GoalHarness.StartWithFiberAsync();
        Assert.True(MessageSourceCodecs.IsRegistered(GoalRoundSource.KindValue));
        Assert.Equal("goal", GoalRoundSource.KindValue);

        // 再装一套（新 Context）：IsRegistered 闸挡住重复注册，不抛。
        var (second, _) = await GoalHarness.StartAsync();
        Assert.NotNull(second.Service);
        Assert.True(MessageSourceCodecs.IsRegistered(GoalRoundSource.KindValue));
    }

    [Fact]
    public async Task TheGoalRoundSourceRoundTripsThroughItsRegisteredCodec()
    {
        await GoalHarness.StartWithFiberAsync();
        var original = new GoalRoundSource(new GoalId("goal-x"), 3, 7);

        Assert.True(MessageSourceCodecs.TryEncode(original, out var json));
        var row = SessionJsonText.Render(json);
        Assert.Contains("\"kind\":\"goal\"", row, StringComparison.Ordinal);

        var parsed = (SessionJsonObject)SessionJsonText.Parse(row);
        Assert.True(MessageSourceCodecs.TryDecode(GoalRoundSource.KindValue, parsed, null, out var decoded));
        var typed = Assert.IsType<GoalRoundSource>(decoded);
        Assert.Equal(original.GoalId, typed.GoalId);
        Assert.Equal(3, typed.Revision);
        Assert.Equal(7, typed.Round);
    }

    [Fact]
    public async Task InheritsTheGoalPrefixThroughForkWithChildActivationDisarmed()
    {
        var (harness, parent) = await GoalHarness.StartAsync();
        var goal = harness.Service.Create(parent, new CreateGoalRequest("inherit through fork", 5));
        harness.AppendRound(parent, new GoalRef(goal.Id, goal.Revision), 1);

        var childSession = harness.Store.Fork(parent.Session);
        var child = await harness.AddAgentOnAsync(childSession);

        var inherited = harness.Service.Get(child);
        Assert.NotNull(inherited);
        Assert.Equal(goal.Id, inherited.Id);
        Assert.Equal(goal.Objective, inherited.Objective);
        Assert.Equal(1, inherited.RoundsStarted);
        Assert.Equal(GoalActivation.Disarmed, inherited.Activation);

        Assert.Equal(parent.Session.Id, childSession.Header.ParentSession);
        Assert.True(childSession.Header.IsSeeded);
        Assert.Equal(parent.Session.Seq.Value, childSession.InheritedEventCount.Value);
    }

    [Fact]
    public async Task RemovesTheServiceAndProjectionWithTheProvidingFiber()
    {
        var (harness, agent, fiber) = await GoalHarness.StartWithFiberAsync();
        var first = harness.Service;
        var goal = harness.Service.Create(agent, new CreateGoalRequest("survive service reload"));

        await fiber.DisposeAsync();

        Assert.Null(harness.Ctx.Get<GoalService>(GoalService.ServiceName, strict: false));
        Assert.False(harness.Ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName)!
            .TryGetState(agent.Session, GoalProjectionUnit.ProjectionKey, out _));

        // 旧服务实例再读：投影已不在 ⇒ 报"未注册"而不是读到旧值。
        var missing = Assert.Throws<InvalidOperationException>(() => first.Get(agent));
        Assert.Contains("projection is not registered", missing.Message, StringComparison.Ordinal);

        // 重新装载：新实例、同一会话上的目标还在（disarmed，因为重建不自动续跑）。
        await harness.Ctx.Plugin(GoalService.Plugin, new Dictionary<string, object?>(StringComparer.Ordinal)).AwaitAsync();
        var reloaded = harness.Ctx.Get<GoalService>(GoalService.ServiceName);
        Assert.NotNull(reloaded);
        Assert.NotSame(first, reloaded);

        var current = reloaded.Get(agent);
        Assert.NotNull(current);
        Assert.Equal(goal.Id, current.Id);
        Assert.Equal(GoalActivation.Disarmed, current.Activation);
    }
}
