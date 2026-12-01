namespace Dsh.Acp.Tests;

/// <summary>
/// agent 错误归因（上游 <c>session.ts:413-423</c>、<c>turns.spec.ts:182</c>）。
/// </summary>
public sealed class AcpAgentErrorStateTests
{
    [Fact]
    public void T176AnErrorWithoutAClaimedPromptIsIgnored()
    {
        var state = new AcpAgentErrorState();

        Assert.False(state.ObserveAgentError(false, messageQueued: false, "unrelated"));
        Assert.False(state.ObserveAgentError(true, messageQueued: false, "during admission"));
        Assert.Null(state.Error);
    }

    [Fact]
    public void T177AClaimedPromptTakesTheLiveAgentError()
    {
        var state = new AcpAgentErrorState();

        Assert.True(state.ObserveAgentError(true, messageQueued: true, "provider boom"));
        Assert.Equal("provider boom", state.Error);
    }

    [Fact]
    public void T178AMatchingTurnEndSupersedesTheLiveError()
    {
        var state = new AcpAgentErrorState();
        state.ObserveAgentError(true, messageQueued: true, "plugin pre-step failed");

        Assert.True(state.ObserveTurnEnd(7, 7));
        Assert.Null(state.Error);
    }

    [Fact]
    public void T179ALateEndFromAnotherTurnCannotEraseTheError()
    {
        var state = new AcpAgentErrorState();
        state.ObserveAgentError(true, messageQueued: true, "turn start unavailable");

        Assert.False(state.ObserveTurnEnd(6, 7));
        Assert.Equal("turn start unavailable", state.Error);
    }
}
