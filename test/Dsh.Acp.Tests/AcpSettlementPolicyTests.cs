namespace Dsh.Acp.Tests;

using Dsh.Ai;
using Dsh.Session;

/// <summary>
/// prompt 结算优先级（上游 <c>session.ts:537-551</c>、<c>turns.spec.ts:74/174/182/513</c>）。
/// </summary>
public sealed class AcpSettlementPolicyTests
{
    [Fact]
    public void T172ExplicitCancellationWinsOverEveryLateFailure()
    {
        var outcome = AcpSettlementPolicy.Decide(
            cancellationRequested: true,
            outputError: "late output",
            agentError: "late agent",
            endReason: new ErrorTurnEnd(new LlmFailure("late end", "E")));

        Assert.Equal(AcpStopReason.Cancelled, outcome.StopReason);
        Assert.False(outcome.IsRejected);
    }

    [Fact]
    public void T173OutputFailureWinsOverAgentErrorAndEndReason()
    {
        var outcome = AcpSettlementPolicy.Decide(
            cancellationRequested: false,
            outputError: "missing attachment",
            agentError: "provider boom",
            endReason: new CompletedTurnEnd());

        Assert.True(outcome.IsRejected);
        Assert.Equal("assistant output delivery failed: missing attachment", outcome.RejectionMessage);
    }

    [Fact]
    public void T174AgentErrorWinsOverTheEndReason()
    {
        var outcome = AcpSettlementPolicy.Decide(
            cancellationRequested: false,
            outputError: null,
            agentError: "turn exploded",
            endReason: new CompletedTurnEnd());

        Assert.Equal("turn failed: turn exploded", outcome.RejectionMessage);
    }

    [Fact]
    public void T175MissingEndIsCancelledAndEachEndKindKeepsItsMapping()
    {
        var missing = AcpSettlementPolicy.Decide(false, null, null, null);
        var failed = AcpSettlementPolicy.Decide(
            false, null, null, new ErrorTurnEnd(new LlmFailure("terminal boom", "E")));
        var ordinary = AcpSettlementPolicy.Decide(false, null, null, new CompletedTurnEnd());
        var maxTokens = AcpSettlementPolicy.Decide(false, null, null, new MaxTokensTurnEnd());

        Assert.Equal(AcpStopReason.Cancelled, missing.StopReason);
        Assert.Equal("turn failed: terminal boom", failed.RejectionMessage);
        Assert.Equal(AcpStopReason.EndTurn, ordinary.StopReason);
        Assert.Equal(AcpStopReason.MaxTokens, maxTokens.StopReason);
    }
}
