namespace Dsh.Infra.Tests;

public sealed class InputModalityTrackerTests
{
    [Fact]
    public void T793AnyKeyReturnsTooltipsToKeyboard()
    {
        var tracker = new InputModalityTracker();
        foreach (var key in new[] { "Shift", "Escape", "a", "Enter", "Tab" })
        {
            tracker.PointerDown();
            Assert.True(tracker.PointerModality);
            tracker.KeyDown(key, new object());
            Assert.False(tracker.PointerModality);
        }
    }

    [Fact]
    public void T794NonNavigationKeysKeepPointerFocusSilent()
    {
        var tracker = new InputModalityTracker();
        tracker.PointerDown();
        foreach (var key in new[] { "Shift", "Escape", "a", "Control", "Meta", "Enter", " " })
            tracker.KeyDown(key, new object());
        Assert.Equal(InputModalityTracker.Pointer, tracker.Published);
    }

    [Fact]
    public void T795NavigationKeysSwitchTheFocusRing()
    {
        foreach (var key in new[] { "Tab", "Home", "End", "PageUp", "PageDown", "ArrowDown", "ArrowLeft" })
        {
            var tracker = new InputModalityTracker();
            tracker.PointerDown();
            tracker.KeyDown(key, new object());
            Assert.Equal(InputModalityTracker.Keyboard, tracker.Published);
        }
    }

    [Fact]
    public void T796OnlyCrossControlFocusConsumesAPendingKey()
    {
        var anchor = new object();
        var destination = new object();

        var tracker = new InputModalityTracker();
        tracker.PointerDown();
        tracker.KeyDown("Enter", anchor);
        Assert.Equal(InputModalityTracker.Pointer, tracker.Published);
        tracker.FocusIn(destination);
        Assert.Equal(InputModalityTracker.Keyboard, tracker.Published);

        tracker = new InputModalityTracker();
        tracker.PointerDown();
        tracker.KeyDown("Shift", anchor);
        tracker.FocusIn(anchor);
        Assert.Equal(InputModalityTracker.Pointer, tracker.Published);

        tracker = new InputModalityTracker();
        tracker.PointerDown();
        tracker.KeyDown("Meta", anchor);
        tracker.Blur();
        tracker.FocusIn(destination);
        Assert.Equal(InputModalityTracker.Pointer, tracker.Published);

        tracker = new InputModalityTracker();
        tracker.PointerDown();
        tracker.KeyDown("Shift", anchor);
        tracker.KeyDown("ArrowDown", anchor, isComposing: true);
        tracker.FocusIn(destination);
        Assert.Equal(InputModalityTracker.Pointer, tracker.Published);
    }
}
