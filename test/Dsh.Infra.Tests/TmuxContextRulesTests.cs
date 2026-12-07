namespace Dsh.Infra.Tests;

public sealed class TmuxContextRulesTests
{
    private const string Reading =
        "dev\\t1\\tmain\\t0\\t%42\\t1\\t1\\tlayout-view\nignored trailing line";

    [Fact]
    public void T533ReadingNeedsEightFieldsAndANonEmptyPaneId()
    {
        var location = TmuxContextRules.ParseReading(Reading);
        Assert.NotNull(location);
        Assert.Equal("dev", location.SessionName);
        Assert.Equal("%42", location.PaneId);

        Assert.Null(TmuxContextRules.ParseReading("dev\\t1\\tmain\\t0\\t%42\\t1\\t1"));
        Assert.Null(TmuxContextRules.ParseReading("dev\\t1\\tmain\\t0\\t\\t1\\t1\\tlayout"));
    }

    [Fact]
    public void T534StableStateExcludesTurnButFullReadingIncludesIt()
    {
        var location = TmuxContextRules.ParseReading(Reading)!;
        var state = TmuxContextRules.RenderState(location);

        Assert.Equal(
            "session dev, window 1 \"main\", pane 0 %42\nwindow active=1, pane active=1, layout layout-view",
            state);
        Assert.Equal($"tmux location (turn 3):\n{state}", TmuxContextRules.RenderReading(location, 3));
    }

    [Fact]
    public void T535RefreshIntervalAndSchedulingGateAreStable()
    {
        TmuxContextRules.ValidateRefreshInterval(null);
        TmuxContextRules.ValidateRefreshInterval(0);
        TmuxContextRules.ValidateRefreshInterval(250);
        Assert.Throws<ArgumentOutOfRangeException>(() => TmuxContextRules.ValidateRefreshInterval(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => TmuxContextRules.ValidateRefreshInterval(9_007_199_254_740_808));

        var previous = new TmuxContextState("state", 1000);
        Assert.True(TmuxContextRules.ShouldQuery(null, previous, 1100));
        Assert.True(TmuxContextRules.ShouldQuery(0, previous, 1100));
        Assert.False(TmuxContextRules.ShouldQuery(200, previous, 1100));
        Assert.True(TmuxContextRules.ShouldQuery(200, previous, 1200));
        Assert.True(TmuxContextRules.ShouldQuery(200, previous, 900));
    }

    [Fact]
    public void T536ProjectionOnlyReadsPluginTextAfterTheFirstNewline()
    {
        var prior = new TmuxContextState("old", 1);
        Assert.Same(prior, TmuxContextRules.Apply(prior, "user/message", "other", "x\nstate", 2));
        Assert.Same(prior, TmuxContextRules.Apply(prior, "turn/start", TmuxContextRules.SourceKind, "x\nstate", 2));

        Assert.Equal(new TmuxContextState("", 5),
            TmuxContextRules.Apply(prior, "user/message", TmuxContextRules.SourceKind, "tmux location (turn 1):", 5));
        Assert.Equal(new TmuxContextState("state\nmore", 6),
            TmuxContextRules.Apply(prior, "user/message", TmuxContextRules.SourceKind, "preamble\nstate\nmore", 6));
    }
}
