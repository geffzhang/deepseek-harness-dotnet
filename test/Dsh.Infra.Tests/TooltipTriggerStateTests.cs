namespace Dsh.Infra.Tests;

public class TooltipTriggerStateTests
{
    [Fact]
    public void T898HoverShowsAtDelayNotBeforeAndCancelResets()
    {
        var state = new TooltipTriggerState();
        state.MouseEnter(500);
        Assert.True(state.HasPendingShow);

        state.Advance(499);
        Assert.False(state.Visible);
        state.MouseLeave();
        Assert.False(state.HasPendingShow);
        state.Advance(1);
        Assert.False(state.Visible);

        state.MouseEnter(500);
        state.Advance(500);
        Assert.True(state.Visible);
        Assert.False(state.HasPendingShow);
    }

    [Fact]
    public void T899FocusDelayUsesSameInclusiveBoundary()
    {
        var state = new TooltipTriggerState();
        state.Focus(500, viaPointer: false);
        state.Advance(499);
        Assert.False(state.Visible);
        state.Advance(1);
        Assert.True(state.Visible);
    }

    [Fact]
    public void T900PointerModalityFocusSchedulesNothing()
    {
        var state = new TooltipTriggerState();
        state.Focus(500, viaPointer: true);
        Assert.False(state.HasPendingShow);
        state.Advance(5000);
        Assert.False(state.Visible);
    }

    [Fact]
    public void T901TwoTriggersAreIndependentUntilBothClear()
    {
        var state = new TooltipTriggerState();
        state.MouseEnter(0);
        state.Focus(0, viaPointer: false);
        Assert.True(state.Visible);

        // 移开指针但焦点还在，气泡不消失。
        state.MouseLeave();
        Assert.True(state.Visible);
        state.Blur();
        Assert.False(state.Visible);
    }

    [Fact]
    public void T902ImmediateFocusCancelsPendingHoverAndDismissClearsAll()
    {
        var state = new TooltipTriggerState();
        state.MouseEnter(500);
        state.Focus(0, viaPointer: false);
        Assert.True(state.Visible);
        Assert.False(state.HasPendingShow);
        state.Advance(5000);
        Assert.True(state.Visible);

        state.Dismiss();
        Assert.False(state.Visible);
        state.MouseEnter(0);
        Assert.True(state.Visible);
    }

    [Fact]
    public void T903DisposeCancelsPendingAndVisible()
    {
        var state = new TooltipTriggerState();
        state.MouseEnter(500);
        state.Dispose();
        state.Advance(5000);
        Assert.False(state.Visible);
        Assert.False(state.HasPendingShow);

        state.MouseEnter(0);
        state.Focus(0, viaPointer: false);
        Assert.False(state.Visible);
    }
}
