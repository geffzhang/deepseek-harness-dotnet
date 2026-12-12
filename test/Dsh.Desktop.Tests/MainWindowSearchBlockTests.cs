namespace Dsh.Desktop.Tests;

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Dsh.Desktop.Host;
using Dsh.Tools;

/// <summary>
/// SearchBlock 接进时间线的 Headless 判据：摘要、行投影、高度上限提示与完整复制负载。
/// 只证明这条控件链，不宣称搜索卡片折叠按钮或 DOM/CSS 等价。
/// </summary>
public sealed class MainWindowSearchBlockTests
{
    [AvaloniaFact]
    public void T2416SearchMatchesRenderSummaryFileHeadersAndLines()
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
                "grep",
                new ToolResultView.SearchMatchesCard(
                    [
                        new SearchFileMatches("a.txt", [new SearchLineMatch(7, "hit A")]),
                        new SearchFileMatches("b.txt", [new SearchLineMatch(12, "hit B")]),
                    ],
                    Truncated: false,
                    Total: 2)),
        ]);

        var row = Assert.Single(Rows(window));
        Assert.Equal("event-0-search", row.Name);
        Assert.Equal(
            "2 条匹配 · 2 个文件\na.txt（1）\n7: hit A\nb.txt（1）\n12: hit B",
            row.Text);

        var button = Assert.Single(Buttons(window));
        Assert.Equal("event-0-search-copy", button.Name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(["a.txt\n7: hit A\n\nb.txt\n12: hit B"], clipboard.Writes);
    }

    [AvaloniaFact]
    public void T2417SearchPathsRenderFlatRowsAndCopyAllPaths()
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
                "glob",
                new ToolResultView.SearchPathsCard(
                    ["src/a.cs", "src/b.cs"],
                    Truncated: false,
                    Total: 2)),
        ]);

        var row = Assert.Single(Rows(window));
        Assert.Equal("event-0-search", row.Name);
        Assert.Equal("2 个路径\nsrc/a.cs\nsrc/b.cs", row.Text);

        var button = Assert.Single(Buttons(window));
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(["src/a.cs\nsrc/b.cs"], clipboard.Writes);
    }

    [AvaloniaFact]
    public void T2418CappedSearchShowsHiddenCountButCopiesEverything()
    {
        var clipboard = new FakeClipboard();
        var window = new MainWindow(
            new DesktopStatus("/tmp/ws", ["read"], Error: null),
            null,
            null,
            null,
            clipboard);
        var paths = Enumerable.Range(0, 17).Select(index => $"p{index:00}").ToArray();
        window.RenderEvents([
            new DesktopTurnEvent.ToolResult(
                "glob",
                new ToolResultView.SearchPathsCard(paths, Truncated: true, Total: 99)),
        ]);

        var row = Assert.Single(Rows(window));
        Assert.Contains("显示 17 / 共 99 个路径", row.Text, StringComparison.Ordinal);
        Assert.Contains("… 隐藏 1 行", row.Text, StringComparison.Ordinal);
        Assert.Contains("p00", row.Text, StringComparison.Ordinal);
        Assert.Contains("p16", row.Text, StringComparison.Ordinal);

        var button = Assert.Single(Buttons(window));
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var written = Assert.Single(clipboard.Writes);
        Assert.Equal(string.Join('\n', paths), written);
        Assert.Contains("p08", written, StringComparison.Ordinal);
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
