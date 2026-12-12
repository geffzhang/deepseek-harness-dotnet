namespace Dsh.Desktop.Tests;

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Dsh.Desktop.Host;
using Dsh.Tools;

/// <summary>
/// 时间线复制交互的 Headless 判据：钉按钮负载、注入式剪贴板与成功提示门。
/// 只证明这条控件链，不宣称 TerminalBlock 的复制按钮或 DOM/CSS 等价。
/// </summary>
public sealed class MainWindowCopyTests
{
    [AvaloniaFact]
    public void T2410TerminalCopyWritesRawOutputAndShowsFeedback()
    {
        const string output = "\u001b[31mred\u001b[0m\n";
        var clipboard = new FakeClipboard();
        var window = new MainWindow(
            new DesktopStatus("/tmp/ws", ["read"], Error: null),
            null,
            null,
            null,
            clipboard);
        window.RenderEvents([
            new DesktopTurnEvent.ToolResult(
                "bash",
                new ToolResultView.TerminalCard(Output: output)),
        ]);

        var button = Assert.Single(CopyButtons(window));
        Assert.Equal("event-0-result-copy", button.Name);
        Assert.Equal("复制", button.Content);

        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        Assert.Equal([output], clipboard.Writes);
        Assert.Equal("已复制", button.Content);
    }

    [AvaloniaFact]
    public void T2411RefusedClipboardWriteLeavesTheIdleLabel()
    {
        var clipboard = new FakeClipboard(Accept: false);
        var window = new MainWindow(
            new DesktopStatus("/tmp/ws", ["read"], Error: null),
            null,
            null,
            null,
            clipboard);
        window.RenderEvents([
            new DesktopTurnEvent.ToolResult(
                "bash",
                new ToolResultView.TerminalCard(Output: "done\n")),
        ]);

        var button = Assert.Single(CopyButtons(window));
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        Assert.Equal(["done\n"], clipboard.Writes);
        Assert.Equal("复制", button.Content);
    }

    [AvaloniaFact]
    public void T2412FeedbackWindowSuppressesRepeatedWrites()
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
                "bash",
                new ToolResultView.TerminalCard(Output: "done\n")),
        ]);

        var button = Assert.Single(CopyButtons(window));
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        Assert.Equal(["done\n"], clipboard.Writes);
        Assert.Equal("已复制", button.Content);
    }

    private static IReadOnlyList<Button> CopyButtons(MainWindow window) =>
        window.FindControl<StackPanel>("Timeline")!
            .Children
            .OfType<Button>()
            .ToArray();

    private sealed class FakeClipboard(bool Accept = true) : IDesktopClipboard
    {
        public List<string> Writes { get; } = [];

        public Task<bool> WriteTextAsync(string text)
        {
            Writes.Add(text);
            return Task.FromResult(Accept);
        }
    }
}
