namespace Dsh.Desktop.Tests;

using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Dsh.Desktop.Host;
using Dsh.Tools;

/// <summary>
/// ReadBlock 接进时间线的 Headless 判据：行号栏、窗口状态与不带行号的复制负载。
/// 只判控件与文本，不宣称语法高亮、折叠按钮或完整 ReadBlock 视觉等价。
/// </summary>
public sealed class MainWindowReadBlockTests
{
    [AvaloniaFact]
    public void T2413WindowedReadRendersGutterStatusAndRawCopyText()
    {
        var clipboard = new FakeClipboard();
        var window = new MainWindow(
            new DesktopStatus("/tmp/ws", ["read"], Error: null),
            null,
            null,
            null,
            clipboard);
        window.RenderEvents([
            new DesktopTurnEvent.ToolResult(
                "read",
                new ToolResultView.ReadCard(
                    "/tmp/a.cs",
                    0,
                    [new ReadFileLine(1, "int a=1;"), new ReadFileLine(2, "int b=2;")],
                    5)),
        ]);

        var rows = Rows(window);
        var read = Assert.Single(rows);
        Assert.Equal("event-0-read", read.Name);

        var runs = read.Inlines!.OfType<Run>().ToArray();
        Assert.Equal(6, runs.Length);
        Assert.Equal("显示 2 / 5 行\n", runs[0].Text);
        Assert.NotNull(runs[0].Foreground);
        Assert.Equal("  1  ", runs[1].Text);
        Assert.Equal("int a=1;", runs[2].Text);
        Assert.Equal("\n", runs[3].Text);
        Assert.Equal("  2  ", runs[4].Text);
        Assert.Equal("int b=2;", runs[5].Text);

        var button = Assert.Single(Buttons(window));
        Assert.Equal("event-0-read-copy", button.Name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(["int a=1;\nint b=2;"], clipboard.Writes);
    }

    [AvaloniaFact]
    public void T2414FullReadOmitsTheWindowStatus()
    {
        var clipboard = new FakeClipboard();
        var window = new MainWindow(
            new DesktopStatus("/tmp/ws", ["read"], Error: null),
            null,
            null,
            null,
            clipboard);
        window.RenderEvents([
            new DesktopTurnEvent.ToolResult(
                "read",
                new ToolResultView.ReadCard(
                    "/tmp/a.cs",
                    0,
                    [new ReadFileLine(1, "a"), new ReadFileLine(2, "b")],
                    2)),
        ]);

        var read = Assert.Single(Rows(window));
        var runs = read.Inlines!.OfType<Run>().ToArray();
        Assert.Equal(5, runs.Length);
        Assert.All(runs, run => Assert.DoesNotContain("显示", run.Text));
        Assert.Equal("  1  ", runs[0].Text);
        Assert.Equal("a", runs[1].Text);
    }

    [AvaloniaFact]
    public void T2415EmptyReadHasNoCopyButton()
    {
        var clipboard = new FakeClipboard();
        var window = new MainWindow(
            new DesktopStatus("/tmp/ws", ["read"], Error: null),
            null,
            null,
            null,
            clipboard);
        window.RenderEvents([
            new DesktopTurnEvent.ToolResult(
                "read",
                new ToolResultView.ReadCard("/tmp/empty.cs", 0, [], 0)),
        ]);

        var read = Assert.Single(Rows(window));
        Assert.Equal("event-0-read", read.Name);
        Assert.Equal(string.Empty, read.Text);
        Assert.Empty(Buttons(window));
        Assert.Empty(clipboard.Writes);
    }

    private static IReadOnlyList<TextBlock> Rows(MainWindow window) =>
        window.FindControl<StackPanel>("Timeline")!
            .Children
            .OfType<TextBlock>()
            .ToArray();

    private static IReadOnlyList<Button> Buttons(MainWindow window) =>
        window.FindControl<StackPanel>("Timeline")!
            .Children
            .OfType<Button>()
            .ToArray();

    private sealed class FakeClipboard : IDesktopClipboard
    {
        public List<string> Writes { get; } = [];

        public Task<bool> WriteTextAsync(string text)
        {
            Writes.Add(text);
            return Task.FromResult(true);
        }
    }
}
