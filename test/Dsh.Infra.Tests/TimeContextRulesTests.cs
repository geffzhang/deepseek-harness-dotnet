namespace Dsh.Infra.Tests;

public sealed class TimeContextRulesTests
{
    [Fact]
    public void T541DurationUsesWholeDaysHoursMinutesAndSeconds()
    {
        Assert.Equal("0s", TimeContextRules.FormatDuration(-5));
        Assert.Equal("45s", TimeContextRules.FormatDuration(45_999));
        Assert.Equal("2m 0s", TimeContextRules.FormatDuration(120_000));
        Assert.Equal("1h 2m 3s", TimeContextRules.FormatDuration((3600 + 120 + 3) * 1000L));
        Assert.Equal("1d 1s", TimeContextRules.FormatDuration(86_401_000));
    }

    [Fact]
    public void T542RefreshIntervalAndSchedulingGateAreStable()
    {
        Assert.Equal(600_000, TimeContextRules.ResolveRefreshInterval(null));
        Assert.Equal(0, TimeContextRules.ResolveRefreshInterval(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => TimeContextRules.ResolveRefreshInterval(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => TimeContextRules.ResolveRefreshInterval(9_007_199_254_740_808));

        Assert.True(TimeContextRules.ShouldInject(0, 1000, 1100));
        Assert.True(TimeContextRules.ShouldInject(200, null, 1100));
        Assert.False(TimeContextRules.ShouldInject(200, 1000, 1100));
        Assert.True(TimeContextRules.ShouldInject(200, 1000, 1200));
        Assert.True(TimeContextRules.ShouldInject(200, 1000, 900));
    }

    [Fact]
    public void T543ProjectionFoldsMessagesInjectionsAndTurnBoundaries()
    {
        var initial = new TimeContextState(null, null, null);
        var afterMessage = TimeContextRules.Fold(initial, "user/message", "user", 10);
        Assert.Equal(new TimeContextState(10, null, null), afterMessage);

        var afterInjection = TimeContextRules.Fold(afterMessage, "user/message", "time-context", 20);
        Assert.Equal(new TimeContextState(20, 20, 20), afterInjection);
        Assert.Equal(new TimeContextState(30, 20, 20),
            TimeContextRules.Fold(afterInjection, "tool/result", "tool", 30));
        Assert.Equal(new TimeContextState(20, 20, null),
            TimeContextRules.Fold(afterInjection, "turn/end", "system", 40));
        Assert.Equal(new TimeContextState(20, 20, null),
            TimeContextRules.Fold(afterInjection, "turn/start", "system", 41));
        Assert.Equal(new TimeContextState(99, null, null),
            TimeContextRules.Fold(initial, "assistant/message", "model", 99));
    }

    [Fact]
    public void T544BrowserZonesAreValidatedDeduplicatedSortedAndRendered()
    {
        Assert.Equal("missing", TimeContextRules.DeriveBrowserTimeZone([null]).Kind);
        Assert.Equal(new BrowserTimeZoneContext("resolved", "Asia/Shanghai", []),
            TimeContextRules.DeriveBrowserTimeZone(["Asia/Shanghai", "Asia/Shanghai"]));
        var mixed = TimeContextRules.DeriveBrowserTimeZone(["Asia/Shanghai", "America/New_York"]);
        Assert.Equal("mixed", mixed.Kind);
        Assert.Equal(["America/New_York", "Asia/Shanghai"], mixed.TimeZones);

        Assert.Throws<ArgumentException>(() => TimeContextRules.DeriveBrowserTimeZone(["+08:00"]));
        Assert.Throws<ArgumentException>(() => TimeContextRules.DeriveBrowserTimeZone(["Not/A_Real_Zone"]));
        Assert.Throws<ArgumentException>(() => TimeContextRules.DeriveBrowserTimeZone(["Etc/UTC"]));

        Assert.Contains("Interpret otherwise-unqualified dates and times in this zone.",
            TimeContextRules.RenderBrowserTimeZone(BrowserTimeZoneContext.Resolved("Asia/Shanghai")));
        Assert.Contains("mixed [\"America/New_York\",\"Asia/Shanghai\"]",
            TimeContextRules.RenderBrowserTimeZone(mixed));
        Assert.Contains("unavailable", TimeContextRules.RenderBrowserTimeZone(BrowserTimeZoneContext.Missing));
    }
}
