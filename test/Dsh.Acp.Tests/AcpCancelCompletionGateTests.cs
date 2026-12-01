namespace Dsh.Acp.Tests;

/// <summary>
/// 取消完成门（上游 <c>session.ts:425-435</c>）。
/// </summary>
public sealed class AcpCancelCompletionGateTests
{
    [Fact]
    public void T184NoInFlightOrUnqueuedMessageDoesNotCompleteCancellation()
    {
        Assert.False(AcpCancelCompletionGate.ShouldComplete(false, true, true, true, true));
        Assert.False(AcpCancelCompletionGate.ShouldComplete(true, false, true, true, true));
    }

    [Fact]
    public void T185CancellationBeforeAdmissionAbortDoesNotComplete()
    {
        Assert.False(AcpCancelCompletionGate.ShouldComplete(true, true, false, true, true));
    }

    [Fact]
    public void T186ARealIdleTransitionCompletesTheCancellation()
    {
        Assert.True(AcpCancelCompletionGate.ShouldComplete(true, true, true, true, false));
    }

    [Fact]
    public void T187OnlyAnIdleStartedCancelCompletesWhileStillRunning()
    {
        Assert.False(AcpCancelCompletionGate.ShouldComplete(true, true, true, false, false));
        Assert.True(AcpCancelCompletionGate.ShouldComplete(true, true, true, false, true));
    }
}
