namespace Dsh.Infra.Tests;

public class ConnectionIndicatorRulesTests
{
    [Fact]
    public void T971ExitDelayIsTheSharedAnimationLength()
    {
        Assert.Equal(150, ConnectionIndicatorRules.ExitDelayMs);
    }

    [Fact]
    public void T972InitialRenderedStateFollowsInitialInput()
    {
        var idle = new ConnectionIndicatorState();
        Assert.Null(idle.Input);
        Assert.Null(idle.Rendered);
        Assert.False(idle.Visible);
        Assert.False(idle.Leaving);

        var outage = new ConnectionIndicatorState(ConnectionFeedbackState.Disconnected);
        Assert.Equal(ConnectionFeedbackState.Disconnected, outage.Input);
        Assert.Equal((ConnectionFeedbackState?)ConnectionFeedbackState.Disconnected, outage.Rendered);
        Assert.True(outage.Visible);
        Assert.False(outage.Leaving);
    }

    [Fact]
    public void T973ObserveNewFeedbackReplacesRenderedAndCancelsLeaving()
    {
        var state = new ConnectionIndicatorState(ConnectionFeedbackState.Disconnected);

        Assert.True(state.Observe(null));
        Assert.True(state.Leaving);
        Assert.Equal((ConnectionFeedbackState?)ConnectionFeedbackState.Disconnected, state.Rendered);

        Assert.False(state.Observe(ConnectionFeedbackState.Connecting));
        Assert.Equal(ConnectionFeedbackState.Connecting, state.Input);
        Assert.Equal((ConnectionFeedbackState?)ConnectionFeedbackState.Connecting, state.Rendered);
        Assert.False(state.Leaving);
    }

    [Fact]
    public void T974FinishExitOnlyUnmountsAfterInputCleared()
    {
        var state = new ConnectionIndicatorState(ConnectionFeedbackState.Recovered);

        Assert.False(state.FinishExit());
        Assert.True(state.Visible);

        Assert.True(state.Observe(null));
        Assert.True(state.FinishExit());
        Assert.Null(state.Rendered);
        Assert.False(state.Visible);
        Assert.False(state.Leaving);
        Assert.False(state.FinishExit());
    }

    [Fact]
    public void T975RoleSeparatesRecoveredStatusFromButtonStates()
    {
        Assert.Equal(ConnectionIndicatorRole.None, ConnectionIndicatorRules.Role(null));
        Assert.Equal(
            ConnectionIndicatorRole.Status,
            ConnectionIndicatorRules.Role(ConnectionFeedbackState.Recovered));
        Assert.Equal(
            ConnectionIndicatorRole.Button,
            ConnectionIndicatorRules.Role(ConnectionFeedbackState.Disconnected));
        Assert.Equal(
            ConnectionIndicatorRole.Button,
            ConnectionIndicatorRules.Role(ConnectionFeedbackState.Connecting));
    }

    [Fact]
    public void T976VisualVariantSeparatesSuccessFromWarning()
    {
        Assert.Equal(ConnectionIndicatorVisual.None, ConnectionIndicatorRules.Visual(null));
        Assert.Equal(
            ConnectionIndicatorVisual.Success,
            ConnectionIndicatorRules.Visual(ConnectionFeedbackState.Recovered));
        Assert.Equal(
            ConnectionIndicatorVisual.Warning,
            ConnectionIndicatorRules.Visual(ConnectionFeedbackState.Disconnected));
        Assert.Equal(
            ConnectionIndicatorVisual.Warning,
            ConnectionIndicatorRules.Visual(ConnectionFeedbackState.Connecting));
    }

    [Fact]
    public void T977IconAndDataPhaseFollowRenderedState()
    {
        Assert.Equal(ConnectionIndicatorIcon.None, ConnectionIndicatorRules.Icon(null));
        Assert.Equal(
            ConnectionIndicatorIcon.Refresh,
            ConnectionIndicatorRules.Icon(ConnectionFeedbackState.Disconnected));
        Assert.Equal(
            ConnectionIndicatorIcon.OngoingDot,
            ConnectionIndicatorRules.Icon(ConnectionFeedbackState.Connecting));
        Assert.Equal(
            ConnectionIndicatorIcon.Check,
            ConnectionIndicatorRules.Icon(ConnectionFeedbackState.Recovered));

        Assert.Null(ConnectionIndicatorRules.DataPhase(null));
        Assert.Equal(
            "disconnected",
            ConnectionIndicatorRules.DataPhase(ConnectionFeedbackState.Disconnected));
        Assert.Equal(
            "connecting",
            ConnectionIndicatorRules.DataPhase(ConnectionFeedbackState.Connecting));
        Assert.Null(ConnectionIndicatorRules.DataPhase(ConnectionFeedbackState.Recovered));
    }

    [Fact]
    public void T978AriaLabelUsesActionCopyOnlyForButtonStates()
    {
        Assert.Equal(
            "recovered-aria",
            ConnectionIndicatorRules.AriaLabel(
                ConnectionFeedbackState.Recovered,
                "recovered-aria",
                "reconnect-aria",
                "restart-aria"));
        Assert.Equal(
            "restart-aria",
            ConnectionIndicatorRules.AriaLabel(
                ConnectionFeedbackState.Connecting,
                "recovered-aria",
                "reconnect-aria",
                "restart-aria"));
        Assert.Equal(
            "reconnect-aria",
            ConnectionIndicatorRules.AriaLabel(
                ConnectionFeedbackState.Disconnected,
                "recovered-aria",
                "reconnect-aria",
                "restart-aria"));
        Assert.Equal(
            string.Empty,
            ConnectionIndicatorRules.AriaLabel(null, "recovered-aria", "reconnect-aria", "restart-aria"));
    }

    [Fact]
    public void T979VisibleTextAndAnimatedDotsFollowConnectingBranch()
    {
        Assert.Equal(
            "retry-label",
            ConnectionIndicatorRules.VisibleText(
                ConnectionFeedbackState.Connecting,
                "outage-label",
                "retry-label",
                "recovered-label"));
        Assert.Equal(
            "outage-label",
            ConnectionIndicatorRules.VisibleText(
                ConnectionFeedbackState.Disconnected,
                "outage-label",
                "retry-label",
                "recovered-label"));
        Assert.Equal(
            "recovered-label",
            ConnectionIndicatorRules.VisibleText(
                ConnectionFeedbackState.Recovered,
                "outage-label",
                "retry-label",
                "recovered-label"));
        Assert.Equal(
            string.Empty,
            ConnectionIndicatorRules.VisibleText(null, "outage-label", "retry-label", "recovered-label"));

        Assert.True(ConnectionIndicatorRules.ShowAnimatedDots(ConnectionFeedbackState.Connecting));
        Assert.False(ConnectionIndicatorRules.ShowAnimatedDots(ConnectionFeedbackState.Disconnected));
        Assert.False(ConnectionIndicatorRules.ShowAnimatedDots(ConnectionFeedbackState.Recovered));
        Assert.False(ConnectionIndicatorRules.ShowAnimatedDots(null));
    }
}
