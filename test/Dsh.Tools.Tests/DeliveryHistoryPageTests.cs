using Dsh.Ai;

namespace Dsh.Tools.Tests;

/// <summary>
/// 保存投递的分页判据（上游 <c>schedule/tests/delivery-history.spec.ts</c> 的
/// <c>paginates more than one full page by identity across appended arrivals and clock rollback</c>、
/// <c>returns explicit ... unknown cursor results</c>、两组 limit 校验）。
/// </summary>
/// <remarks>
/// <b>⚠️ 期望逐字抄上游。</b> 第 103 条记录的跨页、排他游标、newest-first 反转都在
/// 同一个 `it` 里断言；这里拆成独立判据，但期望值照抄（不重新推导）。
/// </remarks>
public sealed class DeliveryHistoryPageTests
{
    private static MessageId Mid(int index) => new($"message-{index}");

    private static DeliveryRecord Receipt(int index) => new(
        "2026-09-15T00:00:00.000Z",
        // 时钟故意不单调（index % 2）：分页必须按追加顺序，不能按 deliveredAt。
        index % 2 == 0 ? "2026-09-15T00:00:01.000Z" : "2026-09-14T00:00:01.000Z",
        Mid(index),
        $"Sent prompt {index}");

    private static RetainedDeliveryHistory History(int count) =>
        new(Enumerable.Range(0, count).Select(Receipt).ToArray(), EarlierRecordsUnavailable: false);

    [Fact]
    public void FirstPageIsNewestFirstWithAnExclusiveOlderCursor()
    {
        var result = DeliveryHistoryPage.Read(History(103), 100, null, (30, 200));

        Assert.False(result.IsFailure);
        Assert.Equal(
            Enumerable.Range(3, 100).Reverse().Select(Mid),
            result.Records!.Select(r => r.MessageId));
        Assert.Equal(Mid(3), result.NextBefore); // 返回页最旧那条 = 下一页的排他游标
        Assert.Equal((30, 200), result.Retention);
    }

    [Fact]
    public void SecondPageExcludesTheCursorAndStopsAtTheEnd()
    {
        var history = History(103);
        var second = DeliveryHistoryPage.Read(history, 100, Mid(3), (30, 200));

        Assert.False(second.IsFailure);
        Assert.Equal(
            Enumerable.Range(0, 3).Reverse().Select(Mid),
            second.Records!.Select(r => r.MessageId));
        Assert.Null(second.NextBefore); // 已经翻到底
    }

    [Fact]
    public void ASingleItemPagePointsAtThePreviousRecord()
    {
        var result = DeliveryHistoryPage.Read(History(104), 1, null, (30, 200));

        Assert.Equal([Mid(103)], result.Records!.Select(r => r.MessageId));
        Assert.Equal(Mid(103), result.NextBefore);
    }

    [Fact]
    public void ACursorAtTheOldestEndReturnsAnEmptyPageNotAFailure()
    {
        var result = DeliveryHistoryPage.Read(History(103), 1, Mid(0), (30, 200));

        Assert.False(result.IsFailure);
        Assert.Empty(result.Records!);
        Assert.Null(result.NextBefore);
    }

    [Fact]
    public void AnUnknownCursorIsAnExplicitFailureNotAnEmptyPage()
    {
        var result = DeliveryHistoryPage.Read(History(3), 1, Mid(999), (30, 200));

        Assert.True(result.IsFailure);
        Assert.Equal("delivery_cursor_not_found", result.Code);
        Assert.Null(result.Records); // 失败分支没有 records，不是空数组
    }

    [Fact]
    public void TheReturnedPageIsACopyThatCannotMutateStoredHistory()
    {
        var history = History(3);
        var result = DeliveryHistoryPage.Read(history, 3, null, (30, 200));

        result.Records![0] = Receipt(999); // 换掉返回数组首元素
        result.Records[1] = result.Records[1] with { Prompt = "mutated" };

        Assert.Equal([Mid(0), Mid(1), Mid(2)], history.Records.Select(r => r.MessageId));
        Assert.Equal("Sent prompt 1", history.Records[1].Prompt);
    }

    [Fact]
    public void RejectsInvalidExplicitHistoryLimits()
    {
        foreach (var bad in new object?[] { 0d, -1d, 101d, 1.5d, double.NaN, double.PositiveInfinity, 9007199254740992d })
        {
            Assert.Throws<ArgumentException>(() => DeliveryHistoryPage.ValidateLimit(bad));
        }

        // 不是 number 的远端值也不接受（不默认、不强制转换）。
        foreach (var bad in new object?[] { null, "1", 1 })
        {
            Assert.Throws<ArgumentException>(() => DeliveryHistoryPage.ValidateLimit(bad));
        }
    }

    [Fact]
    public void AcceptsTheBoundaryLimits()
    {
        DeliveryHistoryPage.ValidateLimit(1d);
        DeliveryHistoryPage.ValidateLimit(100d);
    }
}
