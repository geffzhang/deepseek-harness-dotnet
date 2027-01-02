namespace Dsh.Infra.Tests;

public sealed class MessageChromeTests
{
    private static long LocalMs(int year, int month, int day, int hour, int minute, int second = 0, int ms = 0) =>
        new DateTimeOffset(new DateTime(year, month, day, hour, minute, second, ms, DateTimeKind.Local))
            .ToUnixTimeMilliseconds();

    [Fact]
    public void T3351FormatRunDurationLocalizesUnitsAndFloorsPartialSeconds()
    {
        var zh = ChatChromeLocale.Chinese;

        Assert.Equal("0秒", MessageChrome.FormatRunDurationText(0, zh));
        Assert.Equal("0秒", MessageChrome.FormatRunDurationText(-500, zh));
        Assert.Equal("0秒", MessageChrome.FormatRunDurationText(-1_500, zh));
        Assert.Equal("15秒", MessageChrome.FormatRunDurationText(15_999, zh));
        Assert.Equal("2分5秒", MessageChrome.FormatRunDurationText(125_000, zh));
        // 小时在恰好 3600 秒起跳，绝不按「显示到 60 分」进位。
        Assert.Equal("59分59秒", MessageChrome.FormatRunDurationText(3_599_999, zh));
        Assert.Equal("1小时0分0秒", MessageChrome.FormatRunDurationText(3_600_000, zh));
        Assert.Equal("1小时5分3秒", MessageChrome.FormatRunDurationText(3_903_000, zh));
        Assert.Equal("2小时1分1秒", MessageChrome.FormatRunDurationText(7_261_000, zh));
        // 英文单位自带尾随空格（上游 'h '／'m '／'s'）。
        Assert.Equal("1h 5m 3s", MessageChrome.FormatRunDurationText(3_903_000, ChatChromeLocale.English));

        // 片段保留数字/单位身份，供调用方分别上样式。
        var parts = MessageChrome.FormatRunDuration(125_000, zh);
        Assert.Equal(new[] { "2", "分", "5", "秒" }, parts.Select(part => part.Text));
        Assert.Equal(new[] { true, false, true, false }, parts.Select(part => part.Numeric));
        var zero = Assert.Single(MessageChrome.FormatRunDuration(0, zh), part => part.Numeric);
        Assert.Equal("0", zero.Text);
        Assert.Equal(2, MessageChrome.FormatRunDuration(0, zh).Count);
        Assert.Throws<ArgumentNullException>(() => MessageChrome.FormatRunDuration(0, null!));
        Assert.Throws<ArgumentNullException>(() => MessageChrome.FormatRunDurationText(0, null!));
    }

    [Fact]
    public void T3352FormatMessageClockKeepsSameDayAndWidensAcrossDaysAndYears()
    {
        var zh = ChatChromeLocale.Chinese;
        var en = ChatChromeLocale.English;
        var now = LocalMs(2026, 7, 29, 10, 0);

        Assert.Equal("14:24", MessageChrome.FormatMessageClock(LocalMs(2026, 7, 29, 14, 24), zh, now));
        Assert.Equal("09:05", MessageChrome.FormatMessageClock(LocalMs(2026, 7, 29, 9, 5), zh, now));
        Assert.Equal("1月1日 14:24", MessageChrome.FormatMessageClock(LocalMs(2026, 1, 1, 14, 24), zh, now));
        Assert.Equal("2025年12月31日 09:05", MessageChrome.FormatMessageClock(LocalMs(2025, 12, 31, 9, 5), zh, now));

        Assert.Equal("1/1 14:24", MessageChrome.FormatMessageClock(LocalMs(2026, 1, 1, 14, 24), en, now));
        Assert.Equal("2025-12-31 09:05", MessageChrome.FormatMessageClock(LocalMs(2025, 12, 31, 9, 5), en, now));
        Assert.Throws<ArgumentNullException>(() => MessageChrome.FormatMessageClock(now, null!, now));
    }

    [Fact]
    public void T3353LocalDayBoundaryHelpersArmNextLocalMidnightFromAnInDayInstant()
    {
        var noon = LocalMs(2026, 7, 29, 12, 0);
        var midnight = LocalMs(2026, 7, 29, 0, 0);
        var nextMidnight = LocalMs(2026, 7, 30, 0, 0);

        Assert.Equal(midnight, MessageChrome.StartOfLocalDay(noon));
        Assert.Equal(12 * 3_600_000L, MessageChrome.MsUntilNextLocalMidnight(noon));

        // 恰好午夜：仍指向下一个午夜，且延迟至少 1ms。
        Assert.Equal(nextMidnight - midnight, MessageChrome.MsUntilNextLocalMidnight(midnight));

        // 当天的最后一毫秒：下一个本地午夜就在 1ms 之后，零点是同一本地日。
        var lastMs = LocalMs(2026, 7, 29, 23, 59, 59, 999);
        Assert.Equal(1, MessageChrome.MsUntilNextLocalMidnight(lastMs));
        Assert.Equal(midnight, MessageChrome.StartOfLocalDay(lastMs));
        Assert.Equal(1_000L, MessageChrome.LiveRunClockIntervalMs);
    }

    [Fact]
    public void T3354FormatTokensPerSecondRoundsWholeFromTenUpAndOneDecimalBelow()
    {
        Assert.Equal("34", MessageChrome.FormatTokensPerSecond(34.4));
        Assert.Equal("35", MessageChrome.FormatTokensPerSecond(34.9));
        Assert.Equal("11", MessageChrome.FormatTokensPerSecond(10.5));
        Assert.Equal("10", MessageChrome.FormatTokensPerSecond(9.96));
        Assert.Equal("3.1", MessageChrome.FormatTokensPerSecond(3.14));
        Assert.Equal("0", MessageChrome.FormatTokensPerSecond(0));
        Assert.Equal("0", MessageChrome.FormatTokensPerSecond(-1));
    }
}
