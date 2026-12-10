namespace Dsh.Infra.Tests;

public class StickyMenuGroupTests
{
    [Theory]
    [InlineData(400d, -399d)]
    [InlineData(200d, -199d)]
    [InlineData(1d, 0d)]
    [InlineData(0.5d, 0d)]
    [InlineData(0d, 0d)]
    public void T910StripInsetUsesMinimalClamp(double viewportHeight, double inset)
    {
        Assert.Equal(inset, StickyMenuGroupRules.StripInset(viewportHeight));
    }

    [Fact]
    public void T911StuckRequiresBothObserverStreams()
    {
        var state = new StickyMenuGroupState();
        state.ApplyStart(1, 100, 99.75);
        Assert.False(state.Stuck);

        state.ApplyStrip(1, 100, true, 80, 180);
        Assert.True(state.Stuck);

        var atBoundary = new StickyMenuGroupState();
        atBoundary.ApplyStrip(1, 100, true, 100, 200);
        atBoundary.ApplyStart(1, 100, 100);
        Assert.False(atBoundary.Stuck);
    }

    [Fact]
    public void T912FractionalCrossingUsesStrictLessThanAndDropsOldStart()
    {
        var state = new StickyMenuGroupState();
        state.ApplyStrip(1, 100, true, 100, 200);
        state.ApplyStart(1, 100, 100);
        Assert.False(state.Stuck);

        state.ApplyStart(2, 100, 99.75);
        Assert.True(state.Stuck);
        state.ApplyStart(3, 100, 99);
        Assert.True(state.Stuck);
        state.ApplyStart(4, 100, 100);
        Assert.False(state.Stuck);

        state.ApplyStart(1, 100, 99.75);
        Assert.False(state.Stuck);
    }

    [Fact]
    public void T913EachStreamKeepsItsOwnTimeOrder()
    {
        var state = new StickyMenuGroupState();
        state.ApplyStart(3, 100, 99.75);
        state.ApplyStrip(2, 100, true, 100, 200);
        Assert.True(state.Stuck);

        state.ApplyStrip(2, 100, false, 80, 180);
        Assert.False(state.Stuck);

        state.ApplyStart(1, 100, 99.75);
        Assert.False(state.Stuck);

        state.ApplyStrip(5, 100, true, 80, 180);
        Assert.True(state.Stuck);
        state.ApplyStart(5, 100, 100);
        Assert.False(state.Stuck);
    }

    [Fact]
    public void T914ClearsAtTailAndHandsOffAfterNextStartCrossing()
    {
        var first = new StickyMenuGroupState();
        var second = new StickyMenuGroupState();

        first.ApplyStrip(1, 100, true, 80, 180);
        second.ApplyStrip(1, 100, true, 183, 283);
        Assert.True(first.Stuck);
        Assert.False(second.Stuck);

        first.ApplyStrip(2, 100, true, 0, 100);
        Assert.False(first.Stuck);

        second.ApplyStrip(3, 100, true, 100, 200);
        Assert.False(second.Stuck);
        second.ApplyStart(4, 100, 99.75);
        Assert.True(second.Stuck);
        Assert.False(first.Stuck);
    }

    [Fact]
    public void T915FastJumpUsesStripAfterSentinelSilence()
    {
        var first = new StickyMenuGroupState();
        var second = new StickyMenuGroupState();
        var third = new StickyMenuGroupState();

        first.ApplyStart(1, 100, 100);
        second.ApplyStart(1, 100, 503);
        third.ApplyStart(1, 100, 906);
        Assert.False(first.Stuck);
        Assert.False(second.Stuck);
        Assert.False(third.Stuck);

        first.ApplyStrip(1, 100, true, 100, 500);
        second.ApplyStrip(1, 100, true, 503, 903);
        third.ApplyStrip(1, 100, true, 906, 1306);
        Assert.False(first.Stuck);
        Assert.False(second.Stuck);
        Assert.False(third.Stuck);

        first.ApplyStrip(2, 100, true, -450, -50);
        second.ApplyStrip(2, 100, true, -47, 353);
        third.ApplyStrip(2, 100, true, 406, 806);
        Assert.False(first.Stuck);
        Assert.True(second.Stuck);
        Assert.False(third.Stuck);
    }

    [Fact]
    public void T916NullRootAndDisposeIgnoreLateSamples()
    {
        var state = new StickyMenuGroupState();
        state.ApplyStrip(1, 100, true, 80, 180);
        Assert.True(state.Stuck);

        state.ApplyStrip(2, null, true, 80, 180);
        state.ApplyStart(3, null, 99);
        Assert.True(state.Stuck);

        state.Dispose();
        Assert.False(state.Stuck);

        state.ApplyStart(4, 100, 99.75);
        state.ApplyStrip(5, 100, true, 80, 180);
        Assert.False(state.Stuck);
    }
}
