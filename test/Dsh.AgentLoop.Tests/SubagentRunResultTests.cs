namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Session;

public sealed class SubagentRunResultTests
{
    [Fact]
    public void T2570CaptureUsesOnlyTheActivationSuffixAndMapsItsTerminalReason()
    {
        var allEvents = new SessionEvent[]
        {
            new StepStartEvent(1, 1),
            AssistantEvent(1, "prior output"),
            new TurnEndEvent(1, new CompletedTurnEnd()),
            new StepStartEvent(2, 1),
            AssistantEvent(2, "activation output"),
            new TurnEndEvent(2, new ErrorTurnEnd(new LlmFailure("failed", "UNKNOWN"))),
        };
        var activationSuffix = allEvents.Skip(3).ToArray();

        var result = SubagentRunResult.Capture(activationSuffix);

        Assert.Equal([new TextBlock("activation output")], result.Output);
        Assert.Equal(SubagentStopReason.Error, result.StopReason);
    }

    [Fact]
    public void T2571EmptyOutputAndDroppedUnrunWorkAreNotReportedAsCompleted()
    {
        var message = Messages.CreateUserMessage(
            [new TextBlock("accepted but never run")],
            UserMessageSource.Instance);
        SessionEvent[] activationSuffix =
        [
            new StepStartEvent(1, 1),
            new TurnEndEvent(1, new CompletedTurnEnd()),
            new AgentInboxSplicedEvent(InboxTarget.NextTurn, 0, [message]),
            new AgentInboxSplicedEvent(InboxTarget.NextTurn, 0, [])
            {
                RemovedCount = 1,
                Canceled = true,
            },
        ];

        var result = SubagentRunResult.Capture(activationSuffix);

        Assert.Empty(result.Output);
        Assert.Equal(SubagentStopReason.Aborted, result.StopReason);
    }

    private static AssistantMessageEvent AssistantEvent(long turn, string text) =>
        new(
            turn,
            1,
            Messages.CreateAssistantMessage([new TextBlock(text)], "test", "model"),
            [])
        {
            SurfaceOp = SurfaceOp.Append,
        };
}
