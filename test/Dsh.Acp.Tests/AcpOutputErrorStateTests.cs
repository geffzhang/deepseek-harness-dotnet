namespace Dsh.Acp.Tests;

/// <summary>
/// assistant 输出失败归属（上游 <c>session.ts:355-367</c>、<c>turns.spec.ts:174/883</c>）。
/// </summary>
public sealed class AcpOutputErrorStateTests
{
    [Fact]
    public void T180AFailureWithoutAClaimedTurnIsIgnored()
    {
        var state = new AcpOutputErrorState();

        Assert.False(state.ObserveFailure(false, 7, 7, "no prompt"));
        Assert.False(state.ObserveFailure(true, null, 7, "not claimed"));
        Assert.Null(state.Error);
    }

    [Fact]
    public void T181AFailureFromAnotherTurnDoesNotReachThePrompt()
    {
        var state = new AcpOutputErrorState();

        Assert.False(state.ObserveFailure(true, 7, 6, "old turn"));
        Assert.Null(state.Error);
    }

    [Fact]
    public void T182AMatchingTurnFailureIsAttributedToThePrompt()
    {
        var state = new AcpOutputErrorState();

        Assert.True(state.ObserveFailure(true, 7, 7, "missing attachment"));
        Assert.Equal("missing attachment", state.Error);
    }

    [Fact]
    public void T183TheFirstFailureIsKept()
    {
        var state = new AcpOutputErrorState();

        Assert.True(state.ObserveFailure(true, 7, 7, "first"));
        Assert.True(state.ObserveFailure(true, 7, 7, "second"));
        Assert.Equal("first", state.Error);
    }
}
