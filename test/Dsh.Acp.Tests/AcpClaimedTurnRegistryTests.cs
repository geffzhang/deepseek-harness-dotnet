namespace Dsh.Acp.Tests;

using Dsh.Session;

/// <summary>
/// claim→turn 归属表（上游 <c>AcpSession.onInboxClaimed</c> 的 turn 关联一半）。
/// </summary>
public sealed class AcpClaimedTurnRegistryTests
{
    [Fact]
    public void AnEndBeforeAnyClaimIsNeverRecorded()
    {
        var registry = new AcpClaimedTurnRegistry();
        registry.Begin("s");

        Assert.False(registry.ObserveTurnEnd("s", 7, new CompletedTurnEnd()));
        Assert.Null(registry.EndReason("s"));
    }

    [Fact]
    public void TheMatchingTurnEndIsRecorded()
    {
        var registry = new AcpClaimedTurnRegistry();
        registry.Begin("s");
        Assert.True(registry.Claim("s", 7));
        Assert.True(registry.IsClaimed("s"));
        var reason = new MaxTokensTurnEnd();

        Assert.True(registry.ObserveTurnEnd("s", 7, reason));
        Assert.Same(reason, registry.EndReason("s"));
    }

    [Fact]
    public void AnEndFromAnotherTurnIsNeverRecorded()
    {
        var registry = new AcpClaimedTurnRegistry();
        registry.Begin("s");
        Assert.True(registry.Claim("s", 7));

        Assert.False(registry.ObserveTurnEnd("s", 8, new CompletedTurnEnd()));
        Assert.Null(registry.EndReason("s"));
    }

    [Fact]
    public void ANewClaimDropsThePreviousTurnsEndReason()
    {
        var registry = new AcpClaimedTurnRegistry();
        registry.Begin("s");
        registry.Claim("s", 7);
        registry.ObserveTurnEnd("s", 7, new MaxTokensTurnEnd());

        Assert.True(registry.Claim("s", 9));
        Assert.Null(registry.EndReason("s"));
        Assert.False(registry.ObserveTurnEnd("s", 7, new CompletedTurnEnd()));
        Assert.True(registry.ObserveTurnEnd("s", 9, new CompletedTurnEnd()));
    }

    [Fact]
    public void UnknownSessionsAreNeverClaimedOrSettled()
    {
        var registry = new AcpClaimedTurnRegistry();

        Assert.False(registry.Claim("unknown", 1));
        Assert.False(registry.ObserveTurnEnd("unknown", 1, new CompletedTurnEnd()));
        Assert.Null(registry.Take("unknown"));
        Assert.False(registry.IsClaimed("unknown"));
    }

    [Fact]
    public void TakeRemovesTheEntrySoALateEndCannotStrikeTheNextPrompt()
    {
        var registry = new AcpClaimedTurnRegistry();
        registry.Begin("s");
        registry.Claim("s", 7);
        var reason = new MaxTokensTurnEnd();
        registry.ObserveTurnEnd("s", 7, reason);

        Assert.Same(reason, registry.Take("s"));
        Assert.Null(registry.Take("s"));

        registry.Begin("s");
        Assert.False(registry.ObserveTurnEnd("s", 7, reason));
        Assert.Null(registry.EndReason("s"));
    }

    [Fact]
    public void EndDropsTheEntrySoALateEndCannotBeRecorded()
    {
        var registry = new AcpClaimedTurnRegistry();
        registry.Begin("s");
        registry.Claim("s", 7);
        registry.End("s");

        Assert.False(registry.ObserveTurnEnd("s", 7, new CompletedTurnEnd()));
        Assert.Null(registry.EndReason("s"));
    }
}
