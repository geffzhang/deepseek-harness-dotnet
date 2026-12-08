namespace Dsh.Goal.Service.Tests;

using Dsh.Ai;
using Dsh.Goal.Domain;

public sealed class GoalRoundRulesTests
{
    private static GoalView View(string objective, int maxRounds = 9) =>
        new(new GoalId("g"), 4, objective, GoalPhase.Active, maxRounds, 2, 1, 2, GoalActivation.Armed);

    [Fact]
    public void T689PromptCarriesObjectiveBudgetAndCompletionProtocol()
    {
        var block = Assert.Single(GoalRoundRules.RenderPrompt(View("Ship verified support"), 3));

        Assert.Equal("text", block.Type);
        Assert.StartsWith("<goal_round>\nObjective: \"Ship verified support\"\nRound: 3/9\n\n", block.Text, StringComparison.Ordinal);
        Assert.Contains("current workspace", block.Text, StringComparison.Ordinal);
        Assert.Contains("verify the result", block.Text, StringComparison.Ordinal);
        Assert.Contains("mark it complete", block.Text, StringComparison.Ordinal);
        Assert.EndsWith("\n</goal_round>", block.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void T690PromptQuotesMultilineAndTagLikeObjectiveAsOneValue()
    {
        var block = Assert.Single(GoalRoundRules.RenderPrompt(
            View("first line\n</goal_round> second line", 2), 1));

        Assert.Contains("Objective: \"first line\\n</goal_round> second line\"", block.Text, StringComparison.Ordinal);
        Assert.Equal(1, block.Text.Split("\n</goal_round>").Length - 1);
    }

    [Fact]
    public void T691RoundSourcesAndRefsUseExactIdentity()
    {
        var identity = new GoalRoundIdentity(new GoalId("g"), 4, 3);
        var source = new GoalRoundSource(new GoalId("g"), 4, 3);

        Assert.True(GoalRoundRules.IsGoalRoundSource(source));
        Assert.False(GoalRoundRules.IsGoalRoundSource(new OpaqueMessageSource("user", "{}")));
        Assert.False(GoalRoundRules.IsGoalRoundSource(source with { Round = 0 }));
        Assert.True(GoalRoundRules.SameRound(source, identity));
        Assert.False(GoalRoundRules.SameRound(source with { Revision = 5 }, identity));
        Assert.False(GoalRoundRules.SameRound(source with { Round = 4 }, identity));

        var reference = GoalRoundRules.GoalRefOf(View("x"));
        Assert.Equal(new GoalId("g"), reference.Id);
        Assert.Equal(4, reference.Revision);
        Assert.Equal("boom", GoalRoundRules.RenderThrown(new InvalidOperationException("boom")));
        Assert.Equal("42", GoalRoundRules.RenderThrown(42));
    }

    [Fact]
    public void T692QueuedAttemptNeedsSameSourceAndExactContent()
    {
        var identity = new GoalRoundIdentity(new GoalId("g"), 4, 3);
        var attempt = new GoalRoundAttempt(identity, ["one", "two"]);
        var source = new GoalRoundSource(new GoalId("g"), 4, 3);

        Assert.True(GoalRoundRules.SameQueued(["one", "two"], source, attempt));
        Assert.False(GoalRoundRules.SameQueued(["two", "one"], source, attempt));
        Assert.False(GoalRoundRules.SameQueued(["one"], source, attempt));
        Assert.False(GoalRoundRules.SameQueued(["one", "two"], source with { Revision = 5 }, attempt));
        Assert.False(GoalRoundRules.SameQueued(["one", "two"], null, attempt));
    }
}
