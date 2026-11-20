using System.Globalization;

namespace Dsh.Tools;

/// <summary>
/// 一次固定频率调度的决议结果（上游 <c>RecurringOccurrence</c>）。
/// </summary>
/// <param name="OccurrenceAt">决策时刻最近的、已到期的发生点 ISO 字符串。</param>
/// <param name="NextScheduledAt">第一个严格未来的发生点；越界时省略。</param>
public sealed record RecurringOccurrence(string OccurrenceAt, string? NextScheduledAt);

/// <summary>
/// 固定频率（every-N-seconds）的到期决议（上游 <c>schedule/src/domain.ts</c> 的
/// <c>resolveEveryOccurrence</c>）。
/// </summary>
/// <remarks>
/// <b>⚠️ 不枚举错过的发生点。</b> 上游注释明确「without enumerating missed occurrences」：
/// 一个 60 秒的提醒在停机三年后重开，跳过的次数是百万级；用循环逐个算会把一次决策变成
/// O(错过数)，而 <c>steps = floor((acceptedAt - target) / interval)</c> 是 O(1)。
/// <para>
/// <b>⚠️ 边界与溢出是契约的一部分。</b> ① <c>acceptedAt</c> 必须是可表示的四位年份瞬间；
/// ② 间隔毫秒必须是正数安全整数（<c>everySeconds</c> 很大时乘 1000 会溢出 2^53）；
/// ③ 决策不能早于当前锚点；④ 算术结果必须仍落在 <c>[target, acceptedAt]</c>；
/// ⑤ 下一个点越出四位年份上界时**省略** <c>nextScheduledAt</c> 而不是抛或夹断。
/// </para>
/// <para>
/// <b>形状差：错误用 message 逐字、没有 <c>code</c> 字段。</b> 上游
/// <c>ScheduleLogError.code = 'corrupt_schedule_log'</c> 是全包共用的固定码；本仓这条纯函数
/// 的调用方只按 message 判（上游自己的判据也用 <c>toThrow(/acceptedAt/)</c> 那样的子串），
/// 不伪造一个无区分度的 code。
/// </para>
/// </remarks>
public static class EveryOccurrenceResolver
{
    private const long MinFourDigitYearMs = -62135596800000L;  // 0001-01-01T00:00:00.000Z
    private const long MaxFourDigitYearMs = 253402300799999L;  // 9999-12-31T23:59:59.999Z

    /// <summary>求一次固定频率决议。</summary>
    /// <param name="everySeconds">固定间隔秒数。</param>
    /// <param name="scheduledAt">当前锚点的 ISO 瞬间字符串（UTF/偏移格式均可）。</param>
    /// <param name="acceptedAt">决策时刻（Unix epoch 毫秒）。</param>
    /// <returns>最近发生点与下一个未来锚点。</returns>
    /// <exception cref="InvalidOperationException">输入越界或决策早于锚点。</exception>
    public static RecurringOccurrence Resolve(double everySeconds, string scheduledAt, double acceptedAt)
    {
        var target = ParseIso(scheduledAt);
        var interval = everySeconds * 1_000d;

        if (!IsSafeInteger(acceptedAt)
            || acceptedAt < MinFourDigitYearMs
            || acceptedAt > MaxFourDigitYearMs)
        {
            throw new InvalidOperationException(
                "every acceptedAt must be a representable four-digit-year instant");
        }

        if (!IsSafeInteger(interval) || interval <= 0)
        {
            throw new InvalidOperationException("every interval milliseconds must be a positive safe integer");
        }

        if (acceptedAt < target)
        {
            throw new InvalidOperationException("every dispatch cannot precede the active scheduledAt");
        }

        var steps = Math.Floor((acceptedAt - target) / interval);
        var occurrence = target + steps * interval;
        if (!IsSafeInteger(occurrence) || occurrence < target || occurrence > acceptedAt)
        {
            throw new InvalidOperationException("every occurrence arithmetic must stay within the accepted interval");
        }

        var occurrenceAt = ToIso(occurrence);
        var next = occurrence + interval;
        if (!IsSafeInteger(next) || next > MaxFourDigitYearMs)
        {
            return new RecurringOccurrence(occurrenceAt, null);
        }

        return new RecurringOccurrence(occurrenceAt, ToIso(next));
    }

    /// <summary>JS <c>Number.isSafeInteger</c> 的等价。</summary>
    private static bool IsSafeInteger(double value) =>
        double.IsFinite(value)
        && value == Math.Floor(value)
        && Math.Abs(value) <= 9007199254740991d;

    private static double ParseIso(string text)
    {
        // 上游 `Date.parse`：认 ISO 瞬间与带偏移的格式；解析不了给 NaN，
        // 而 NaN 会在后面的 acceptedAt < target 比较里表现为「不早于」，所以显式在这里挡住。
        if (!DateTimeOffset.TryParse(
                text,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var parsed))
        {
            throw new InvalidOperationException("every scheduledAt must be a parseable ISO instant");
        }

        return parsed.ToUnixTimeMilliseconds();
    }

    private static string ToIso(double epochMs) =>
        DateTimeOffset.FromUnixTimeMilliseconds((long)epochMs)
            .ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
}
