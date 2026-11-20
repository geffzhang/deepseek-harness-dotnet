namespace Dsh.Tools.Tests;

/// <summary>
/// 固定频率到期决议判据（上游 <c>schedule/tests/domain.spec.ts</c> 的
/// <c>selects only the latest missed occurrence and the first future anchor</c>、
/// <c>recurrence.spec.ts</c> 的 fixed-rate property、<c>domain-restart.spec.ts</c> 的持久化后重算）。
/// </summary>
/// <remarks>
/// <b>⚠️ 期望逐字抄上游。</b> ISO 串差一个毫秒或时区后缀就是另一种决议；
/// 「跳过 N 次」的期望用上游 property 的公式 <c>target + skipped*interval</c> 独立算出，
/// 不复用被判实现的除法。
/// </remarks>
public sealed class EveryOccurrenceResolverTests
{
    private const string Anchor = "2026-08-05T12:05:00.000Z"; // createEvery(...,300,start) 的目标
    private static double Ms(string iso) => DateTimeOffset.Parse(iso).ToUnixTimeMilliseconds();

    [Fact]
    public void SelectsOnlyTheLatestMissedOccurrenceAndTheFirstFutureAnchor()
    {
        // 恰好在锚点：occurrence = 锚点，next = +300s。
        Assert.Equal(
            new RecurringOccurrence("2026-08-05T12:05:00.000Z", "2026-08-05T12:10:00.000Z"),
            EveryOccurrenceResolver.Resolve(300, Anchor, Ms("2026-08-05T12:05:00.000Z")));

        // 12:17:34 落在 12:15 那一次之后：occurrence = 12:15，next = 12:20。
        Assert.Equal(
            new RecurringOccurrence("2026-08-05T12:15:00.000Z", "2026-08-05T12:20:00.000Z"),
            EveryOccurrenceResolver.Resolve(300, Anchor, Ms("2026-08-05T12:17:34.000Z")));
    }

    [Fact]
    public void CoalescesAnOverdueRecurrenceAfterAPersistedRestart()
    {
        // 上游 domain-restart：createdAt + 3600000（一小时），间隔 300s。
        Assert.Equal(
            new RecurringOccurrence("2026-09-16T01:00:00.000Z", "2026-09-16T01:05:00.000Z"),
            EveryOccurrenceResolver.Resolve(300, "2026-09-16T00:05:00.000Z",
                Ms("2026-09-16T01:00:00.000Z")));
    }

    [Fact]
    public void KeepsTheCreationAnchorForArbitrarySkippedOccurrences()
    {
        // 上游 recurrence property 的核心：target + skipped*interval + 任意余数，
        // 决议必须仍落在 creation anchor 的网格上（不随余数漂移）。
        var target = Ms(Anchor);
        for (var skipped = 0; skipped <= 10; skipped += 1)
        {
            var interval = 300_000d;
            var accepted = target + skipped * interval + (skipped * 7919 % 300_000);
            var expectedOccurrence = DateTimeOffset.FromUnixTimeMilliseconds((long)(target + skipped * interval))
                .ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture);
            var expectedNext = DateTimeOffset.FromUnixTimeMilliseconds((long)(target + (skipped + 1) * interval))
                .ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture);

            Assert.Equal(
                new RecurringOccurrence(expectedOccurrence, expectedNext),
                EveryOccurrenceResolver.Resolve(300, Anchor, accepted));
        }
    }

    [Fact]
    public void RejectsADecisionBeforeTheAnchor()
    {
        var failure = Assert.Throws<InvalidOperationException>(
            () => EveryOccurrenceResolver.Resolve(300, Anchor, Ms("2026-08-05T12:04:59.999Z")));
        Assert.Contains("cannot precede", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsANonSafeAcceptedAt()
    {
        var nan = Assert.Throws<InvalidOperationException>(
            () => EveryOccurrenceResolver.Resolve(300, Anchor, double.NaN));
        Assert.Contains("acceptedAt", nan.Message, StringComparison.Ordinal);

        var fraction = Assert.Throws<InvalidOperationException>(
            () => EveryOccurrenceResolver.Resolve(300, Anchor, Ms(Anchor) + 0.5));
        Assert.Contains("acceptedAt", fraction.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsAnIntervalThatOverflowsMilliseconds()
    {
        // 上游 `{ ...record, everySeconds: Number.MAX_SAFE_INTEGER }`：
        // 秒数本身安全，但乘 1000 后不是安全整数 ⇒ 必须在乘法之后判。
        var failure = Assert.Throws<InvalidOperationException>(
            () => EveryOccurrenceResolver.Resolve(9007199254740991d, Anchor, Ms(Anchor) + 300_000));
        Assert.Contains("interval milliseconds", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void OmitsNextScheduledAtWhenItWouldExceedTheFourDigitYearCeiling()
    {
        // 9999-12-31 末尾的锚点：当前发生点可表示，但下一个点越界 ⇒ 省略 next。
        var result = EveryOccurrenceResolver.Resolve(
            300, "9999-12-31T23:55:00.000Z", Ms("9999-12-31T23:59:59.999Z"));
        Assert.Equal("9999-12-31T23:55:00.000Z", result.OccurrenceAt);
        Assert.Null(result.NextScheduledAt);
    }

    [Fact]
    public void RejectsAcceptedAtOutsideTheFourDigitYearRange()
    {
        // 上游_MIN/MAX_FOUR_DIGIT_YEAR_MS：0001-01-01 之前 / 9999-12-31 之后不接受。
        var low = Assert.Throws<InvalidOperationException>(
            () => EveryOccurrenceResolver.Resolve(300, Anchor, Ms("0001-01-01T00:00:00.000Z") - 1));
        Assert.Contains("four-digit-year", low.Message, StringComparison.Ordinal);

        var high = Assert.Throws<InvalidOperationException>(
            () => EveryOccurrenceResolver.Resolve(300, Anchor, Ms("9999-12-31T23:59:59.999Z") + 1));
        Assert.Contains("four-digit-year", high.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AcceptsAnOffsetIsoAnchorAndNormalizesToUtc()
    {
        // 上游 futureInstant 会把带偏移的 ISO 规整成 UTC `...Z`。
        var result = EveryOccurrenceResolver.Resolve(
            300, "2026-08-05T14:05:00.000+02:00", Ms("2026-08-05T12:05:00.000Z"));
        Assert.Equal("2026-08-05T12:05:00.000Z", result.OccurrenceAt);
    }
}
