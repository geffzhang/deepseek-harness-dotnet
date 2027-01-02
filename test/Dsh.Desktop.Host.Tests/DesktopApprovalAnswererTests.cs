namespace Dsh.Desktop.Host.Tests;

using Dsh.Ai;
using Dsh.AgentLoop;
using Dsh.Approval;
using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Session;
using Dsh.TestSupport.Fixtures;
using Dsh.Tools;

/// <summary>
/// 桌面宿主的**审批应答者**（§1213）：`approval/request` 的提问转成待决票据，
/// 答案、取消、重复应答三条出口都收口到同一次结算。
/// </summary>
/// <remarks>
/// <para>
/// <b>判据走真宿主、真代理、真审批缝。</b> §1211 把 `approval`（缺省 `ask`）装进出货组合之后，
/// "要问人"的提问原本无人应答（失败关闭）；§1213 的应答者把它变成一张挂在 UI 侧的待决票据。
/// 判据经 <see cref="IToolApprovalSeam"/> 提问——与工具层（<see cref="ToolRuntime"/>）同一条入口，
/// 回合门（`turn/start` 未关）由审批服务自己把守，所以每条判据先开回合。
/// </para>
/// <para>
/// <b>待决卡片经 <see cref="DesktopApprovalFeed"/> 既有小扇出（`C402`）走。</b> 视图先看到
/// "问过人"，再看到结论；票据快照（<see cref="DesktopApprovalAnswerer.Pending"/>）负责把答案
/// 对回某一张卡片。答案只能给一次：已结算与未知身份都返回 <see langword="false"/>。
/// </para>
/// </remarks>
public sealed class DesktopApprovalAnswererTests
{
    /// <summary>开宿主、建代理、开一个回合——审批服务的回合门要求日志停在未关的 `turn/start` 上。</summary>
    private static async Task<(DesktopBootResult Boot, IAgent Subject)> BootWithOpenTurnAsync(
        FileSystemFixture fixture)
    {
        var boot = await DesktopHost.StartAsync(fixture.Root, fixture.PathOf("config.json"));
        var ctx = boot.Context;
        var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)
            ?? throw new InvalidOperationException("the agent registry is not mounted");
        var created = await agents.CreateAsync(ctx, new() { SessionId = new SessionId("approval-answer") });
        created.Agent.Session.Append(new TurnStartEvent(1));
        return (boot, created.Agent);
    }

    /// <summary>取出货组合里的应答者与审批缝。</summary>
    private static (DesktopApprovalAnswerer Answerer, IToolApprovalSeam Seam) AnswererAndSeam(Context ctx)
    {
        var answerer = ctx.Get<DesktopApprovalAnswerer>(DesktopApprovalAnswerer.ServiceName)
            ?? throw new InvalidOperationException("the approval answerer is not mounted");
        var seam = ctx.Get<IToolApprovalSeam>(ToolRuntime.ApprovalServiceName)
            ?? throw new InvalidOperationException("the approval seam is not mounted");
        return (answerer, seam);
    }

    /// <summary>带看门狗的等待：30 秒不结算就判失败，不让挂起的票据把判据吊死。</summary>
    private static async Task<T> AwaitAsync<T>(Task<T> task)
    {
        _ = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(30)));
        Assert.True(task.IsCompleted, "the awaited task never settled");
        return await task;
    }

    /// <summary>订阅审批小扇出：收全部事件，并给"第一张待决卡片"单独一个信号。</summary>
    private static (List<DesktopTurnEvent> Events, TaskCompletionSource<DesktopTurnEvent.ApprovalPending> Shown, IDisposable Subscription)
        Watch(DesktopApprovalFeed feed)
    {
        var events = new List<DesktopTurnEvent>();
        var shown = new TaskCompletionSource<DesktopTurnEvent.ApprovalPending>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var subscription = feed.Subscribe(evt =>
        {
            lock (events)
            {
                events.Add(evt);
            }

            if (evt is DesktopTurnEvent.ApprovalPending pending)
            {
                _ = shown.TrySetResult(pending);
            }
        });
        return (events, shown, subscription);
    }

    private static List<DesktopTurnEvent> Snapshot(List<DesktopTurnEvent> events)
    {
        lock (events)
        {
            return [.. events];
        }
    }

    [Fact]
    public async Task T3325AnswerTurnsAPendingApprovalIntoAllowedOnce()
    {
        using var fixture = FileSystemFixture.Create("dsh-desktop");
        var (boot, subject) = await BootWithOpenTurnAsync(fixture);
        var (answerer, seam) = AnswererAndSeam(boot.Context);
        var feed = boot.Context.Get<DesktopApprovalFeed>(DesktopApprovalFeed.ApprovalFeedServiceName)
            ?? throw new InvalidOperationException("the approval feed is not mounted");
        var (events, shown, subscription) = Watch(feed);
        using var _ = subscription;

        // 经真审批缝提问（与工具层同一条入口）：ask 的提问不再立刻失败关闭，而是挂起等答案。
        var asked = AwaitAsync(seam.RequestToolApprovalAsync(subject, "write", null, "needs approval", null));

        // 待决卡片先到（审批发生在工具执行之前，视图要先看得到"问过人"）。
        var pending = await AwaitAsync(shown.Task);
        Assert.Equal("write", pending.ToolName);
        Assert.Equal("needs approval", pending.Reason);

        // 票据在册：身份非空、工具名对得上；答案经票据身份给回去。
        var ticket = Assert.Single(answerer.Pending);
        Assert.False(string.IsNullOrEmpty(ticket.Id));
        Assert.Equal("write", ticket.ToolName);
        Assert.True(answerer.Answer(ticket.Id, approved: true));

        Assert.Equal(ApprovalOutcome.AllowedOnce, await asked);
        Assert.Empty(answerer.Pending);

        // 结论卡片跟着来：同一对（Pending → Resolved），工具名与结局都落在卡上。
        var snapshot = Snapshot(events);
        Assert.Equal(2, snapshot.Count);
        if (snapshot[0] is not DesktopTurnEvent.ApprovalPending
            || snapshot[1] is not DesktopTurnEvent.ApprovalResolved resolved)
        {
            throw new InvalidOperationException(
                "the feed did not emit the pending card followed by the resolved card");
        }

        Assert.Equal("write", resolved.ToolName);
        Assert.Equal(ApprovalOutcome.AllowedOnce, resolved.Outcome);
    }

    [Fact]
    public async Task T3326RejectedAnswerSettlesOnceAndUnknownTicketsFallThrough()
    {
        using var fixture = FileSystemFixture.Create("dsh-desktop");
        var (boot, subject) = await BootWithOpenTurnAsync(fixture);
        var (answerer, seam) = AnswererAndSeam(boot.Context);
        var feed = boot.Context.Get<DesktopApprovalFeed>(DesktopApprovalFeed.ApprovalFeedServiceName)
            ?? throw new InvalidOperationException("the approval feed is not mounted");
        var (events, shown, subscription) = Watch(feed);
        using var _ = subscription;

        // 没有理由的提问：待决卡片的理由归一成空串（Reason 非空的记录形）。
        var asked = AwaitAsync(seam.RequestToolApprovalAsync(subject, "bash", null, null, null));
        var pending = await AwaitAsync(shown.Task);
        Assert.Equal("", pending.Reason);

        var ticket = Assert.Single(answerer.Pending);
        Assert.True(answerer.Answer(ticket.Id, approved: false));
        Assert.Equal(ApprovalOutcome.Rejected, await asked);

        // 答案只能给一次：已结算的票据再答、未知身份都返回 false（结算不重复、卡片不重发）。
        Assert.False(answerer.Answer(ticket.Id, approved: true));
        Assert.False(answerer.Answer("no-such-ticket", approved: true));
        Assert.Empty(answerer.Pending);

        var snapshot = Snapshot(events);
        Assert.Equal(2, snapshot.Count);
        if (snapshot[1] is not DesktopTurnEvent.ApprovalResolved resolved)
        {
            throw new InvalidOperationException("the second event is not the approval resolved card");
        }

        Assert.Equal(ApprovalOutcome.Rejected, resolved.Outcome);
    }

    [Fact]
    public async Task T3327CancellingTheRequestRetiresTheTicketAsCancelled()
    {
        using var fixture = FileSystemFixture.Create("dsh-desktop");
        var (boot, subject) = await BootWithOpenTurnAsync(fixture);
        var (answerer, seam) = AnswererAndSeam(boot.Context);
        var feed = boot.Context.Get<DesktopApprovalFeed>(DesktopApprovalFeed.ApprovalFeedServiceName)
            ?? throw new InvalidOperationException("the approval feed is not mounted");
        var (events, shown, subscription) = Watch(feed);
        using var watch = subscription;

        // 带取消信号的提问：票据在册，等答案或等撤回。
        var controller = new AbortController();
        var asked = AwaitAsync(
            seam.RequestToolApprovalAsync(subject, "write", null, "needs approval", controller.Signal));
        _ = await AwaitAsync(shown.Task);
        var ticket = Assert.Single(answerer.Pending);

        // 撤回提问：结局 Cancelled（服务侧竞速与应答者的信号出口互为冗余，同收一处），票据撤下。
        controller.Abort(new OperationCanceledException("caller canceled"));
        Assert.Equal(ApprovalOutcome.Cancelled, await asked);
        Assert.Empty(answerer.Pending);

        // 晚到的答案落空：票据已按 Cancelled 结算，不再接受第二次应答。
        Assert.False(answerer.Answer(ticket.Id, approved: true));

        var snapshot = Snapshot(events);
        Assert.Equal(2, snapshot.Count);
        if (snapshot[1] is not DesktopTurnEvent.ApprovalResolved resolved)
        {
            throw new InvalidOperationException("the second event is not the approval resolved card");
        }

        Assert.Equal(ApprovalOutcome.Cancelled, resolved.Outcome);
        Assert.Equal("write", resolved.ToolName);
    }

    [Fact]
    public async Task T3344TwoLiveTicketsKeepTheirOrderAndCarryCorrelationIntoTheCards()
    {
        using var fixture = FileSystemFixture.Create("dsh-desktop");
        var (boot, subject) = await BootWithOpenTurnAsync(fixture);
        var (answerer, seam) = AnswererAndSeam(boot.Context);
        var feed = boot.Context.Get<DesktopApprovalFeed>(DesktopApprovalFeed.ApprovalFeedServiceName)
            ?? throw new InvalidOperationException("the approval feed is not mounted");
        var (events, shown, subscription) = Watch(feed);
        using var watch = subscription;

        // 两支带关联调用与理由的提问并存：票据按登记序入册（§1216 多张待决的排序键）。
        var first = AwaitAsync(seam.RequestToolApprovalAsync(
            subject, "write", new ToolCallId("call-1"), "first ask", null));
        var firstPending = await AwaitAsync(shown.Task);
        var second = AwaitAsync(seam.RequestToolApprovalAsync(
            subject, "bash", new ToolCallId("call-2"), "second ask", null));
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (answerer.Pending.Count < 2)
        {
            Assert.True(DateTime.UtcNow < deadline, "the second pending never registered");
            await Task.Delay(50);
        }

        var snapshotTickets = answerer.Pending;
        Assert.Equal(2, snapshotTickets.Count);
        Assert.Equal(firstPending.Id, snapshotTickets[0].Id);
        Assert.Equal("write", snapshotTickets[0].ToolName);
        Assert.Equal("first ask", snapshotTickets[0].Reason);
        Assert.Equal("call-1", snapshotTickets[0].CallId);
        Assert.Equal("bash", snapshotTickets[1].ToolName);
        Assert.Equal("second ask", snapshotTickets[1].Reason);
        Assert.Equal("call-2", snapshotTickets[1].CallId);

        // 待决卡片带票据身份与关联键：多张并存时视图按它把答案与结论对回某一张。
        var pendingCards = new List<DesktopTurnEvent.ApprovalPending>();
        foreach (var entry in Snapshot(events))
        {
            if (entry is DesktopTurnEvent.ApprovalPending card)
            {
                pendingCards.Add(card);
            }
        }
        Assert.Equal(2, pendingCards.Count);
        Assert.Equal(snapshotTickets[0].Id, pendingCards[0].Id);
        Assert.Equal("call-1", pendingCards[0].CallId);
        Assert.Equal(snapshotTickets[1].Id, pendingCards[1].Id);
        Assert.Equal("call-2", pendingCards[1].CallId);

        // 只答后到的一支：只有它结算，先到的票据原样保留（多张待决互不牵连）。
        Assert.True(answerer.Answer(snapshotTickets[1].Id, approved: true));
        Assert.Equal(ApprovalOutcome.AllowedOnce, await second);
        var remaining = answerer.Pending;
        _ = Assert.Single(remaining);
        Assert.Equal(snapshotTickets[0].Id, remaining[0].Id);

        Assert.True(answerer.Answer(snapshotTickets[0].Id, approved: false));
        Assert.Equal(ApprovalOutcome.Rejected, await first);
        Assert.Empty(answerer.Pending);
    }
}
