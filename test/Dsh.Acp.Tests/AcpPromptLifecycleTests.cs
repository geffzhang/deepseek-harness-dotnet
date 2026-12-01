namespace Dsh.Acp.Tests;

using Dsh.Session;

/// <summary>
/// 状态机零件的组合语义（上游 <c>turns.spec.ts:317/513/553</c>）。
/// </summary>
public sealed class AcpPromptLifecycleTests
{
    [Fact]
    public void T192ACancelOutranksEveryLateFailure()
    {
        var lifecycle = new AcpPromptLifecycle();
        lifecycle.Enter();
        lifecycle.MarkQueued();
        lifecycle.Turns.OnInboxClaimed(1);

        lifecycle.Cancel(agentIdle: false);
        lifecycle.ObserveOutputError(1, "late output");
        lifecycle.ObserveAgentError("late agent");
        lifecycle.ObserveTurnEnd(1, new CompletedTurnEnd());

        var outcome = lifecycle.Settle();
        Assert.Equal(AcpStopReason.Cancelled, outcome.StopReason);
        Assert.False(outcome.IsRejected);
    }

    [Fact]
    public void T193ALateEndCannotStealTheNextTurnsSettlement()
    {
        var lifecycle = new AcpPromptLifecycle();
        lifecycle.Enter();
        lifecycle.MarkQueued();
        lifecycle.Turns.OnInboxClaimed(2);

        Assert.False(lifecycle.ObserveTurnEnd(1, new CompletedTurnEnd()));
        Assert.True(lifecycle.ObserveTurnEnd(2, new MaxTokensTurnEnd()));

        Assert.Equal(AcpStopReason.MaxTokens, lifecycle.Settle().StopReason);
    }

    [Fact]
    public void T194SettlementReleasesTheSlotExactlyOnce()
    {
        var lifecycle = new AcpPromptLifecycle();
        lifecycle.Enter();
        lifecycle.MarkQueued();
        lifecycle.Turns.OnInboxClaimed(1);
        lifecycle.ObserveTurnEnd(1, new CompletedTurnEnd());
        var first = lifecycle.Settle();
        Assert.Same(first, lifecycle.Settle());

        lifecycle.Enter();
        lifecycle.MarkQueued();
        lifecycle.Turns.OnInboxClaimed(2);
        lifecycle.ObserveTurnEnd(2, new CompletedTurnEnd());

        Assert.Throws<AcpRequestException>(() => lifecycle.Enter());
        Assert.Equal(AcpStopReason.EndTurn, lifecycle.Settle().StopReason);
    }

    [Fact]
    public void T195CancellationNeedsARealIdleOrAnIdleStart()
    {
        var lifecycle = new AcpPromptLifecycle();
        lifecycle.Enter();
        lifecycle.MarkQueued();
        lifecycle.Cancel(agentIdle: false);

        Assert.False(lifecycle.ObserveAgentStatus(false));
        Assert.True(lifecycle.ObserveAgentStatus(true));
    }
}
