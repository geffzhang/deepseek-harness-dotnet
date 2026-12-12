namespace Dsh.Desktop.Host;

using Dsh.Tools;

/// <summary>时间线行的语义类别；host 不用知道 Avalonia 控件。</summary>
public enum DesktopTimelineRowKind
{
    User,
    Step,
    Stream,
    Call,
    Result,
    Approval,
    ApprovalResult,
    Done,
    Canceled,
    Failed,
}

/// <summary>向视图发出的一次行变更。</summary>
public enum DesktopTimelineMutationKind
{
    Append,
    UpdateText,
}

/// <summary>一条可显示的时间线行。</summary>
/// <param name="Sequence">产生该行的事件序号；流式行保留首条增量的序号。</param>
/// <param name="Text">已经格式化好的界面文案。</param>
/// <param name="Kind">行类别。</param>
/// <param name="Card">工具结果卡片；只有结果行会带它，视图据此取终端输出。</param>
public sealed record DesktopTimelineRow(
    long Sequence,
    string Text,
    DesktopTimelineRowKind Kind,
    ToolResultView? Card = null);

/// <summary>增量变更；Append 时 RowIndex 是新行下标，UpdateText 时指向已有流式行。</summary>
public sealed record DesktopTimelineMutation(
    DesktopTimelineMutationKind Kind,
    int RowIndex,
    DesktopTimelineRow Row);

/// <summary>
/// 把桌面事件投成可显示行与增量变更的纯规则：连续的 TextDelta 合并到同一行，
/// 其它事件先收束流式行再追加。视图只需要按下标追加或改文本。
/// </summary>
public sealed class DesktopTimelineProjector
{
    private readonly List<DesktopTimelineRow> _rows = [];
    private int _streamIndex = -1;

    /// <summary>当前行快照。</summary>
    public IReadOnlyList<DesktopTimelineRow> Rows => _rows.ToArray();

    /// <summary> projector 认为仍可继续追加文本的流式行下标；收束后为 -1。</summary>
    public int StreamIndex => _streamIndex;

    /// <summary>一次投影一支无序号事件（序号按 0 记录）。</summary>
    public IReadOnlyList<DesktopTimelineMutation> Apply(DesktopTurnEvent evt) =>
        Apply(new DesktopStreamEvent(0, evt));

    /// <summary>一次投影一支带序号事件。</summary>
    public IReadOnlyList<DesktopTimelineMutation> Apply(DesktopStreamEvent envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);

        if (envelope.Event is DesktopTurnEvent.TextDelta delta)
        {
            if (_streamIndex < 0)
            {
                var row = new DesktopTimelineRow(envelope.Sequence, "模型：" + delta.Text, DesktopTimelineRowKind.Stream);
                _rows.Add(row);
                _streamIndex = _rows.Count - 1;
                return [new DesktopTimelineMutation(DesktopTimelineMutationKind.Append, _streamIndex, row)];
            }

            var current = _rows[_streamIndex];
            var updated = current with { Text = current.Text + delta.Text };
            _rows[_streamIndex] = updated;
            return [new DesktopTimelineMutation(DesktopTimelineMutationKind.UpdateText, _streamIndex, updated)];
        }

        _streamIndex = -1;
        var appended = new DesktopTimelineRow(
            envelope.Sequence,
            Describe(envelope.Event),
            KindOf(envelope.Event),
            CardOf(envelope.Event));
        _rows.Add(appended);
        return [new DesktopTimelineMutation(DesktopTimelineMutationKind.Append, _rows.Count - 1, appended)];
    }

    /// <summary>清空行与流式游标，供切换会话后重放历史。</summary>
    public void Reset()
    {
        _rows.Clear();
        _streamIndex = -1;
    }

    /// <summary>把一支事件投成单行（TextDelta 也只投影自身文本）。</summary>
    public static DesktopTimelineRow RowFor(DesktopStreamEvent envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        return new DesktopTimelineRow(
            envelope.Sequence, Describe(envelope.Event), KindOf(envelope.Event), CardOf(envelope.Event));
    }

    /// <summary>一次投完整支序列，返回最终行快照。</summary>
    public static IReadOnlyList<DesktopTimelineRow> Project(IEnumerable<DesktopStreamEvent> events)
    {
        ArgumentNullException.ThrowIfNull(events);
        var projector = new DesktopTimelineProjector();
        foreach (var envelope in events) projector.Apply(envelope);
        return projector.Rows;
    }

    /// <summary>事件的固定界面文案。</summary>
    public static string Describe(DesktopTurnEvent evt) => evt switch
    {
        DesktopTurnEvent.UserText user => "你：" + user.Text,
        DesktopTurnEvent.StreamStarted started =>
            $"开始（回合 {started.Turn}／步 {started.Step}）",
        DesktopTurnEvent.TextDelta delta => "模型：" + delta.Text,
        DesktopTurnEvent.ToolCall call => "调用 " + call.Name,
        DesktopTurnEvent.ToolResult result => Describe(result),
        DesktopTurnEvent.ApprovalPending pending =>
            $"待决：{pending.ToolName} — {pending.Reason}（允许 / 拒绝）",
        DesktopTurnEvent.ApprovalResolved resolved =>
            $"审批：{resolved.ToolName} → {resolved.Outcome}",
        DesktopTurnEvent.Completed => "完成",
        DesktopTurnEvent.Canceled => "已取消",
        DesktopTurnEvent.Failed failed => $"失败（{failed.Type}）：{failed.Message}",
        _ => throw new ArgumentOutOfRangeException(nameof(evt)),
    };

    /// <summary>事件的固定行类别。</summary>
    public static DesktopTimelineRowKind KindOf(DesktopTurnEvent evt) => evt switch
    {
        DesktopTurnEvent.UserText => DesktopTimelineRowKind.User,
        DesktopTurnEvent.StreamStarted => DesktopTimelineRowKind.Step,
        DesktopTurnEvent.TextDelta => DesktopTimelineRowKind.Stream,
        DesktopTurnEvent.ToolCall => DesktopTimelineRowKind.Call,
        DesktopTurnEvent.ToolResult => DesktopTimelineRowKind.Result,
        DesktopTurnEvent.ApprovalPending => DesktopTimelineRowKind.Approval,
        DesktopTurnEvent.ApprovalResolved => DesktopTimelineRowKind.ApprovalResult,
        DesktopTurnEvent.Completed => DesktopTimelineRowKind.Done,
        DesktopTurnEvent.Canceled => DesktopTimelineRowKind.Canceled,
        DesktopTurnEvent.Failed => DesktopTimelineRowKind.Failed,
        _ => throw new ArgumentOutOfRangeException(nameof(evt)),
    };

    private static ToolResultView? CardOf(DesktopTurnEvent evt) =>
        evt is DesktopTurnEvent.ToolResult result ? result.Card : null;

    private static string Describe(DesktopTurnEvent.ToolResult result)
    {
        if (result.Card is ToolResultView.ReadCard read)
        {
            return $"读取 {read.Path}（{read.TotalLines} 行）";
        }

        return result.Name + " 的结果";
    }
}
