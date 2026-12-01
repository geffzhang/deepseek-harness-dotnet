namespace Dsh.Acp.Tests;

/// <summary>
/// <c>session/cancel</c> 的分派规则（上游 <c>turns.spec.ts:386/525</c>）。
/// </summary>
public sealed class AcpCancelPolicyTests
{
    [Fact]
    public void T164CancellationWithoutAPromptStopsAutonomousWork()
    {
        var decision = AcpCancelPolicy.Decide(
            hasInflight: false, messageQueued: false, admissionAborted: false, agentIdle: false);

        Assert.Equal(
            new AcpCancelDecision(
                CancelAgent: true, CancelStartedIdle: false, WaitForIdle: false, SettleImmediately: false),
            decision);
    }

    [Fact]
    public void T165CancellationDuringAdmissionDoesNotTouchUnrelatedAgentWork()
    {
        var decision = AcpCancelPolicy.Decide(
            hasInflight: true, messageQueued: false, admissionAborted: false, agentIdle: false);

        Assert.False(decision.CancelAgent);
        Assert.True(decision.SettleImmediately);
        Assert.False(decision.WaitForIdle);
    }

    [Fact]
    public void T166AQueuedPromptIsCancelledAndOnlyTheFirstCancelWaitsForIdle()
    {
        var first = AcpCancelPolicy.Decide(
            hasInflight: true, messageQueued: true, admissionAborted: false, agentIdle: true);
        var second = AcpCancelPolicy.Decide(
            hasInflight: true, messageQueued: true, admissionAborted: true, agentIdle: false);

        Assert.True(first.CancelAgent);
        Assert.True(first.WaitForIdle);
        Assert.True(first.CancelStartedIdle);
        Assert.False(first.SettleImmediately);

        Assert.True(second.CancelAgent);
        Assert.False(second.WaitForIdle);
        Assert.False(second.CancelStartedIdle);
    }

    [Fact]
    public void T167AnAlreadyAbortedAdmissionIsNotTreatedAsTheFirstCancel()
    {
        var decision = AcpCancelPolicy.Decide(
            hasInflight: true, messageQueued: false, admissionAborted: true, agentIdle: true);

        Assert.False(decision.CancelStartedIdle);
        Assert.False(decision.CancelAgent);
        Assert.True(decision.SettleImmediately);
    }
}
