namespace Dsh.Desktop.Host;

using Dsh.Ai;
using Dsh.Approval;
using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Session;

/// <summary>
/// 审批答案接缝（§1214）：视图层不认识 <c>Context</c>，只按这一个面把人对回待决票据。
/// </summary>
/// <remarks>
/// <b>接缝刻意只有两个成员。</b> 视图要的是"现在有哪些待决"与"给出答案"两件事——
/// 票据的登记、信号竞速、结算扇出都是宿主侧的事，不进接缝（`C399` 的"UI 只认识值"同一条纪律）。
/// </remarks>
public interface IDesktopApprovalAnswers
{
    /// <summary>此刻还没结算的票据（快照）。</summary>
    IReadOnlyList<DesktopApprovalAnswerer.PendingApproval> Pending { get; }

    /// <summary>给出一条票据的答案；票据不存在或已结算时返回 <see langword="false"/>。</summary>
    bool Answer(string id, bool approved);
}

/// <summary>
/// 桌面宿主的审批应答者（§1213）：把 <c>approval/request</c> 的提问转成待决票据，
/// 等桌面 UI（或判据）经 <see cref="Answer"/> 给出答案。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么应答者返回 <see cref="Task{TResult}"/> 而不是当场给结局。</b> 审批服务的瀑布链
/// （<see cref="ApprovalService.RequestEvent"/>）同步派发、事后 <c>Settle</c>——监听器返回一个
/// <see cref="Task{ApprovalOutcome}"/> 是合法的应答形态：提问立刻挂起，UI 想好多久就等多久，
/// <c>ask</c> 不再因为"没人应答"而立刻失败关闭（§1211 装上 <c>approval</c> 后的缺口就在这一格）。
/// </para>
/// <para>
/// <b>票据的生命周期有三条出口，都收口到同一次结算。</b> 答案（<see cref="Answer"/>）、
/// 取消信号（撤销提问 ⇒ <see cref="ApprovalOutcome.Cancelled"/>，与审批服务自己的
/// 信号竞速互为冗余，但票据必须撤下否则泄漏）、宿主卸载（<see cref="Dispose"/>）。
/// 第二次应答与未知票据都返回 <see langword="false"/>——答案只能给一次。
/// </para>
/// </remarks>
public sealed class DesktopApprovalAnswerer : IDisposable, IDesktopApprovalAnswers
{
    /// <summary>应答者的服务名（视图层按它取答案接缝）。</summary>
    public const string ServiceName = "desktopApprovalAnswerer";

    /// <summary>一条待决票据：身份、被提问的工具、人读原因与关联的工具调用（上游 detail slot 的关联键）。</summary>
    public sealed record PendingApproval(string Id, string ToolName, string? Reason, string? CallId);

    private readonly DesktopApprovalFeed _feed;
    private readonly IEffectHandle _handle;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, (string ToolName, string? Reason, string? CallId, TaskCompletionSource<ApprovalOutcome> Settled)> _pending =
        new(StringComparer.Ordinal);

    /// <summary>装载应答者：挂 <c>approval/request</c> 监听器并把自己 Provide 成服务。</summary>
    public DesktopApprovalAnswerer(Context ctx, DesktopApprovalFeed feed)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(feed);
        _feed = feed;
        _handle = ctx.On(ApprovalService.RequestEvent, args =>
        {
            var request = (ApprovalRequest)args[0]!;
            var id = Guid.NewGuid().ToString("D");
            var settled = new TaskCompletionSource<ApprovalOutcome>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_gate)
            {
                _pending[id] = (request.ToolName, request.Reason, CallIdText(request.CallId), settled);
            }

            // 待决卡片走既有小扇出：审批发生在工具执行之前，视图要先看得到"问过人"。
            // 票据身份进事件（§1216）：多张待决并存时，视图按它把答案与结论对回某一张。
            _feed.Emit(new DesktopTurnEvent.ApprovalPending(
                id, request.ToolName, request.Reason ?? "", CallIdText(request.CallId)));
            if (request.Signal is { } signal)
            {
                // 取消等于撤回提问：票据撤下并按 Cancelled 结算，晚到的答案落空。
                _ = signal.Token.Register(() => Retire(id, ApprovalOutcome.Cancelled));
            }

            return settled.Task;
        });
        _ = ctx.Provide(ServiceName, this);
    }

    /// <summary>工具调用标识进视图事件的形状（缺席或空 id 都归一成 <see langword="null"/>）。</summary>
    private static string? CallIdText(ToolCallId? callId) =>
        callId is { } call && !call.IsEmpty ? call.Value : null;

    /// <summary>此刻还没结算的票据（快照；登记序，视图层用它把答案对回某一张待决卡片）。</summary>
    public IReadOnlyList<PendingApproval> Pending
    {
        get
        {
            lock (_gate)
            {
                return [.. _pending.Select(pair =>
                    new PendingApproval(pair.Key, pair.Value.ToolName, pair.Value.Reason, pair.Value.CallId))];
            }
        }
    }

    /// <summary>给出一条票据的答案；票据不存在或已结算时返回 <see langword="false"/>（答案只能给一次）。</summary>
    public bool Answer(string id, bool approved)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        return Retire(id, approved ? ApprovalOutcome.AllowedOnce : ApprovalOutcome.Rejected);
    }

    /// <summary>撤下一条票据并按给定结局结算；发结论卡片。票据不在（已结算/未知）时不动。</summary>
    private bool Retire(string id, ApprovalOutcome outcome)
    {
        string toolName;
        lock (_gate)
        {
            if (!_pending.Remove(id, out var found))
            {
                return false;
            }

            toolName = found.ToolName;
            _ = found.Settled.TrySetResult(outcome);
        }

        _feed.Emit(new DesktopTurnEvent.ApprovalResolved(id, toolName, outcome));
        return true;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _handle.Dispose();
        List<(string Id, string ToolName)> dangling;
        lock (_gate)
        {
            dangling = [.. _pending.Select(pair => (pair.Key, pair.Value.ToolName))];
            _pending.Clear();
        }

        // 宿主卸载时还挂着的提问按取消收口，不留没人答的悬空任务。
        foreach (var (id, toolName) in dangling)
        {
            _feed.Emit(new DesktopTurnEvent.ApprovalResolved(id, toolName, ApprovalOutcome.Cancelled));
        }
    }
}
