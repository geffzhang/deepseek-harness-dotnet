namespace Dsh.AgentLoop;

using Dsh.Ai;
using Dsh.Session;

/// <summary>Projects an activation-owned session suffix into its terminal result.</summary>
public static class SubagentRunResult
{
    /// <summary>Captures the final assistant output and durable stop reason from an activation suffix.</summary>
    public static SubagentResult Capture(IReadOnlyList<SessionEvent> events) =>
        Capture(events, hasUnrepresentedFailure: false);

    internal static SubagentResult Capture(
        IReadOnlyList<SessionEvent> events,
        bool hasUnrepresentedFailure)
    {
        ArgumentNullException.ThrowIfNull(events);

        var consumed = ConsumedWorkFold.Fold(events);
        var stopReason = hasUnrepresentedFailure
            ? SubagentStopReason.Error
            : consumed.End?.Reason switch
            {
                MaxTokensTurnEnd => SubagentStopReason.MaxTokens,
                AbortedTurnEnd or InterruptedTurnEnd => SubagentStopReason.Aborted,
                ErrorTurnEnd => SubagentStopReason.Error,
                BlockedTurnEnd => SubagentStopReason.Refusal,
                CompletedTurnEnd or null => consumed.DroppedUnrun
                    ? SubagentStopReason.Aborted
                    : SubagentStopReason.Completed,
                _ => SubagentStopReason.Error,
            };

        return new SubagentResult(
            SubagentAssistantOutput.Final(events) ?? Array.Empty<ContentBlock>(),
            stopReason);
    }
}
