namespace Dsh.Tools.Tests;

/// <summary>
/// 相对时间分桶判据（上游 <c>client/ui-primitives/tests/relative-time.client.spec.ts</c> 3 条全落）。
/// </summary>
/// <remarks>
/// <b>⚠️ 期望逐字抄上游。</b> 边界用"恰好一档"钉 <c>&lt;</c> 而非 <c>&lt;=</c>；月按 30 天、
/// 年按 365 天固定换算（60 天 = 2 个月、400 天 = 1 年），不是日历运算。
/// </remarks>
public sealed class RelativeTimeTests
{
    private const long Min = 60_000;
    private const long Hour = 3_600_000;
    private const long Day = 86_400_000;
    private const long Now = 1_800_000_000_000;

    [Fact]
    public void BucketsEachDistanceAndReportsItsMagnitude()
    {
        Assert.Equal(new RelativeTime(RelativeTimeUnit.Now, 0), RelativeTimeCalculator.Of(Now, Now));
        Assert.Equal(new RelativeTime(RelativeTimeUnit.Minutes, 5), RelativeTimeCalculator.Of(Now - 5 * Min, Now));
        Assert.Equal(new RelativeTime(RelativeTimeUnit.Hours, 3), RelativeTimeCalculator.Of(Now - 3 * Hour, Now));
        Assert.Equal(new RelativeTime(RelativeTimeUnit.Days, 2), RelativeTimeCalculator.Of(Now - 2 * Day, Now));
        Assert.Equal(new RelativeTime(RelativeTimeUnit.Months, 2), RelativeTimeCalculator.Of(Now - 60 * Day, Now));
        Assert.Equal(new RelativeTime(RelativeTimeUnit.Years, 1), RelativeTimeCalculator.Of(Now - 400 * Day, Now));
    }

    [Fact]
    public void ReportsTheCoarserBucketAtEachBoundary()
    {
        Assert.Equal(new RelativeTime(RelativeTimeUnit.Minutes, 1), RelativeTimeCalculator.Of(Now - Min, Now));
        Assert.Equal(new RelativeTime(RelativeTimeUnit.Hours, 1), RelativeTimeCalculator.Of(Now - Hour, Now));
        Assert.Equal(new RelativeTime(RelativeTimeUnit.Days, 1), RelativeTimeCalculator.Of(Now - Day, Now));
        Assert.Equal(new RelativeTime(RelativeTimeUnit.Months, 1), RelativeTimeCalculator.Of(Now - 30 * Day, Now));
        Assert.Equal(new RelativeTime(RelativeTimeUnit.Years, 1), RelativeTimeCalculator.Of(Now - 365 * Day, Now));
    }

    [Fact]
    public void ReadsAFutureMomentAsThePresent()
    {
        Assert.Equal(new RelativeTime(RelativeTimeUnit.Now, 0), RelativeTimeCalculator.Of(Now + Day, Now));
    }
}
