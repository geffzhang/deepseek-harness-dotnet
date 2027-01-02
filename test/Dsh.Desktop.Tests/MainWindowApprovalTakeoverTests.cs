namespace Dsh.Desktop.Tests;

using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Dsh.Session;
using Dsh.Desktop.Host;
using Dsh.TestSupport.Fixtures;

/// <summary>
/// 审批接管卡片的视图行为（§1214）：`ask` 的待决提问把输入区换成一张可答的卡片，
/// 答案经 <see cref="IDesktopApprovalAnswers"/> 接缝对回票据。
/// </summary>
/// <remarks>
/// <para>
/// <b>判据不吃核心。</b> 接缝用假实现（票据表由判据摆好），事件经 <see cref="MainWindow.RenderEvents"/>
/// 喂进去——与上游 `ui-approval` 的分层同构：composer 接管（<c>ApprovalPanel</c>）是纯视图，
/// "提问怎么来、答案怎么结算"已经由 `Dsh.Desktop.Host.Tests` 的 T3325–T3327 判过。
/// </para>
/// <para>
/// <b>文案逐字抄上游 zh 词典</b>（<c>packages/client/ui-approval/src/client/locales.ts</c>）：
/// 等待审批／工具 {toolName} 请求越权执行／拒绝／允许一次。
/// </para>
/// <para>
/// <b>§1216 扩面：</b> 多张待决并存（上游 slot 选择器同优先级后到者胜）与工具自有明细
/// （上游 conversation.approval.detail 子槽，按 callId 关联）。
/// </para>
/// </remarks>
public sealed class MainWindowApprovalTakeoverTests
{
    /// <summary>假接缝：票据表由判据摆好，答案按调用序记下来。</summary>
    private sealed class FakeAnswers : IDesktopApprovalAnswers
    {
        public List<DesktopApprovalAnswerer.PendingApproval> Tickets { get; init; } = [];
        public List<(string Id, bool Approved)> Given { get; } = [];
        public bool Accepts { get; set; } = true;

        public IReadOnlyList<DesktopApprovalAnswerer.PendingApproval> Pending => Tickets;

        public bool Answer(string id, bool approved)
        {
            if (!Accepts) return false;
            Given.Add((id, approved));
            return true;
        }
    }

    /// <summary>假明细接缝：只有登记过的 callId 给得出文案。</summary>
    private sealed class FakeDetails : IDesktopApprovalDetails
    {
        public Dictionary<string, string> Details { get; init; } = [];

        public string? DetailFor(string callId) => Details.TryGetValue(callId, out var text) ? text : null;
    }

    /// <summary>
    /// 造一支"输入区可见"的窗口：真宿主＋真 <see cref="DesktopSession"/>（构造是纯壳，不建代理），
    /// 接缝仍用假实现——事件由判据喂，不跑任何模型。
    /// </summary>
    private static async Task<MainWindow> WindowWithAsync(
        FakeAnswers? answers, FileSystemFixture fixture, FakeDetails? details = null)
    {
        var boot = await DesktopHost.StartAsync(fixture.Root, fixture.PathOf("config.json"));
        var session = new DesktopSession(boot);
        return new MainWindow(
            new DesktopStatus(fixture.Root, ["write"], Error: null), session, null, null,
            answers: answers, details: details);
    }

    [AvaloniaFact]
    public async Task T3328ThePendingApprovalTakesOverTheComposerWithReasonAndBothActions()
    {
        var answers = new FakeAnswers
        {
            Tickets = [new("ticket-1", "write", "escalate sandbox to danger-full-access: need it", null)],
        };
        using var fixture = FileSystemFixture.Create("dsh-ui-approval");
        var window = await WindowWithAsync(answers, fixture);

        window.RenderEvents([
            new DesktopTurnEvent.ApprovalPending("ticket-1", "write", "escalate sandbox to danger-full-access: need it", null),
        ]);

        var panel = window.FindControl<Border>("ApprovalPanel")!;
        var reason = window.FindControl<TextBlock>("ApprovalReason")!;
        var waiting = window.FindControl<TextBlock>("ApprovalWaitingText")!;
        var allow = window.FindControl<Button>("ApprovalAllowButton")!;
        var reject = window.FindControl<Button>("ApprovalRejectButton")!;
        var input = window.FindControl<TextBox>("Input")!;
        var send = window.FindControl<Button>("SendButton")!;
        var detail = window.FindControl<TextBlock>("ApprovalDetail")!;

        Assert.True(panel.IsVisible);
        // 文案逐字：理由进卡片正文，waiting 条与两个动作都按上游 zh 词典。
        Assert.Equal("escalate sandbox to danger-full-access: need it", reason.Text);
        Assert.Equal("等待审批", waiting.Text);
        Assert.Equal("允许一次", allow.Content);
        Assert.Equal("拒绝", reject.Content);
        // 没有关联调用（callId 缺席）：工具自有明细区不显示（上游 detail !== null 才渲染）。
        Assert.False(detail.IsVisible);
        // 接管＝输入区让位：一个还没答的审批不能跟一个可以乱发的输入框同屏。
        Assert.False(input.IsVisible);
        Assert.False(send.IsVisible);
    }

    [AvaloniaFact]
    public async Task T3329TheEscalationHeadlineTakesOverWhenTheReasonIsMissing()
    {
        var answers = new FakeAnswers
        {
            Tickets = [new("ticket-1", "write", null, null)],
        };
        using var fixture = FileSystemFixture.Create("dsh-ui-approval");
        var window = await WindowWithAsync(answers, fixture);

        window.RenderEvents([
            new DesktopTurnEvent.ApprovalPending("ticket-1", "write", "", null),
        ]);

        var reason = window.FindControl<TextBlock>("ApprovalReason")!;
        Assert.Equal("工具 write 请求越权执行", reason.Text);
    }

    [AvaloniaFact]
    public async Task T3330AllowingOnceAnswersTheTicketAndTheResolvedCardReinstatesTheComposer()
    {
        var answers = new FakeAnswers
        {
            Tickets = [new("ticket-1", "write", "needs it", null)],
        };
        using var fixture = FileSystemFixture.Create("dsh-ui-approval");
        var window = await WindowWithAsync(answers, fixture);
        window.RenderEvents([new DesktopTurnEvent.ApprovalPending("ticket-1", "write", "needs it", null)]);
        var allow = window.FindControl<Button>("ApprovalAllowButton")!;
        var reject = window.FindControl<Button>("ApprovalRejectButton")!;
        var panel = window.FindControl<Border>("ApprovalPanel")!;
        var input = window.FindControl<TextBox>("Input")!;

        allow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        // 答案按票据身份对回去；卡片进入"已应答"态，两个按钮都不可再点。
        var (id, approved) = Assert.Single(answers.Given);
        Assert.Equal("ticket-1", id);
        Assert.True(approved);
        Assert.False(allow.IsEnabled);
        Assert.False(reject.IsEnabled);
        Assert.True(panel.IsVisible);

        // 结论事件把卡片收回去：输入区按启动口径复原，按钮态也复位（下一张卡还能用）。
        window.RenderEvents([new DesktopTurnEvent.ApprovalResolved("ticket-1", "write", ApprovalOutcome.AllowedOnce)]);
        Assert.False(panel.IsVisible);
        Assert.True(input.IsVisible);
        Assert.True(allow.IsEnabled);
        Assert.True(reject.IsEnabled);
    }

    [AvaloniaFact]
    public async Task T3331TheRejectButtonAndTheApprovalShortcutsAnswerThroughTheSeam()
    {
        var rejected = new FakeAnswers
        {
            Tickets = [new("ticket-1", "write", "needs it", null)],
        };
        using var fixture = FileSystemFixture.Create("dsh-ui-approval");
        var rejectWindow = await WindowWithAsync(rejected, fixture);
        rejectWindow.RenderEvents([new DesktopTurnEvent.ApprovalPending("ticket-1", "write", "needs it", null)]);
        rejectWindow.FindControl<Button>("ApprovalRejectButton")!
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var (id, approved) = Assert.Single(rejected.Given);
        Assert.Equal("ticket-1", id);
        Assert.False(approved);

        // 键盘快捷键与上游 fixed shortcuts 同键位：Enter＝允许一次，Esc＝拒绝。
        var allowed = new FakeAnswers
        {
            Tickets = [new("ticket-2", "bash", "needs it", null)],
        };
        var allowByKeyboard = await WindowWithAsync(allowed, fixture);
        allowByKeyboard.RenderEvents([new DesktopTurnEvent.ApprovalPending("ticket-2", "bash", "needs it", null)]);
        allowByKeyboard.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "");
        Assert.Equal([("ticket-2", true)], allowed.Given);

        var denied = new FakeAnswers
        {
            Tickets = [new("ticket-3", "bash", "needs it", null)],
        };
        var denyByKeyboard = await WindowWithAsync(denied, fixture);
        denyByKeyboard.RenderEvents([new DesktopTurnEvent.ApprovalPending("ticket-3", "bash", "needs it", null)]);
        denyByKeyboard.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, "");
        Assert.Equal([("ticket-3", false)], denied.Given);
    }

    [AvaloniaFact]
    public async Task T3332ApprovalEventsLeaveTheComposerAloneWithoutALiveTicket()
    {
        // 没装应答者（老装配）：审批行只走时间线，输入区不被接管。
        using var fixture = FileSystemFixture.Create("dsh-ui-approval");
        var window = await WindowWithAsync(null, fixture);
        window.RenderEvents([new DesktopTurnEvent.ApprovalPending("ticket-x", "write", "needs it", null)]);
        Assert.False(window.FindControl<Border>("ApprovalPanel")!.IsVisible);
        Assert.True(window.FindControl<TextBox>("Input")!.IsVisible);

        // 票据不在册（早已结算/撤回的历史待决）：不摆一张答不了的卡。
        var stale = await WindowWithAsync(new FakeAnswers(), fixture);
        stale.RenderEvents([new DesktopTurnEvent.ApprovalPending("ticket-x", "write", "needs it", null)]);
        Assert.False(stale.FindControl<Border>("ApprovalPanel")!.IsVisible);
        Assert.True(stale.FindControl<TextBox>("Input")!.IsVisible);

        // 接缝拒答（票据刚被取消）：不进"已应答"态，卡片由结论事件收走。
        var refusing = new FakeAnswers { Accepts = false, Tickets = [new("ticket-4", "write", "needs it", null)] };
        var refusingWindow = await WindowWithAsync(refusing, fixture);
        refusingWindow.RenderEvents([new DesktopTurnEvent.ApprovalPending("ticket-4", "write", "needs it", null)]);
        refusingWindow.FindControl<Button>("ApprovalAllowButton")!
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(refusingWindow.FindControl<Border>("ApprovalPanel")!.IsVisible);
        Assert.True(refusingWindow.FindControl<Button>("ApprovalAllowButton")!.IsEnabled);
        Assert.Empty(refusing.Given);
    }

    [AvaloniaFact]
    public async Task T3340TwoPendingTicketsShowTheLatestAndAdvanceWhenTheWinnerResolves()
    {
        var answers = new FakeAnswers
        {
            Tickets =
            [
                new("ticket-1", "write", "first ask", null),
                new("ticket-2", "bash", "second ask", "call-2"),
            ],
        };
        using var fixture = FileSystemFixture.Create("dsh-ui-approval");
        var window = await WindowWithAsync(answers, fixture);

        // 两支待决先后到场：上游 slot 选择器同优先级后到者胜——胜者是最后登记的那支。
        window.RenderEvents([
            new DesktopTurnEvent.ApprovalPending("ticket-1", "write", "first ask", null),
            new DesktopTurnEvent.ApprovalPending("ticket-2", "bash", "second ask", "call-2"),
        ]);
        Assert.True(window.FindControl<Border>("ApprovalPanel")!.IsVisible);
        Assert.Equal("second ask", window.FindControl<TextBlock>("ApprovalReason")!.Text);

        // 胜者结算 ⇒ 亮下一张（登记序最后一支）；应答态复位（上游 key 重挂轴）。
        window.RenderEvents([new DesktopTurnEvent.ApprovalResolved("ticket-2", "bash", ApprovalOutcome.AllowedOnce)]);
        Assert.True(window.FindControl<Border>("ApprovalPanel")!.IsVisible);
        Assert.Equal("first ask", window.FindControl<TextBlock>("ApprovalReason")!.Text);
        Assert.True(window.FindControl<Button>("ApprovalAllowButton")!.IsEnabled);

        // 最后一支也结算 ⇒ 收卡、输入区复原。
        window.RenderEvents([new DesktopTurnEvent.ApprovalResolved("ticket-1", "write", ApprovalOutcome.Rejected)]);
        Assert.False(window.FindControl<Border>("ApprovalPanel")!.IsVisible);
        Assert.True(window.FindControl<TextBox>("Input")!.IsVisible);
    }

    [AvaloniaFact]
    public async Task T3341ResolvingANonWinnerLeavesTheWinnerAndItsAnsweredStateUntouched()
    {
        var answers = new FakeAnswers
        {
            Tickets =
            [
                new("ticket-1", "write", "first ask", null),
                new("ticket-2", "bash", "second ask", null),
            ],
        };
        using var fixture = FileSystemFixture.Create("dsh-ui-approval");
        var window = await WindowWithAsync(answers, fixture);
        window.RenderEvents([
            new DesktopTurnEvent.ApprovalPending("ticket-1", "write", "first ask", null),
            new DesktopTurnEvent.ApprovalPending("ticket-2", "bash", "second ask", null),
        ]);
        window.FindControl<Button>("ApprovalAllowButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(window.FindControl<Button>("ApprovalAllowButton")!.IsEnabled);

        // 非胜者（先到的那支）结算：上游快照重算仍选中后到者——卡片与"已应答"态都不动。
        window.RenderEvents([new DesktopTurnEvent.ApprovalResolved("ticket-1", "write", ApprovalOutcome.Cancelled)]);
        Assert.True(window.FindControl<Border>("ApprovalPanel")!.IsVisible);
        Assert.Equal("second ask", window.FindControl<TextBlock>("ApprovalReason")!.Text);
        Assert.False(window.FindControl<Button>("ApprovalAllowButton")!.IsEnabled);
    }

    [AvaloniaFact]
    public async Task T3342ToolOwnedDetailRendersFromTheSeamAndHidesWithoutCorrelation()
    {
        var answers = new FakeAnswers
        {
            Tickets =
            [
                new("ticket-1", "write", "needs it", "call-9"),
                new("ticket-2", "bash", "no call", null),
            ],
        };
        var details = new FakeDetails { Details = { ["call-9"] = "rm -rf ./build 请求工作区外写入" } };
        using var fixture = FileSystemFixture.Create("dsh-ui-approval");
        var window = await WindowWithAsync(answers, fixture, details);

        // 有关联调用且登记了明细：上游 detail !== null ⇒ 正文里的工具自有明细可见。
        window.RenderEvents([new DesktopTurnEvent.ApprovalPending("ticket-1", "write", "needs it", "call-9")]);
        var detail = window.FindControl<TextBlock>("ApprovalDetail")!;
        Assert.True(detail.IsVisible);
        Assert.Equal("rm -rf ./build 请求工作区外写入", detail.Text);

        // 胜者切到没有关联调用的一支：明细区收回（上游 detail === null）。
        window.RenderEvents([new DesktopTurnEvent.ApprovalPending("ticket-2", "bash", "no call", null)]);
        Assert.False(detail.IsVisible);

        // 没装明细接缝（缺省装配）：明细区不显示，卡片照常接管。
        var bare = await WindowWithAsync(answers, fixture);
        bare.RenderEvents([new DesktopTurnEvent.ApprovalPending("ticket-1", "write", "needs it", "call-9")]);
        Assert.True(bare.FindControl<Border>("ApprovalPanel")!.IsVisible);
        Assert.False(bare.FindControl<TextBlock>("ApprovalDetail")!.IsVisible);
    }

    [AvaloniaFact]
    public async Task T3343BridgeRowsWithoutTicketIdentityLeaveTheComposerAlone()
    {
        var answers = new FakeAnswers
        {
            Tickets = [new("ticket-1", "write", "needs it", null)],
        };
        using var fixture = FileSystemFixture.Create("dsh-ui-approval");
        var window = await WindowWithAsync(answers, fixture);

        // 桥接行（票据身份空串）即使工具名与在册票据相同也不接管——路由键是票据身份。
        window.RenderEvents([new DesktopTurnEvent.ApprovalPending("", "write", "needs it", null)]);
        Assert.False(window.FindControl<Border>("ApprovalPanel")!.IsVisible);
        Assert.True(window.FindControl<TextBox>("Input")!.IsVisible);

        // 无身份的结论事件同样不动卡片。
        window.RenderEvents([new DesktopTurnEvent.ApprovalResolved("", "write", ApprovalOutcome.AllowedOnce)]);
        Assert.False(window.FindControl<Border>("ApprovalPanel")!.IsVisible);
        Assert.Empty(answers.Given);
    }
}
