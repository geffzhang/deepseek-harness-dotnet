using Dsh.Ai;

namespace Dsh.Tools;

/// <summary>一次成功投递的确认（上游 <c>ScheduleDeliveryReceipt</c>）。</summary>
/// <param name="ScheduledAt">发生点的规范 UTC 时刻。</param>
/// <param name="DeliveredAt">Session 持久化确认之后的 UTC 采样时刻。</param>
/// <param name="MessageId">投递消息身份。</param>
public sealed record DeliveryReceipt(string ScheduledAt, string DeliveredAt, MessageId MessageId);

/// <summary>带原始发送 prompt 的已存投递（上游 <c>ScheduleDeliveryRecord</c>）。</summary>
/// <param name="ScheduledAt">发生点 UTC。</param>
/// <param name="DeliveredAt">投递确认 UTC。</param>
/// <param name="MessageId">消息身份。</param>
/// <param name="Prompt">本仓发送时的 prompt 快照；legacy 投递没有。</param>
public sealed record DeliveryRecord(
    string ScheduledAt,
    string DeliveredAt,
    MessageId MessageId,
    string? Prompt = null);

/// <summary>已保留的投递历史与「更早记录是否可能缺失」的两个标志。</summary>
/// <param name="Records">按追加顺序（旧→新）排列的记录。</param>
/// <param name="EarlierRecordsUnavailable">更早的记录是否可能拿不到。</param>
/// <param name="EarlierRecordsPruned">是否真的因为本次裁剪丢过记录。</param>
public sealed record RetainedDeliveryHistory(
    IReadOnlyList<DeliveryRecord> Records,
    bool EarlierRecordsUnavailable,
    bool EarlierRecordsPruned = false);

/// <summary>追加一次投递后的完整写入面（上游 <c>appendDelivery</c> 的返回）。</summary>
/// <param name="LastDelivery">新确认。</param>
/// <param name="DeliveryHistory">裁剪后的历史。</param>
public sealed record DeliveryAppendResult(
    DeliveryReceipt LastDelivery,
    RetainedDeliveryHistory DeliveryHistory);

/// <summary>
/// 投递历史的保留窗口裁剪（上游 <c>schedule/src/delivery-history.ts</c> 的
/// <c>appendDelivery</c>）。
/// </summary>
/// <remarks>
/// <b>⚠️ 这是唯一的写入路径，裁剪必须在这里做。</b> 上游注释写明 domain 每次写入都发布
/// 一份 whole-unit 文档；无界数组会让每次确认都把文档撑大，而读路径自己**没有**上界
/// （超 schema 限制的文档会拒绝打开）。所以窗口与条数上限在追加时一次收口。
/// <para>
/// <b>⚠️ 两个标志不是同一件事。</b> <c>EarlierRecordsUnavailable</c> 是"可能拿不到"
/// （legacy 数据也可能置位、且一旦置位就不清）；<c>EarlierRecordsPruned</c> 是
/// "真的因为 **append 裁剪** 丢过"。**legacy 的 unavailable 不能推断成 pruned**——
/// 那会把从未丢过记录的历史说成丢过，模型据此给出的诊断完全不同。
/// </para>
/// <para>
/// <b>⚠️ 历史里的 prompt 是快照，新确认的 prompt 从当前任务取。</b> 每条记录保留
/// 发送当时的 prompt，不能被任务后来改过的 prompt 覆盖。
/// </para>
/// </remarks>
public static class DeliveryHistory
{
    private const long DayMs = 86_400_000L;

    /// <summary>追加一条确认，按配置窗口与条数上限裁剪后返回要一起写入的两块数据。</summary>
    /// <param name="taskPrompt">当前任务的 prompt（写进这条新记录）。</param>
    /// <param name="lastDelivery">旧的最后一条确认（legacy 形状，可能没有历史）。</param>
    /// <param name="history">已存历史；<see langword="null"/> 表示只有 legacy 单条。</param>
    /// <param name="receipt">本次确认。</param>
    /// <param name="bounds">保留窗口（天）与条数上限。</param>
    /// <returns>新确认与裁剪后的历史。</returns>
    public static DeliveryAppendResult Append(
        string taskPrompt,
        DeliveryReceipt? lastDelivery,
        RetainedDeliveryHistory? history,
        DeliveryReceipt receipt,
        (int Days, int Records) bounds)
    {
        var effective = history ?? new RetainedDeliveryHistory(
            lastDelivery is null
                ? []
                : [new DeliveryRecord(lastDelivery.ScheduledAt, lastDelivery.DeliveredAt, lastDelivery.MessageId)],
            EarlierRecordsUnavailable: true);

        var appended = new List<DeliveryRecord>(effective.Records)
        {
            new(receipt.ScheduledAt, receipt.DeliveredAt, receipt.MessageId, taskPrompt),
        };

        var floor = ParseMs(receipt.DeliveredAt) - bounds.Days * DayMs;
        var retained = appended
            .Where(record => ParseMs(record.DeliveredAt) >= floor)
            .Skip(Math.Max(0, appended.Count - bounds.Records))
            .ToArray();
        var prunedByThisAppend = retained.Length != appended.Count;

        return new DeliveryAppendResult(
            receipt,
            new RetainedDeliveryHistory(
                retained,
                effective.EarlierRecordsUnavailable || prunedByThisAppend,
                effective.EarlierRecordsPruned || prunedByThisAppend));
    }

    private static long ParseMs(string iso) => DateTimeOffset.Parse(
        iso,
        System.Globalization.CultureInfo.InvariantCulture,
        System.Globalization.DateTimeStyles.AdjustToUniversal).ToUnixTimeMilliseconds();
}
