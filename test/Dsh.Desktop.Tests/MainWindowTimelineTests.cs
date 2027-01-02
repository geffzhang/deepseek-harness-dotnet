namespace Dsh.Desktop.Tests;

using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless.XUnit;
using Dsh.Desktop.Host;
using Dsh.Session;
using Dsh.Tools;

/// <summary>
/// 时间线的两支视图（`C399` / P2.3）：成功支把五支事件画成可读的几行，失败支一处残影都不留。
/// </summary>
/// <remarks>
/// **判据不吃核心。** 判据直接喂事件列表，不装核心、不跑模型——
/// 那条链已经由 `Dsh.Desktop.Host.Tests` 判过了；这里只判"值摆得对不对"。
/// 不做截图比对（`C396` 规则③）：字体与渲染差异下截图必然抖动，那条线一抖就会被关掉。
/// </remarks>
public sealed class MainWindowTimelineTests
{
    [AvaloniaFact]
    public void T2384TheFiveEventKindsRenderAsReadableRows()
    {
        var window = new MainWindow(new DesktopStatus("/tmp/ws", ["read"], Error: null));

        var card = new ToolResultView.ReadCard(
            "/tmp/ws/a.txt", 1,
            [new ReadFileLine(1, "hello"), new ReadFileLine(2, "world")],
            2);

        window.RenderEvents([
            new DesktopTurnEvent.StreamStarted(1, 1),
            new DesktopTurnEvent.TextDelta("hel"),
            new DesktopTurnEvent.TextDelta("lo"),
            new DesktopTurnEvent.ToolCall("read", """{"file_path":"a.txt"}"""),
            new DesktopTurnEvent.ToolResult("read", card),
            new DesktopTurnEvent.Completed(),
        ]);

        var rows = Text(window).ToArray();

        // 两段增量并成一行：分块方式是模型的事，不该改变界面文案。
        Assert.Equal(5, rows.Length);
        Assert.Equal("开始（回合 1／步 1）", rows[0]);
        Assert.Equal("模型：hello", rows[1]);
        Assert.Equal("调用 read", rows[2]);
        Assert.Equal("  1  hello\n  2  world", rows[3]);
        Assert.Equal("完成", rows[4]);

        // 每一行有稳定的名字：判据不必依赖"第几行"这种脆弱坐标。
        var timeline = window.FindControl<StackPanel>("Timeline")!;
        Assert.Equal("event-1-stream", ((TextBlock)timeline.Children[1]).Name);
    }

    [AvaloniaFact]
    public void T2391ThePendingApprovalShowsItsObjectReasonAndOutcome()
    {
        var window = new MainWindow(new DesktopStatus("/tmp/ws", ["write"], Error: null));

        window.RenderEvents([
            new DesktopTurnEvent.ApprovalPending(
                "ticket-1", "write", "escalate sandbox to danger-full-access: need it", null),
            new DesktopTurnEvent.ApprovalResolved(
                "ticket-1", "write", ApprovalOutcome.AllowedOnce),
        ]);

        var rows = Text(window).ToArray();
        Assert.Equal(2, rows.Length);

        // **待决对象**要有工具名、理由与两种决定——人不能靠猜知道"问的是什么"。
        Assert.Contains("待决：write", rows[0], StringComparison.Ordinal);
        Assert.Contains("danger-full-access", rows[0], StringComparison.Ordinal);
        Assert.Contains("允许 / 拒绝", rows[0], StringComparison.Ordinal);

        // 结论与待决对象一一对应，且逐字带出结局（ AllowedOnce / Rejected 长得太像）。
        Assert.Equal("审批：write → AllowedOnce", rows[1]);

        var timeline = window.FindControl<StackPanel>("Timeline")!;
        Assert.Equal("event-0-approval", ((TextBlock)timeline.Children[0]).Name);
        Assert.Equal("event-1-approval-result", ((TextBlock)timeline.Children[1]).Name);
    }

    [AvaloniaFact]
    public void T2385AFailedBootHidesTheTimelineAndTheSendControls()
    {
        var window = new MainWindow(DesktopStatus.Failed("ArgumentException: bad workspace"));

        Assert.False(window.FindControl<StackPanel>("Timeline")!.IsVisible);
        Assert.False(window.FindControl<TextBox>("Input")!.IsVisible);
        Assert.False(window.FindControl<Button>("SendButton")!.IsVisible);
        Assert.True(window.FindControl<TextBlock>("ErrorText")!.IsVisible);

        // 正对照：成功态但没有会话（XAML 预览器那条路）也不给发送按钮——
        // 一个点了永远没反应的按钮比没有按钮更难解释。
        var readonlyWindow = new MainWindow(new DesktopStatus("/tmp/ws", ["read"], Error: null));
        Assert.True(readonlyWindow.FindControl<StackPanel>("Timeline")!.IsVisible);
        Assert.False(readonlyWindow.FindControl<Button>("SendButton")!.IsVisible);
    }

    private static IEnumerable<string> Text(MainWindow window) =>
        window.FindControl<StackPanel>("Timeline")!
            .Children
            .OfType<TextBlock>()
            .Select(block =>
            {
                var runs = block.Inlines?.OfType<Run>().ToArray();
                return runs is { Length: > 0 }
                    ? string.Concat(runs.Select(run => run.Text))
                    : block.Text ?? string.Empty;
            });
}
