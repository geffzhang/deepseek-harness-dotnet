namespace Dsh.Infra.Tests;

public class PointerGraceTests
{
    [Fact]
    public void T817FiresAtExactlyTwoHundredMilliseconds()
    {
        using var grace = new PointerGrace(() => { });
        Assert.Equal(200, PointerGrace.GraceMs);
        grace.Arm();
        grace.Advance(199);
        Assert.Equal(0, grace.CloseCalls);
        grace.Advance(1);
        Assert.Equal(1, grace.CloseCalls);
        grace.Advance(1_000);
        Assert.Equal(1, grace.CloseCalls);
    }

    [Fact]
    public void T818RearmingReplacesThePendingClose()
    {
        using var grace = new PointerGrace(() => { });
        grace.Arm();
        grace.Advance(150);
        grace.Arm();
        grace.Advance(150);
        Assert.Equal(0, grace.CloseCalls);
        grace.Advance(50);
        Assert.Equal(1, grace.CloseCalls);
    }

    [Fact]
    public void T819CancelAbortsThePendingClose()
    {
        using var grace = new PointerGrace(() => { });
        grace.Arm();
        grace.Advance(100);
        grace.Cancel();
        Assert.False(grace.Pending);
        grace.Advance(1_000);
        Assert.Equal(0, grace.CloseCalls);
    }

    [Fact]
    public void T820DisposeDropsThePendingClose()
    {
        var grace = new PointerGrace(() => { });
        grace.Arm();
        grace.Dispose();
        grace.Advance(1_000);
        Assert.Equal(0, grace.CloseCalls);
        Assert.False(grace.Pending);
    }

    [Fact]
    public void T821ReadsTheCurrentCallbackAtFireTime()
    {
        var first = 0;
        var second = 0;
        using var grace = new PointerGrace(() => first += 1);
        grace.Arm();
        grace.SetClose(() => second += 1);
        grace.Advance(200);
        Assert.Equal(0, first);
        Assert.Equal(1, second);
    }
}
