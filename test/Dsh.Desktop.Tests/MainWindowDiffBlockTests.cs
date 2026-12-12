namespace Dsh.Desktop.Tests;

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Dsh.Desktop.Host;
using Dsh.Tools;

/// <summary>
/// DiffBlock 接进时间线的 Headless 判据：增删统计、上下文行、折叠提示与完整复制负载。
/// 只证明这条控件链，不宣称 CodeToolbar、语法高亮、折叠按钮或 DOM/CSS 等价。
/// </summary>
public sealed class MainWindowDiffBlockTests
{
    [AvaloniaFact]
    public void T2419CreatedFileRendersTotalsAndCopyableDiff()
    {
        var clipboard = new FakeClipboard();
        var window = new MainWindow(
            new DesktopStatus("/tmp/ws", ["write"], Error: null),
            null,
            null,
            null,
            clipboard);
        window.RenderEvents([
            new DesktopTurnEvent.ToolResult(
                "write",
                new ToolResultView.DiffCard([new FileDiff("new.txt", null, "one\ntwo\n")])),
        ]);

        var row = Assert.Single(Rows(window));
        Assert.Equal("event-0-diff", row.Name);
        Assert.Equal("+2 -0\nnew.txt\n+ one\n+ two", row.Text);

        var button = Assert.Single(Buttons(window));
        Assert.Equal("event-0-diff-copy", button.Name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(["new.txt\n+ one\n+ two"], clipboard.Writes);
    }

    [AvaloniaFact]
    public void T2420ReplacementKeepsContextAndCountsBothSides()
    {
        var clipboard = new FakeClipboard();
        var window = new MainWindow(
            new DesktopStatus("/tmp/ws", ["write"], Error: null),
            null,
            null,
            null,
            clipboard);
        window.RenderEvents([
            new DesktopTurnEvent.ToolResult(
                "edit",
                new ToolResultView.DiffCard([
                    new FileDiff("a.txt", "before\nkeep\nafter\n", "before\nkeep\nchanged\n"),
                ])),
        ]);

        var row = Assert.Single(Rows(window));
        Assert.Equal(
            "+1 -1\na.txt\n  before\n  keep\n- after\n+ changed",
            row.Text);

        var button = Assert.Single(Buttons(window));
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(
            ["a.txt\n  before\n  keep\n- after\n+ changed"],
            clipboard.Writes);
    }

    [AvaloniaFact]
    public void T2421CappedDiffHidesRowsButCopiesThemAll()
    {
        var clipboard = new FakeClipboard();
        var window = new MainWindow(
            new DesktopStatus("/tmp/ws", ["write"], Error: null),
            null,
            null,
            null,
            clipboard);
        var lines = Enumerable.Range(0, 20).Select(index => $"l{index:00}").ToArray();
        window.RenderEvents([
            new DesktopTurnEvent.ToolResult(
                "write",
                new ToolResultView.DiffCard([new FileDiff("big.txt", null, string.Join('\n', lines) + "\n")])),
        ]);

        var row = Assert.Single(Rows(window));
        Assert.Contains("+20 -0", row.Text, StringComparison.Ordinal);
        Assert.Contains("… 隐藏 5 行", row.Text, StringComparison.Ordinal);
        Assert.Contains("+ l00", row.Text, StringComparison.Ordinal);
        Assert.Contains("+ l19", row.Text, StringComparison.Ordinal);

        var button = Assert.Single(Buttons(window));
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var written = Assert.Single(clipboard.Writes);
        Assert.Equal(
            "big.txt\n" + string.Join('\n', lines.Select(line => $"+ {line}")),
            written);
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
