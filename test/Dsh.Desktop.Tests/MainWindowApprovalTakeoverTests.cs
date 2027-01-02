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

    /// <summary>
    /// 造一支"输入区可见"的窗口：真宿主＋真 <see cref="DesktopSession"/>（构造是纯壳，不建代理），
    /// 接缝仍用假实现——事件由判据喂，不跑任何模型。
    /// </summary>
    private static async Task<MainWindow> WindowWithAsync(FakeAnswers? answers, FileSystemFixture fixture)
    {
        var boot = await DesktopHost.StartAsync(fixture.Root, fixture.PathOf("config.json"));
        var session = new DesktopSession(boot);
        return new MainWindow(
            new DesktopStatus(fixture.Root, ["write"], Error: null), session, null, null, answers: answers);
    }

    [AvaloniaFact]
    public async Task T3328ThePendingApprovalTakesOverTheComposerWithReasonAndBothActions()
    {
        var answers = new FakeAnswers
        {
            Tickets = [new("ticket-1", "write", "escalate sandbox to danger-full-access: need it")],
        };
        using var fixture = FileSystemFixture.Create("dsh-ui-approval");
        var window = await WindowWithAsync(answers, fixture);

        window.RenderEvents([
            new DesktopTurnEvent.ApprovalPending("write", "escalate sandbox to danger-full-access: need it"),
        ]);

        var panel = window.FindControl<Border>("ApprovalPanel")!;
        var reason = window.FindControl<TextBlock>("ApprovalReason")!;
        var waiting = window.FindControl<TextBlock>("ApprovalWaitingText")!;
        var allow = window.FindControl<Button>("ApprovalAllowButton")!;
        var reject = window.FindControl<Button>("ApprovalRejectButton")!;
        var input = window.FindControl<TextBox>("Input")!;
        var send = window.FindControl<Button>("SendButton")!;

        Assert.True(panel.IsVisible);
        // 文案逐字：理由进卡片正文，waiting 条与两个动作都按上游 zh 词典。
        Assert.Equal("escalate sandbox to danger-full-access: need it", reason.Text);
        Assert.Equal("等待审批", waiting.Text);
        Assert.Equal("允许一次", allow.Content);
        Assert.Equal("拒绝", reject.Content);
        // 接管＝输入区让位：一个还没答的审批不能跟一个可以乱发的输入框同屏。
        Assert.False(input.IsVisible);
        Assert.False(send.IsVisible);
    }

    [AvaloniaFact]
    public async Task T3329TheEscalationHeadlineTakesOverWhenTheReasonIsMissing()
    {
        var answers = new FakeAnswers
        {
            Tickets = [new("ticket-1", "write", null)],
        };
        using var fixture = FileSystemFixture.Create("dsh-ui-approval");
        var window = await WindowWithAsync(answers, fixture);

        window.RenderEvents([
            new DesktopTurnEvent.ApprovalPending("write", ""),
        ]);

        var reason = window.FindControl<TextBlock>("ApprovalReason")!;
        Assert.Equal("工具 write 请求越权执行", reason.Text);
    }

    [AvaloniaFact]
    public async Task T3330AllowingOnceAnswersTheTicketAndTheResolvedCardReinstatesTheComposer()
    {
        var answers = new FakeAnswers
        {
            Tickets = [new("ticket-1", "write", "needs it")],
        };
        using var fixture = FileSystemFixture.Create("dsh-ui-approval");
        var window = await WindowWithAsync(answers, fixture);
        window.RenderEvents([new DesktopTurnEvent.ApprovalPending("write", "needs it")]);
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
        window.RenderEvents([new DesktopTurnEvent.ApprovalResolved("write", ApprovalOutcome.AllowedOnce)]);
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
            Tickets = [new("ticket-1", "write", "needs it")],
        };
        using var fixture = FileSystemFixture.Create("dsh-ui-approval");
        var rejectWindow = await WindowWithAsync(rejected, fixture);
        rejectWindow.RenderEvents([new DesktopTurnEvent.ApprovalPending("write", "needs it")]);
        rejectWindow.FindControl<Button>("ApprovalRejectButton")!
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var (id, approved) = Assert.Single(rejected.Given);
        Assert.Equal("ticket-1", id);
        Assert.False(approved);

        // 键盘快捷键与上游 fixed shortcuts 同键位：Enter＝允许一次，Esc＝拒绝。
        var allowed = new FakeAnswers
        {
            Tickets = [new("ticket-2", "bash", "needs it")],
        };
        var allowByKeyboard = await WindowWithAsync(allowed, fixture);
        allowByKeyboard.RenderEvents([new DesktopTurnEvent.ApprovalPending("bash", "needs it")]);
        allowByKeyboard.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "");
        Assert.Equal([("ticket-2", true)], allowed.Given);

        var denied = new FakeAnswers
        {
            Tickets = [new("ticket-3", "bash", "needs it")],
        };
        var denyByKeyboard = await WindowWithAsync(denied, fixture);
        denyByKeyboard.RenderEvents([new DesktopTurnEvent.ApprovalPending("bash", "needs it")]);
        denyByKeyboard.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, "");
        Assert.Equal([("ticket-3", false)], denied.Given);
    }

    [AvaloniaFact]
    public async Task T3332ApprovalEventsLeaveTheComposerAloneWithoutALiveTicket()
    {
        // 没装应答者（老装配）：审批行只走时间线，输入区不被接管。
        using var fixture = FileSystemFixture.Create("dsh-ui-approval");
        var window = await WindowWithAsync(null, fixture);
        window.RenderEvents([new DesktopTurnEvent.ApprovalPending("write", "needs it")]);
        Assert.False(window.FindControl<Border>("ApprovalPanel")!.IsVisible);
        Assert.True(window.FindControl<TextBox>("Input")!.IsVisible);

        // 票据不在册（早已结算/撤回的历史待决）：不摆一张答不了的卡。
        var stale = await WindowWithAsync(new FakeAnswers(), fixture);
        stale.RenderEvents([new DesktopTurnEvent.ApprovalPending("write", "needs it")]);
        Assert.False(stale.FindControl<Border>("ApprovalPanel")!.IsVisible);
        Assert.True(stale.FindControl<TextBox>("Input")!.IsVisible);

        // 接缝拒答（票据刚被取消）：不进"已应答"态，卡片由结论事件收走。
        var refusing = new FakeAnswers { Accepts = false, Tickets = [new("ticket-4", "write", "needs it")] };
        var refusingWindow = await WindowWithAsync(refusing, fixture);
        refusingWindow.RenderEvents([new DesktopTurnEvent.ApprovalPending("write", "needs it")]);
        refusingWindow.FindControl<Button>("ApprovalAllowButton")!
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(refusingWindow.FindControl<Border>("ApprovalPanel")!.IsVisible);
        Assert.True(refusingWindow.FindControl<Button>("ApprovalAllowButton")!.IsEnabled);
        Assert.Empty(refusing.Given);
    }
}
