namespace Dsh.Desktop.Host.Tests;

using Dsh.Sandbox;
using Dsh.Session;

/// <summary>
/// 审批桥（`C402`）：一次提问在时间线上留下**待决对象**与**结论**两支，且不吞决定。
/// </summary>
public sealed class DesktopApprovalBridgeTests
{
    [Fact]
    public async Task T2389TheBridgeEmitsPendingThenResolvedAndPassesTheOutcomeThrough()
    {
        var feed = new DesktopApprovalFeed();
        var events = new List<DesktopTurnEvent>();
        using var subscription = feed.Subscribe(events.Add);

        var bridge = new DesktopApprovalBridge(
            new FixedApprover(ApprovalOutcome.AllowedOnce), feed);
        var ask = new EscalationAsk
        {
            Agent = "agent",
            ToolName = "write",
            CallId = null,
            Reason = "escalate sandbox to danger-full-access: need it",
            DisplayReason = new EscalationDisplayReason { En = "en", Zh = "zh" },
        };

        var outcome = await bridge.AskAsync(ask);

        Assert.Equal(ApprovalOutcome.AllowedOnce, outcome);
        Assert.Equal(2, events.Count);

        // union 的运行时类型是外层，只能按模式取事例。
        if (events[0] is not DesktopTurnEvent.ApprovalPending pending)
        {
            throw new InvalidOperationException($"第一支应为待决对象，实际 {events[0]}");
        }

        Assert.Equal("write", pending.ToolName);
        Assert.Equal(ask.Reason, pending.Reason);

        if (events[1] is not DesktopTurnEvent.ApprovalResolved resolved)
        {
            throw new InvalidOperationException($"第二支应为结论，实际 {events[1]}");
        }

        Assert.Equal(ApprovalOutcome.AllowedOnce, resolved.Outcome);

        // 退订之后不再收到——留着它会让下一轮时间线混进上一轮的审批。
        subscription.Dispose();
        await bridge.AskAsync(ask);
        Assert.Equal(2, events.Count);
    }

    [Fact]
    public async Task T2390WithoutAnInnerChannelTheBridgeStillShowsUnavailable()
    {
        var feed = new DesktopApprovalFeed();
        var events = new List<DesktopTurnEvent>();
        using var subscription = feed.Subscribe(events.Add);
        var bridge = new DesktopApprovalBridge(null, feed);

        var outcome = await bridge.AskAsync(new EscalationAsk
        {
            Agent = "agent",
            ToolName = "write",
            CallId = null,
            Reason = "need it",
            DisplayReason = new EscalationDisplayReason { En = "en", Zh = "zh" },
        });

        // ⚠️ **不装替身审批者**：没有通道时给 Unavailable，让 L4 明确失败关闭。
        Assert.Equal(ApprovalOutcome.Unavailable, outcome);
        Assert.Equal(2, events.Count);
        Assert.True(events[1] is DesktopTurnEvent.ApprovalResolved
        {
            Outcome: ApprovalOutcome.Unavailable,
        });
    }

    private sealed class FixedApprover(ApprovalOutcome outcome) : IEscalationApprover
    {
        public Task<ApprovalOutcome> AskAsync(EscalationAsk ask) => Task.FromResult(outcome);
    }
}
