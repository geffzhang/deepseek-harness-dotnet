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


/// <summary>一页保存投递（newest-first），或一次非变更的查询失败。</summary>
/// <remarks>
/// <b>⚠️ 成功与失败是联合的两个分支，不是一个「空页」。</b> 游标找不到是
/// <c>delivery_cursor_not_found</c>，与「查到了但是空页」不同——后者是合法结果（比如
/// 游标正好是最旧那条、之前没有更多），前者是错误输入。合成一个「空 records」会让
/// 调用方把拼错的游标当成正常翻页。
/// </remarks>
public sealed record DeliveryPageResult
{
    /// <summary>失败码；成功时为 <see langword="null"/>。</summary>
    public string? Code { get; init; }

    /// <summary>返回的记录（newest-first）；失败时为 <see langword="null"/>。</summary>
    public DeliveryRecord[]? Records { get; init; }

    /// <summary>更早记录是否可能拿不到。</summary>
    public bool EarlierRecordsUnavailable { get; init; }

    /// <summary>是否真的因裁剪丢过记录。</summary>
    public bool EarlierRecordsPruned { get; init; }

    /// <summary>当前保留策略。</summary>
    public (int Days, int Records)? Retention { get; init; }

    /// <summary>继续往前翻的排他游标；前面没有更多记录时省略。</summary>
    public MessageId? NextBefore { get; init; }

    /// <summary>这是不是一次失败查询。</summary>
    public bool IsFailure => Code is not null;

    /// <summary>构造一个游标未找到的失败结果。</summary>
    public static DeliveryPageResult CursorNotFound() => new() { Code = "delivery_cursor_not_found" };
}

/// <summary>
/// 保存投递的分页读取（上游 <c>schedule/src/delivery-history.ts</c> 的
/// <c>deliveryHistoryPage</c> ＋ service 层的 limit 校验）。
/// </summary>
/// <remarks>
/// <b>⚠️ 按追加顺序分页、返回时反转，不看 deliveredAt 时钟。</b> 上游那条判据专门覆盖
/// "clock rollback"——投递的墙上时钟可能倒退，但追加顺序才是模型看到的历史顺序。
/// 按时间戳排序会把后到的旧时钟记录排到前面，模型读到的历史就反了。
/// <para>
/// <b>⚠️ <c>before</c> 是排他游标。</b> 从游标所在位置往前取 limit 条，不含游标本身；
/// 游标找不到就是失败结果而不是「从头开始」。
/// </para>
/// <para>
/// <b>⚠️ <c>nextBefore</c> 只在前面还有更早记录时给。</b> 取返回页最旧那条作为下一次的
/// 排他游标；若起始位置已经是 0（没有更早记录）就不给，让调用方知道翻到底了。
/// </para>
/// </remarks>
public static partial class DeliveryHistoryPage
{
    /// <summary>校验远端的显式 limit（1–100 的正整数安全整数）。</summary>
    /// <param name="limit">远端给的页大小（object，避免强类型把非法值在构造时吞掉）。</param>
    /// <exception cref="ArgumentException">limit 非法。</exception>
    public static void ValidateLimit(object? limit)
    {
        if (limit is not double number
            || !double.IsFinite(number)
            || number != Math.Floor(number)
            || number < 1
            || number > 100)
        {
            throw new ArgumentException("invalid_rule: history limit must be a safe integer from 1 through 100");
        }
    }

    /// <summary>读取一页。</summary>
    /// <param name="history">当前保存的历史（旧→新）。</param>
    /// <param name="limit">页大小（已校验）。</param>
    /// <param name="before">排他游标；<see langword="null"/> 表示从最新一端开始。</param>
    /// <param name="retention">当前保留策略，原样回给调用方。</param>
    /// <returns>一页记录或游标未找到。</returns>
    public static DeliveryPageResult Read(
        RetainedDeliveryHistory history,
        int limit,
        MessageId? before,
        (int Days, int Records) retention)
    {
        var end = before is null
            ? history.Records.Count
            : IndexOf(history.Records, before.Value);
        if (end < 0)
        {
            return DeliveryPageResult.CursorNotFound();
        }

        var start = Math.Max(0, end - limit);
        // 重建对象而不是直接给引用：调用方改返回页不影响保存的历史。
        var page = history.Records
            .Skip(start)
            .Take(end - start)
            .Reverse()
            .Select(record => new DeliveryRecord(
                record.ScheduledAt, record.DeliveredAt, record.MessageId, record.Prompt))
            .ToArray();
        var oldest = page.Length == 0 ? (MessageId?)null : page[^1].MessageId;

        return new DeliveryPageResult
        {
            Records = page,
            EarlierRecordsUnavailable = history.EarlierRecordsUnavailable,
            EarlierRecordsPruned = history.EarlierRecordsPruned,
            Retention = retention,
            NextBefore = oldest is not null && start > 0 ? oldest : null,
        };
    }

    private static int IndexOf(IReadOnlyList<DeliveryRecord> records, MessageId cursor)
    {
        for (var i = 0; i < records.Count; i += 1)
        {
            if (records[i].MessageId == cursor)
            {
                return i;
            }
        }

        return -1;
    }
}
