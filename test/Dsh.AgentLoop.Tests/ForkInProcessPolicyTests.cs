namespace Dsh.AgentLoop.Tests;

using Dsh.Session;

public sealed class ForkInProcessPolicyTests
{
    private static TurnStartEvent Start(long turn, long seq) =>
        new(turn) { Seq = new SessionSeq(seq), Time = seq };

    private static TurnEndEvent End(long turn, long seq) =>
        new(turn, new CompletedTurnEnd()) { Seq = new SessionSeq(seq), Time = seq };

    [Fact]
    public void T481ForkProviderDefaultsToForkName()
    {
        Assert.Equal("fork", ForkInProcessPolicy.DefaultProviderName);
        Assert.Equal("fork", ForkInProcessPolicy.ResolveProviderName(null));
        Assert.Equal("custom", ForkInProcessPolicy.ResolveProviderName("custom"));
    }

    [Fact]
    public void T482ForkAdvertisesEveryStartCapability()
    {
        var capabilities = ForkInProcessPolicy.Capabilities;

        Assert.True(capabilities.SupportsAgentOptions);
        Assert.True(capabilities.SupportsOutputSchema);
        Assert.True(capabilities.SupportsDepthLimit);
        Assert.False(capabilities.SupportsAgentPreset);
        Assert.True(ForkInProcessPolicy.InheritsParentContext);
    }

    [Fact]
    public void T483CompletedTurnPrefixStopsAtLastTurnEnd()
    {
        var events = new SessionEvent[]
        {
            Start(1, 0), End(1, 1), Start(2, 2), End(2, 3), Start(3, 4),
        };

        var seed = ForkInProcessPolicy.CompletedTurnPrefix(events);

        Assert.Equal(4, seed.Count);
        Assert.Same(events[3], seed[^1]);
        Assert.DoesNotContain(events[4], seed);
    }

    [Fact]
    public void T484FreshParentHasNoSeed()
    {
        Assert.Empty(ForkInProcessPolicy.CompletedTurnPrefix([]));
        Assert.Empty(ForkInProcessPolicy.CompletedTurnPrefix([Start(1, 0)]));
    }
}
