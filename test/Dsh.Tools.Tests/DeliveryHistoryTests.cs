using Dsh.Ai;

namespace Dsh.Tools.Tests;

/// <summary>
/// 投递历史追加裁剪判据（上游 <c>schedule/tests/delivery-history.spec.ts</c> 里 4 条直接测
/// <c>appendDelivery</c> 的纯逻辑判据 ＋ legacy/快照边界）。
/// </summary>
/// <remarks>
/// <b>⚠️ 两个标志分开钉。</b> <c>EarlierRecordsUnavailable</c> 是"可能拿不到"（legacy 也能置位、且 sticky），
/// <c>EarlierRecordsPruned</c> 是"这次 append 真的丢过"。上游专门有一条钉「legacy unavailable 不能推断成 pruned」。
/// </remarks>
public sealed class DeliveryHistoryTests
{
    private static MessageId Mid(int index) => new($"message-{index}");

    private static DeliveryReceipt Receipt(int index) => new(
        "2026-09-15T00:00:00.000Z",
        index % 2 == 0 ? "2026-09-15T00:00:01.000Z" : "2026-09-14T00:00:01.000Z",
        Mid(index));

    private static RetainedDeliveryHistory Stored(params DeliveryRecord[] records) =>
        new(records, EarlierRecordsUnavailable: false);

    private static DeliveryRecord[] Records(DeliveryAppendResult result) =>
        [.. result.DeliveryHistory.Records];

    [Fact]
    public void RetainsTheConfiguredWindowAndCapWhenAnAcknowledgmentIsAppended()
    {
        var task = Stored(
            new(Receipt(1).ScheduledAt, Receipt(1).DeliveredAt, Mid(1)),
            new(Receipt(2).ScheduledAt, Receipt(2).DeliveredAt, Mid(2)));
        var appended = DeliveryHistory.Append("Current task prompt", null, task, Receipt(3), (30, 200));

        Assert.Equal([Mid(1), Mid(2), Mid(3)], Records(appended).Select(r => r.MessageId));
        Assert.False(appended.DeliveryHistory.EarlierRecordsUnavailable);
        Assert.False(appended.DeliveryHistory.EarlierRecordsPruned);
        Assert.Equal(Receipt(3), appended.LastDelivery);
    }

    [Fact]
    public void DoesNotInferPruningFromLegacyUnavailability()
    {
        var task = new RetainedDeliveryHistory(
            [new(Receipt(1).ScheduledAt, Receipt(1).DeliveredAt, Mid(1))],
            EarlierRecordsUnavailable: true);
        var appended = DeliveryHistory.Append("x", null, task, Receipt(2), (30, 200));

        Assert.True(appended.DeliveryHistory.EarlierRecordsUnavailable);
        Assert.False(appended.DeliveryHistory.EarlierRecordsPruned); // legacy 的 unavailable ≠ 真丢过
    }

    [Fact]
    public void DropsTheOldestRecordsPastTheCapAndMarksEarlierRecordsUnavailable()
    {
        var task = Stored(
            new(Receipt(1).ScheduledAt, Receipt(1).DeliveredAt, Mid(1)),
            new(Receipt(2).ScheduledAt, Receipt(2).DeliveredAt, Mid(2)));
        var appended = DeliveryHistory.Append("x", null, task, Receipt(3), (30, 2));

        Assert.Equal([Mid(2), Mid(3)], Records(appended).Select(r => r.MessageId));
        Assert.True(appended.DeliveryHistory.EarlierRecordsUnavailable);
        Assert.True(appended.DeliveryHistory.EarlierRecordsPruned);
    }

    [Fact]
    public void DropsRecordsOutsideTheDayWindowAndKeepsTheFlagOnceSet()
    {
        var fresh = Receipt(9) with { DeliveredAt = "2026-09-16T00:00:00.000Z" };
        var task = Stored(
            new(Receipt(1).ScheduledAt, Receipt(1).DeliveredAt, Mid(1)),
            new(Receipt(2).ScheduledAt, Receipt(2).DeliveredAt, Mid(2)));
        var appended = DeliveryHistory.Append("x", null, task, fresh, (1, 200));

        // 从 2026-09-16 回推一天：receipt(1) 的 09-14 越界，receipt(2) 的 09-15 保留。
        Assert.Equal([Mid(2), Mid(9)], Records(appended).Select(r => r.MessageId));
        Assert.True(appended.DeliveryHistory.EarlierRecordsUnavailable);
        Assert.True(appended.DeliveryHistory.EarlierRecordsPruned);

        // 标志一旦置位就不再清，即使下一轮的窗口很宽。
        var retained = appended.DeliveryHistory;
        var already = new RetainedDeliveryHistory(
            retained.Records, retained.EarlierRecordsUnavailable, retained.EarlierRecordsPruned);
        var again = DeliveryHistory.Append("x", null, already, fresh with { MessageId = Mid(10) }, (30, 200));
        Assert.True(again.DeliveryHistory.EarlierRecordsPruned);
    }

    [Fact]
    public void AMissingHistoryFallsBackToTheSingleLegacyReceipt()
    {
        // 只有 lastDelivery、没有 deliveryHistory 的旧任务：从单条 legacy 起步。
        var legacy = Receipt(7);
        var appended = DeliveryHistory.Append("x", legacy, null, Receipt(8), (30, 200));

        Assert.Equal([Mid(7), Mid(8)], Records(appended).Select(r => r.MessageId));
        // legacy 推导出的历史本来就可能不完整 ⇒ unavailable 为真，但 pruned 不能凭空置位。
        Assert.True(appended.DeliveryHistory.EarlierRecordsUnavailable);
        Assert.False(appended.DeliveryHistory.EarlierRecordsPruned);
    }

    [Fact]
    public void TheAppendedRecordCarriesTheCurrentTaskPromptNotAnOldSnapshot()
    {
        var old = new DeliveryRecord(
            Receipt(1).ScheduledAt, Receipt(1).DeliveredAt, Mid(1), "old sent prompt");
        var appended = DeliveryHistory.Append("current task prompt", null, Stored(old), Receipt(2), (30, 200));

        Assert.Equal("old sent prompt", Records(appended)[0].Prompt); // 旧快照不变
        Assert.Equal("current task prompt", Records(appended)[1].Prompt); // 新记录用当前 prompt
    }

    [Fact]
    public void AnEmptyTaskHasNoLegacyReceiptToReconstruct()
    {
        var appended = DeliveryHistory.Append("x", null, null, Receipt(1), (30, 200));
        Assert.Equal([Mid(1)], Records(appended).Select(r => r.MessageId));
        Assert.False(appended.DeliveryHistory.EarlierRecordsPruned);
    }
}
