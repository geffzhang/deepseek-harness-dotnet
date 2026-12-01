namespace Dsh.Acp.Tests;

using Dsh.Session;

/// <summary>
/// 回合归属门（上游 <c>turns.spec.ts:553/573</c>）。
/// </summary>
public sealed class AcpTurnCorrelationTests
{
    [Fact]
    public void T168ALateEndFromTheCancelledTurnCannotSettleTheNextPrompt()
    {
        var correlation = new AcpTurnCorrelation();
        correlation.OnInboxClaimed(2);
        var expected = new CompletedTurnEnd();

        var accepted = correlation.OnTurnEnd(1, expected);

        Assert.False(accepted);
        Assert.Null(correlation.EndReason);
        Assert.Equal(2, correlation.Turn);
    }

    [Fact]
    public void T169TheMatchingEndRecordsTheReasonAndOnlyThatTurn()
    {
        var correlation = new AcpTurnCorrelation();
        correlation.OnInboxClaimed(7);
        var reason = new CompletedTurnEnd();

        Assert.True(correlation.OnTurnEnd(7, reason));
        Assert.Same(reason, correlation.EndReason);
        Assert.False(correlation.OnTurnEnd(8, reason));
        Assert.Same(reason, correlation.EndReason);
    }

    [Fact]
    public void T170ARetryTurnStartAdoptsTheTurnAndClearsTheOldEndReason()
    {
        var correlation = new AcpTurnCorrelation();
        correlation.OnInboxClaimed(7);
        correlation.OnTurnEnd(7, new CompletedTurnEnd());

        Assert.True(correlation.OnTurnStart(9));

        Assert.Equal(9, correlation.Turn);
        Assert.Null(correlation.EndReason);
    }

    [Fact]
    public void T171ATurnStartBeforeClaimIsNotAdopted()
    {
        var correlation = new AcpTurnCorrelation();

        Assert.False(correlation.OnTurnStart(4));

        Assert.Null(correlation.Turn);
        Assert.Null(correlation.EndReason);
    }
}
