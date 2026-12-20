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

    /// <summary>
    /// §1102：上游 <c>turn/start</c> 在重试时换掉 <c>inflight.turn</c> 并清掉旧终局
    /// （<c>turns.spec.ts:553</c>），后续只有新回合的 end 能结算本条 prompt。
    /// </summary>
    [Fact]
    public void ARetryTurnStartAdoptsTheTurnAndClearsTheOldEndReason()
    {
        var registry = new AcpClaimedTurnRegistry();
        registry.Begin("s");
        registry.Claim("s", 7);
        registry.ObserveTurnEnd("s", 7, new MaxTokensTurnEnd());

        Assert.True(registry.ObserveTurnStart("s", 9));
        Assert.Equal(9, registry.Turn("s"));
        Assert.Null(registry.EndReason("s"));
        Assert.False(registry.ObserveTurnEnd("s", 7, new CompletedTurnEnd()));
        var recovered = new CompletedTurnEnd();
        Assert.True(registry.ObserveTurnEnd("s", 9, recovered));
        Assert.Same(recovered, registry.Take("s"));
    }

    /// <summary>
    /// §1102：上游 <c>this.inflight?.turn !== undefined</c> 门——claim 之前没有可换的回合。
    /// </summary>
    [Fact]
    public void ATurnStartBeforeClaimIsNotAdopted()
    {
        var registry = new AcpClaimedTurnRegistry();
        registry.Begin("s");

        Assert.False(registry.ObserveTurnStart("s", 4));
        Assert.Null(registry.Turn("s"));
        Assert.Null(registry.EndReason("s"));
    }

    /// <summary>
    /// §1102：结算摘表之后的 <c>turn/start</c> 不能给下一条 prompt 预占回合。
    /// </summary>
    [Fact]
    public void ATurnStartAfterTakeCannotClaimTheNextPrompt()
    {
        var registry = new AcpClaimedTurnRegistry();
        registry.Begin("s");
        registry.Claim("s", 7);
        _ = registry.Take("s");

        Assert.False(registry.ObserveTurnStart("s", 8));
        Assert.Null(registry.Turn("s"));

        registry.Begin("s");
        Assert.False(registry.ObserveTurnStart("s", 8));
        Assert.Null(registry.Turn("s"));
    }
}
