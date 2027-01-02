namespace Dsh.Desktop.Host;

using Dsh.Ai;
using Dsh.Sandbox;
using Dsh.Session;

/// <summary>
/// 审批事件的小扇出（`C402`）：桥把"待决"与"结论"两支推给当前时间线。
/// </summary>
/// <remarks>
/// <b>它只搬值，不做决定。</b> 决定仍由 `IEscalationApprover` 给出；
/// 这一层存在的唯一理由是：审批发生在**工具执行之前**，而那个时候视图需要显示一张卡片，
/// 不能等到结果事件回来再倒推"刚才问过人"。
/// </remarks>
public sealed class DesktopApprovalFeed
{
    /// <summary>事件小扇出的服务名。</summary>
    public const string ApprovalFeedServiceName = "desktopApprovalFeed";

    private readonly object _gate = new();
    private readonly List<Action<DesktopTurnEvent>> _listeners = [];

    /// <summary>订阅；返回退订句柄。</summary>
    /// <param name="listener">收事件的委托。</param>
    /// <returns>退订句柄。</returns>
    public IDisposable Subscribe(Action<DesktopTurnEvent> listener)
    {
        ArgumentNullException.ThrowIfNull(listener);
        lock (_gate)
        {
            _listeners.Add(listener);
        }

        return new Subscription(this, listener);
    }

    /// <summary>把一支事件推给所有订阅者。</summary>
    /// <param name="evt">事件。</param>
    public void Emit(DesktopTurnEvent evt)
    {
        Action<DesktopTurnEvent>[] snapshot;
        lock (_gate)
        {
            snapshot = [.. _listeners];
        }

        foreach (var listener in snapshot)
        {
            listener(evt);
        }
    }

    private sealed class Subscription(DesktopApprovalFeed feed, Action<DesktopTurnEvent> listener) : IDisposable
    {
        public void Dispose()
        {
            lock (feed._gate)
            {
                _ = feed._listeners.Remove(listener);
            }
        }
    }
}

/// <summary>
/// 把审批通道包一层，让每一次提问都在时间线上留下待决对象与结论（`C402`）。
/// </summary>
/// <remarks>
/// <b>没有内层通道时也发两支。</b> 结论是 `Unavailable`，`EscalationRules.ApproveAsync`
/// 会据此失败关闭——界面因此看得到"问过但没人答"，而不是只看到工具最终失败。
/// </remarks>
public sealed class DesktopApprovalBridge(
    IEscalationApprover? inner,
    DesktopApprovalFeed feed) : IEscalationApprover
{
    /// <inheritdoc />
    public async Task<ApprovalOutcome> AskAsync(EscalationAsk ask)
    {
        // ⚠️ `ask` 由 L4 编排构造，类型非可空；这里不再写 ThrowIfNull（CA2264 会判成空操作）。

        // 桥接行不带票据身份（Id 空串，§1216）：它没有应答缝，视图不接管输入区，
        // 时间线里的普通一行照旧；CallId 只进时间线呈现（detail slot 是应答卡片的事）。
        feed.Emit(new DesktopTurnEvent.ApprovalPending(
            "", ask.ToolName, ask.Reason, ask.CallId is { } call && !call.IsEmpty ? call.Value : null));
        var outcome = inner is null
            ? ApprovalOutcome.Unavailable
            : await inner.AskAsync(ask).ConfigureAwait(false);
        feed.Emit(new DesktopTurnEvent.ApprovalResolved("", ask.ToolName, outcome));
        return outcome;
    }
}
