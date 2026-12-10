namespace Dsh.Infra.Tests;

public class ToastLifetimeTests
{
    [Fact]
    public void T880DefaultLifetimeReportsAfterHoldPlusFade()
    {
        var lifetime = new ToastLifetime();
        var calls = 0;
        lifetime.Render(() => calls += 1);

        lifetime.Advance(3999);
        Assert.Equal(0, calls);
        lifetime.Advance(1);
        Assert.Equal(1, calls);
        // 已完成不再重复报告。
        lifetime.Advance(10_000);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void T881OwnerHoldDrivesBothTimerAndStyleValue()
    {
        var lifetime = new ToastLifetime();
        var calls = 0;
        lifetime.Render(() => calls += 1, holdMs: 6000);

        Assert.Equal(6000, lifetime.HoldMs);
        Assert.Equal("6000ms", lifetime.HoldStyleValue);
        lifetime.Advance(6999);
        Assert.Equal(0, calls);
        lifetime.Advance(1);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void T882RerenderKeepsExpiryButCallsLatestCompletion()
    {
        var lifetime = new ToastLifetime();
        var first = 0;
        var latest = 0;
        lifetime.Render(() => first += 1);

        lifetime.Advance(1000);
        lifetime.Render(() => latest += 1);
        lifetime.Advance(2999);
        Assert.Equal(0, first);
        Assert.Equal(0, latest);

        lifetime.Advance(1);
        Assert.Equal(0, first);
        Assert.Equal(1, latest);
    }

    [Fact]
    public void T883ChangingHoldRestartsLifetime()
    {
        var lifetime = new ToastLifetime();
        var calls = 0;
        lifetime.Render(() => calls += 1, holdMs: 3000);

        lifetime.Advance(1000);
        lifetime.Render(() => calls += 1, holdMs: 6000);
        // 新到期是 1000 + 6000 + 1000 = 8000，旧到期 4000 不再生效。
        lifetime.Advance(6999);
        Assert.Equal(0, calls);
        lifetime.Advance(1);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void T884UnmountCancelsPendingTimer()
    {
        var lifetime = new ToastLifetime();
        var calls = 0;
        lifetime.Render(() => calls += 1);
        lifetime.Dispose();
        lifetime.Advance(10_000);
        Assert.Equal(0, calls);

        // 卸载后重渲染也不复活定时器。
        lifetime.Render(() => calls += 1);
        lifetime.Advance(10_000);
        Assert.Equal(0, calls);
    }
}
