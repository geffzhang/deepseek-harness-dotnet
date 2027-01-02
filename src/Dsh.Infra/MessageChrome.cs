namespace Dsh.Infra;

using System.Globalization;

/// <summary>
/// 聊天 chrome 的本地化词表（上游 `ui-chat` 词典的时长单位、数字缩写、分组符与时钟模板）。
/// </summary>
/// <remarks>
/// <para>
/// <b>词表随调用方传入，不在规则里写死中文。</b> 上游 `message-chrome.ts`／`token-format.ts`
/// 的每个函数都从 `t` 取单位与模板；本仓没有 React 的 translate seat，就把真正需要的条目收成
/// 一条记录。桌面 UI 默认用 <see cref="Chinese"/>，判据两套词表都钉。
/// </para>
/// <para>
/// 英文单位带尾随空格（上游 `'m '`／`'h '`），中文单位不带——这条差别是
/// `'1h 5m 3s'` 与 `'1小时5分3秒'` 的分隔来源，不能靠调用方再补空格。
/// </para>
/// </remarks>
/// <param name="SecondUnit">秒单位（中文「秒」／英文「s」）。</param>
/// <param name="MinuteUnit">分单位（中文「分」／英文「m 」）。</param>
/// <param name="HourUnit">小时单位（中文「小时」／英文「h 」）。</param>
/// <param name="ThousandTemplate">千位缩写模板（`{value}K`）。</param>
/// <param name="MillionTemplate">百万缩写模板（`{value}M`）。</param>
/// <param name="GroupSeparator">精确数字的千位分组符。</param>
/// <param name="MonthDayTemplate">同月日模板（中文 `{m}月{d}日`／英文 `{m}/{d}`）。</param>
/// <param name="YearMonthDayTemplate">跨年模板（中文 `{y}年{m}月{d}日`／英文 `{y}-{m}-{d}`）。</param>
/// <param name="CompactSecondsTemplate">一分钟内的紧凑时长模板（中文 `{seconds}秒`／英文 `{seconds}s`）。</param>
/// <param name="CompactMinutesTemplate">一分钟以上的紧凑时长模板（中文 `{minutes}分{seconds}秒`／英文 `{minutes}m{seconds}s`）。</param>
public sealed record ChatChromeLocale(
    string SecondUnit,
    string MinuteUnit,
    string HourUnit,
    string ThousandTemplate,
    string MillionTemplate,
    string GroupSeparator,
    string MonthDayTemplate,
    string YearMonthDayTemplate,
    string CompactSecondsTemplate,
    string CompactMinutesTemplate)
{
    /// <summary>中文词表（上游 `zh`）。</summary>
    public static ChatChromeLocale Chinese { get; } = new(
        "秒", "分", "小时", "{value}K", "{value}M", ",", "{m}月{d}日", "{y}年{m}月{d}日",
        "{seconds}秒", "{minutes}分{seconds}秒");

    /// <summary>英文词表（上游 `en`）。</summary>
    public static ChatChromeLocale English { get; } = new(
        "s", "m ", "h ", "{value}K", "{value}M", ",", "{m}/{d}", "{y}-{m}-{d}",
        "{seconds}s", "{minutes}m{seconds}s");
}

/// <summary>一段运行时长文本：数字或单位，按显示顺序排列（上游 <c>RunDurationPart</c>）。</summary>
/// <param name="Text">这一段文本。</param>
/// <param name="Numeric">是否是数字段（上游 `numeric`；用于判断可否做等宽数字样式）。</param>
public sealed record RunDurationPart(string Text, bool Numeric);

/// <summary>
/// 聊天 chrome 的时间与吞吐文案规则（上游 `packages/client/ui-chat/src/client/chat/message-chrome.ts`）。
/// </summary>
/// <remarks>
/// <para>
/// <b>本片只落纯函数与纯算术。</b> 上游 `useCalendarDay` 的午夜定时器、`RunningStatus` 的 React
/// 组件与 `RunningWhaleTail` 的图标资源不在本片；它们消费本文件的规则，留待对应 UI 刀接线。
/// </para>
/// <para>
/// <b>本地时区按进程时区算。</b> 上游用 `new Date(ms)` 与 `setHours(0/24,0,0,0)` 走浏览器本地时区；
/// 本仓用 <see cref="DateTimeOffset.ToLocalTime"/> ＋ <see cref="TimeZoneInfo.Local"/> 的本地午夜，
/// 语义一致。判据用本地构造的日期，不假设机器在哪个时区。
/// </para>
/// </remarks>
public static class MessageChrome
{
    /// <summary>运行中时钟的刷新间隔（毫秒）：上游 `LIVE_RUN_CLOCK_INTERVAL_MS`。</summary>
    public const long LiveRunClockIntervalMs = 1000;

    /// <summary>某个时刻所在本地日历日的零点（本地午夜）的 Unix 毫秒时间戳。</summary>
    /// <param name="ms">Unix 毫秒时间戳。</param>
    /// <returns>该时刻所在本地日历日零点的 Unix 毫秒时间戳。</returns>
    /// <remarks>对应上游 `startOfLocalDay(ms)`：`d.setHours(0,0,0,0)`。</remarks>
    public static long StartOfLocalDay(long ms)
    {
        var local = DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime().DateTime;
        var midnight = DateTime.SpecifyKind(local.Date, DateTimeKind.Local);
        return new DateTimeOffset(midnight).ToUnixTimeMilliseconds();
    }

    /// <summary>从给定时刻到下一个本地午夜的毫秒数（至少 1ms）。</summary>
    /// <param name="ms">Unix 毫秒时间戳。</param>
    /// <returns>到下一本地午夜的延迟毫秒数，最小为 1。</returns>
    /// <remarks>
    /// 对应上游 `msUntilNextLocalMidnight(ms)`：`setHours(24,0,0,0)` 后与 `ms` 相减，再
    /// `Math.max(delta, 1)`——恰好落在午夜（或时钟回拨）时也不返回 0，避免紧循环。
    /// </remarks>
    public static long MsUntilNextLocalMidnight(long ms)
    {
        var local = DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime().DateTime;
        var next = DateTime.SpecifyKind(local.Date.AddDays(1), DateTimeKind.Local);
        var delta = new DateTimeOffset(next).ToUnixTimeMilliseconds() - ms;
        return Math.Max(delta, 1);
    }

    /// <summary>把已运行毫秒拆成数字与本地化单位的片段。</summary>
    /// <param name="ms">已运行毫秒数；负数按 0，小数部分向下取整到整秒。</param>
    /// <param name="locale">单位词表。</param>
    /// <returns>按显示顺序排列的片段：小时与分钟仅在达到门槛时出现，秒总在末尾。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="locale"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <para>
    /// 对应上游 `formatRunDuration(ms, t)`：整秒向下取整；小时自 3600 秒起跳（不是「显示到 60 分」）；
    /// 分钟自 60 秒起出现且取 `% 60`；秒取 `% 60`。`0` 永远是 `'0秒'`。
    /// </para>
    /// <para>
    /// <b>返回片段而不是一整句</b>，因为上游调用方分别渲染数字与单位（数字可用等宽样式）。
    /// 需要整句时用 <see cref="FormatRunDurationText"/>。
    /// </para>
    /// </remarks>
    public static IReadOnlyList<RunDurationPart> FormatRunDuration(long ms, ChatChromeLocale locale)
    {
        ArgumentNullException.ThrowIfNull(locale);

        var total = ms <= 0 ? 0 : ms / 1000;
        var hours = total / 3600;
        var minutes = (total / 60) % 60;
        var seconds = total % 60;
        var parts = new List<RunDurationPart>(6);
        if (hours > 0)
        {
            parts.Add(new RunDurationPart(hours.ToString(CultureInfo.InvariantCulture), true));
            parts.Add(new RunDurationPart(locale.HourUnit, false));
        }
        if (total >= 60)
        {
            parts.Add(new RunDurationPart(minutes.ToString(CultureInfo.InvariantCulture), true));
            parts.Add(new RunDurationPart(locale.MinuteUnit, false));
        }
        parts.Add(new RunDurationPart(seconds.ToString(CultureInfo.InvariantCulture), true));
        parts.Add(new RunDurationPart(locale.SecondUnit, false));
        return parts;
    }

    /// <summary>把 <see cref="FormatRunDuration"/> 的片段拼成一整句（上游调用方的 `join('')`）。</summary>
    /// <param name="ms">已运行毫秒数。</param>
    /// <param name="locale">单位词表。</param>
    /// <returns>拼好的本地化时长文本。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="locale"/> 为 <see langword="null"/>。</exception>
    public static string FormatRunDurationText(long ms, ChatChromeLocale locale)
    {
        var parts = FormatRunDuration(ms, locale);
        return string.Concat(parts.Select(part => part.Text));
    }

    /// <summary>解码吞吐：十以上取整，十以下保留一位小数。</summary>
    /// <param name="tps">每秒 token 数；负数按 0。</param>
    /// <returns>不带单位的展示数字。</returns>
    /// <remarks>
    /// 对应上游 `formatTokensPerSecond(tps)`：`Math.max(0, tps)` 后，`>= 10` 走
    /// `Math.round`，否则 `Math.round(tps * 10) / 10`，再按 JS 数字字符串输出（去掉多余 `.0`）。
    /// </remarks>
    public static string FormatTokensPerSecond(double tps)
    {
        var clamped = Math.Max(0, tps);
        if (clamped >= 10)
        {
            return Math.Round(clamped, MidpointRounding.AwayFromZero).ToString(CultureInfo.InvariantCulture);
        }
        var scaled = Math.Round(clamped * 10, MidpointRounding.AwayFromZero) / 10;
        return scaled.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>把一条消息的时间戳格式化成日期感知的本地时钟。</summary>
    /// <param name="timeMs">消息时间（Unix 毫秒）。</param>
    /// <param name="locale">本地化模板词表。</param>
    /// <param name="nowMs">参考时刻（Unix 毫秒），决定「同一天／同年」的分界。</param>
    /// <returns>同日 `HH:mm`；同年跨日 `月日 时:分`；跨年 `年月日 时:分`。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="locale"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// 对应上游 `formatMessageClock(time, t, now)`：24 小时制、两位补零；同日只给时间；
    /// 同年跨日套 `clock.md` 模板；跨年套 `clock.ymd` 模板；模板与时间之间一个空格。
    /// </remarks>
    public static string FormatMessageClock(long timeMs, ChatChromeLocale locale, long nowMs)
    {
        ArgumentNullException.ThrowIfNull(locale);

        var time = DateTimeOffset.FromUnixTimeMilliseconds(timeMs).ToLocalTime();
        var now = DateTimeOffset.FromUnixTimeMilliseconds(nowMs).ToLocalTime();
        var clock = $"{time.Hour:D2}:{time.Minute:D2}";
        if (time.Year == now.Year && time.Month == now.Month && time.Day == now.Day)
        {
            return clock;
        }
        var month = time.Month.ToString(CultureInfo.InvariantCulture);
        var day = time.Day.ToString(CultureInfo.InvariantCulture);
        var date = time.Year == now.Year
            ? locale.MonthDayTemplate
                .Replace("{m}", month, StringComparison.Ordinal)
                .Replace("{d}", day, StringComparison.Ordinal)
            : locale.YearMonthDayTemplate
                .Replace("{y}", time.Year.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
                .Replace("{m}", month, StringComparison.Ordinal)
                .Replace("{d}", day, StringComparison.Ordinal);
        return $"{date} {clock}";
    }
}
