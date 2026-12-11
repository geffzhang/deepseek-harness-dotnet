namespace Dsh.Infra.Tests;

public class HoverCardRulesTests
{
    [Fact]
    public void T1159HoverCardConstantsUseUpstreamLiterals()
    {
        Assert.Equal(500, HoverCardRules.DefaultOpenDelayMs);
        Assert.Equal(100, HoverCardRules.PreviewFadeMs);
        Assert.Equal(420, HoverCardRules.PreviewMaxHeight);
        Assert.Equal(24, HoverCardRules.PreviewInset);
        Assert.Equal(300, HoverCardRules.InlinePreviewWidth);
        Assert.Equal(8, HoverCardRules.AnchorGap);
        Assert.Equal(8, HoverCardRules.ViewportMargin);
        Assert.Equal(1000, HoverCardRules.CopiedResetMs);
        Assert.Equal("--dsh-hover-preview-fade", HoverCardRules.FadeVarName);
    }

    [Fact]
    public void T1160PhaseOpenClosingAndFadeTransitions()
    {
        Assert.False(HoverCardRules.IsOpen(HoverCardPhase.Closed));
        Assert.True(HoverCardRules.IsOpen(HoverCardPhase.Open));
        Assert.True(HoverCardRules.IsOpen(HoverCardPhase.Closing));
        Assert.False(HoverCardRules.IsClosing(HoverCardPhase.Closed));
        Assert.False(HoverCardRules.IsClosing(HoverCardPhase.Open));
        Assert.True(HoverCardRules.IsClosing(HoverCardPhase.Closing));

        Assert.Equal(HoverCardPhase.Closed, HoverCardRules.Close(HoverCardPhase.Open, HoverCardVariant.Compact));
        Assert.Equal(HoverCardPhase.Closed, HoverCardRules.Close(HoverCardPhase.Closed, HoverCardVariant.Preview));
        Assert.Equal(HoverCardPhase.Closing, HoverCardRules.Close(HoverCardPhase.Open, HoverCardVariant.Preview));
        Assert.Equal(HoverCardPhase.Closing, HoverCardRules.Close(HoverCardPhase.Closing, HoverCardVariant.Preview));
        Assert.Equal(HoverCardPhase.Closed, HoverCardRules.Dismiss(HoverCardPhase.Closing));
        Assert.Equal(HoverCardPhase.Closed, HoverCardRules.AfterFade(HoverCardPhase.Closing));
        Assert.Equal(HoverCardPhase.Open, HoverCardRules.AfterFade(HoverCardPhase.Open));
        Assert.Equal(HoverCardPhase.Closed, HoverCardRules.AfterFade(HoverCardPhase.Closed));
    }

    [Fact]
    public void T1161RejectedEntriesDoNotTouchTimersOrClose()
    {
        var disabled = HoverCardRules.Enter(true, true, HoverPointerKind.Mouse, HoverCardPhase.Closed, true, 800);
        Assert.Equal(HoverCardEnterAction.Rejected, disabled.Action);
        Assert.False(disabled.CancelClose);
        Assert.False(disabled.ClearTimer);
        Assert.Equal(0, disabled.DelayMs);

        var touch = HoverCardRules.Enter(false, true, HoverPointerKind.Touch, HoverCardPhase.Closed, true, 800);
        Assert.Equal(HoverCardEnterAction.Rejected, touch.Action);
        Assert.False(touch.CancelClose);
        Assert.False(touch.ClearTimer);
        Assert.Equal(0, touch.DelayMs);

        Assert.Equal(
            HoverCardEnterAction.OpenNow,
            HoverCardRules.Enter(false, true, HoverPointerKind.Pen, HoverCardPhase.Closed, true, 800).Action);
        Assert.Equal(
            HoverCardEnterAction.OpenNow,
            HoverCardRules.Enter(false, false, HoverPointerKind.Touch, HoverCardPhase.Closed, true, 800).Action);
    }

    [Fact]
    public void T1162ReentryRestoresOpenWithoutClearingDwellTimer()
    {
        var fromOpen = HoverCardRules.Enter(false, false, HoverPointerKind.Mouse, HoverCardPhase.Open, false, 800);
        Assert.Equal(HoverCardEnterAction.RestoreOpen, fromOpen.Action);
        Assert.True(fromOpen.CancelClose);
        Assert.False(fromOpen.ClearTimer);
        Assert.Equal(0, fromOpen.DelayMs);

        var fromClosing = HoverCardRules.Enter(false, true, HoverPointerKind.Pen, HoverCardPhase.Closing, false, 800);
        Assert.Equal(HoverCardEnterAction.RestoreOpen, fromClosing.Action);
        Assert.True(fromClosing.CancelClose);
        Assert.False(fromClosing.ClearTimer);
        Assert.Equal(0, fromClosing.DelayMs);
    }

    [Fact]
    public void T1163WarmGroupOpensImmediatelyWithoutDwell()
    {
        var decision = HoverCardRules.Enter(false, false, HoverPointerKind.Mouse, HoverCardPhase.Closed, true, 800);
        Assert.Equal(HoverCardEnterAction.OpenNow, decision.Action);
        Assert.True(decision.CancelClose);
        Assert.True(decision.ClearTimer);
        Assert.Equal(0, decision.DelayMs);
    }

    [Fact]
    public void T1164ColdGroupArmsTheSuppliedDwell()
    {
        var explicitDelay = HoverCardRules.Enter(false, false, HoverPointerKind.Mouse, HoverCardPhase.Closed, false, 800);
        Assert.Equal(HoverCardEnterAction.ArmTimer, explicitDelay.Action);
        Assert.True(explicitDelay.CancelClose);
        Assert.True(explicitDelay.ClearTimer);
        Assert.Equal(800, explicitDelay.DelayMs);

        var defaultDelay = HoverCardRules.Enter(false, true, HoverPointerKind.Pen, HoverCardPhase.Closed, false);
        Assert.Equal(HoverCardEnterAction.ArmTimer, defaultDelay.Action);
        Assert.Equal(500, defaultDelay.DelayMs);
    }

    [Fact]
    public void T1165LeaveAlwaysClearsDwellAndArmsCloseOnlyWhenOpen()
    {
        var closed = HoverCardRules.Leave(HoverCardPhase.Closed);
        Assert.True(closed.ClearTimer);
        Assert.False(closed.ArmClose);

        var open = HoverCardRules.Leave(HoverCardPhase.Open);
        Assert.True(open.ClearTimer);
        Assert.True(open.ArmClose);

        var closing = HoverCardRules.Leave(HoverCardPhase.Closing);
        Assert.True(closing.ClearTimer);
        Assert.True(closing.ArmClose);
    }

    [Fact]
    public void T1166GroupVisibilityNeedsOpenAndPlaced()
    {
        Assert.False(HoverCardRules.GroupVisible(HoverCardPhase.Closed, true));
        Assert.False(HoverCardRules.GroupVisible(HoverCardPhase.Open, false));
        Assert.False(HoverCardRules.GroupVisible(HoverCardPhase.Closing, false));
        Assert.True(HoverCardRules.GroupVisible(HoverCardPhase.Open, true));
        Assert.True(HoverCardRules.GroupVisible(HoverCardPhase.Closing, true));
    }

    [Fact]
    public void T1167EscapeOnlyAppliesToPreviewOrInline()
    {
        Assert.True(HoverCardRules.EscapeDismisses(true, HoverCardVariant.Preview, false, "Escape"));
        Assert.True(HoverCardRules.EscapeDismisses(true, HoverCardVariant.Compact, true, "Escape"));
        Assert.False(HoverCardRules.EscapeDismisses(true, HoverCardVariant.Compact, false, "Escape"));
        Assert.False(HoverCardRules.EscapeDismisses(false, HoverCardVariant.Preview, false, "Escape"));
        Assert.False(HoverCardRules.EscapeDismisses(true, HoverCardVariant.Preview, false, "escape"));

        Assert.True(HoverCardRules.EscapeStopsPropagation(true));
        Assert.False(HoverCardRules.EscapeStopsPropagation(false));
    }

    [Fact]
    public void T1168CopyStartRequiresNeitherCopiedNorInFlight()
    {
        Assert.False(HoverCardRules.Copy(true, false, true, true, true, true, 20).Start);
        Assert.False(HoverCardRules.Copy(false, true, true, true, true, true, 20).Start);
        Assert.False(HoverCardRules.Copy(true, true, true, true, true, true, 20).Start);

        var accepted = HoverCardRules.Copy(false, false, true, true, true, true, 20);
        Assert.True(accepted.Start);
        Assert.True(accepted.Feedback);
        Assert.Equal(20, accepted.RetainedHeight);
        Assert.Equal(1000, accepted.ResetMs);
    }

    [Fact]
    public void T1169CopyFeedbackRejectsEachStaleOrMissingGate()
    {
        Assert.False(HoverCardRules.Copy(false, false, false, true, true, true, 20).Feedback);
        Assert.False(HoverCardRules.Copy(false, false, true, false, true, true, 20).Feedback);
        Assert.False(HoverCardRules.Copy(false, false, true, true, false, true, 20).Feedback);
        Assert.False(HoverCardRules.Copy(false, false, true, true, true, false, 20).Feedback);
    }

    [Fact]
    public void T1170OnlyPositiveMeasuredHeightIsRetained()
    {
        Assert.Null(HoverCardRules.RetainHeight(false, 20));
        Assert.Null(HoverCardRules.RetainHeight(true, 0));
        Assert.Null(HoverCardRules.RetainHeight(true, -1));
        Assert.Equal(20, HoverCardRules.RetainHeight(true, 20));
    }

    [Fact]
    public void T1171UnplacedCardKeepsProjectionButIsNotVisible()
    {
        var view = HoverCardRules.Project(
            HoverCardPhase.Closed, true, HoverCardVariant.Preview, false,
            true, false, 20, "v", "Copy", "Copied");

        Assert.False(view.CardVisible);
        Assert.False(view.Closing);
        Assert.True(view.PreviewStyle);
        Assert.False(view.InlineStyle);
        Assert.True(view.CopyableStyle);
        Assert.False(view.FeedbackStyle);
        Assert.False(view.RetainsMinHeight);
        Assert.Null(view.MinHeight);
        Assert.Equal("--dsh-hover-preview-fade", view.FadeVarName);
        Assert.Equal("100ms", view.FadeVarValue);
        Assert.True(view.ButtonRole);
        Assert.Equal(0, view.TabIndex);
        Assert.Equal("Copy: v", view.AriaLabel);
        Assert.False(view.ShowsCopiedLabel);
        Assert.False(view.StatusVisible);
        Assert.Equal(string.Empty, view.StatusText);

        var stale = HoverCardRules.Project(
            HoverCardPhase.Open, false, HoverCardVariant.Compact, false,
            true, true, 20, "v", "Copy", "Copied");
        Assert.False(stale.CardVisible);
        Assert.False(stale.RetainsMinHeight);
        Assert.Null(stale.MinHeight);
    }

    [Fact]
    public void T1172PlacedCopyableCardProjectsFeedbackAndClosingShape()
    {
        var copied = HoverCardRules.Project(
            HoverCardPhase.Open, true, HoverCardVariant.Preview, false,
            true, true, 36, "v", "Copy", "Copied");

        Assert.True(copied.CardVisible);
        Assert.False(copied.Closing);
        Assert.True(copied.PreviewStyle);
        Assert.False(copied.InlineStyle);
        Assert.True(copied.CopyableStyle);
        Assert.True(copied.FeedbackStyle);
        Assert.True(copied.RetainsMinHeight);
        Assert.Equal(36, copied.MinHeight);
        Assert.True(copied.ButtonRole);
        Assert.Equal(0, copied.TabIndex);
        Assert.Equal("Copy: v", copied.AriaLabel);
        Assert.True(copied.ShowsCopiedLabel);
        Assert.True(copied.StatusVisible);
        Assert.Equal("Copied", copied.StatusText);

        var closing = HoverCardRules.Project(
            HoverCardPhase.Closing, true, HoverCardVariant.Preview, false,
            false, false, null, null, "Copy", "Copied");

        Assert.True(closing.CardVisible);
        Assert.True(closing.Closing);
        Assert.False(closing.CopyableStyle);
        Assert.Null(closing.AriaLabel);
        Assert.False(closing.StatusVisible);
        Assert.Equal(string.Empty, closing.StatusText);
    }
}
