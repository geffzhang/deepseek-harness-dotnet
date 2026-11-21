namespace Dsh.Tools;

/// <summary>相对时间的桶（上游 <c>RelativeTimeUnit</c> 的字符串联合）。</summary>
public enum RelativeTimeUnit
{
    /// <summary>不到一分钟（含未来时刻）。</summary>
    Now,

    /// <summary>分钟。</summary>
    Minutes,

    /// <summary>小时。</summary>
    Hours,

    /// <summary>天。</summary>
    Days,

    /// <summary>月（按 30 天计）。</summary>
    Months,

    /// <summary>年（按 365 天计）。</summary>
    Years,
}

/// <summary>结构化的相对时间：桶 ＋ 量级（<see cref="RelativeTimeUnit.Now"/> 时 n=0）。</summary>
/// <param name="Unit">桶。</param>
/// <param name="N">量级。</param>
public sealed record RelativeTime(RelativeTimeUnit Unit, long N);

/// <summary>
/// 紧凑相对时间分桶（上游 <c>client/ui-primitives/src/relative-time.ts</c> 的
/// <c>relativeTime</c>）：把两个时刻的距离归到一个结构化桶，渲染层的文案留给各插件按语言自己写。
/// </summary>
/// <remarks>
/// <b>⚠️ 为什么分桶放在这里、文案留在外面。</b> 上游注释写明：同一会话在两个界面上显示的时间
/// 必须一致（都用这个分桶），但"now / 5min / 3h / 2d / 4mo / 1y"的措辞是各插件的本地化职责。
/// 所以这里只返回 <c>(unit, n)</c>，不产出任何字符串。
/// <para>
/// <b>⚠️ 未来时刻当"现在"。</b> <c>diff = max(0, now - at)</c>，不返回负距离；渲染层不会
/// 因为时钟回拨而显示"−3 天前"这种没有上游判据的形态。
/// </para>
/// <para>
/// <b>⚠️ 边界走较粗的一档。</b> 恰好 1 分钟落 <see cref="RelativeTimeUnit.Minutes"/>、恰好 1 小时
/// 落 <see cref="RelativeTimeUnit.Hours"/>……判据逐条钉这些边界（用 <c>&lt;</c> 而非 <c>&lt;=</c>）。
/// 月按 30 天、年按 365 天，是固定换算而非日历运算。
/// </para>
/// </remarks>
public static class RelativeTimeCalculator
{
    private const long Minute = 60_000L;
    private const long Hour = 3_600_000L;
    private const long Day = 86_400_000L;

    /// <summary>把 <paramref name="at"/> 相对 <paramref name="now"/> 的距离归入一桶。</summary>
    /// <param name="at">目标时刻（epoch 毫秒）。</param>
    /// <param name="now">当前时刻（注入，保证纯函数）。</param>
    /// <returns>桶与量级。</returns>
    public static RelativeTime Of(long at, long now)
    {
        var diff = Math.Max(0, now - at);
        if (diff < Minute) return new RelativeTime(RelativeTimeUnit.Now, 0);
        if (diff < Hour) return new RelativeTime(RelativeTimeUnit.Minutes, diff / Minute);
        if (diff < Day) return new RelativeTime(RelativeTimeUnit.Hours, diff / Hour);
        if (diff < 30 * Day) return new RelativeTime(RelativeTimeUnit.Days, diff / Day);
        if (diff < 365 * Day) return new RelativeTime(RelativeTimeUnit.Months, diff / (30 * Day));
        return new RelativeTime(RelativeTimeUnit.Years, diff / (365 * Day));
    }
}
