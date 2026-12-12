namespace Dsh.Desktop.Tests;

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dsh.Desktop.Host;
using Dsh.Tools;

/// <summary>
/// WebBlock 接进时间线的 Headless 判据：搜索来源序号/链接标签、空结果与抓取状态。
/// 只证明这条控件链，不做外链跳转、Markdown 渲染或 DOM/CSS 等价。
/// </summary>
public sealed class MainWindowWebBlockTests
{
    [AvaloniaFact]
    public void T2422WebSearchRendersAnswerAndOrdinalSourceLabels()
    {
        var window = new MainWindow(new DesktopStatus("/tmp/ws", ["read"], Error: null));
        window.RenderEvents([
            new DesktopTurnEvent.ToolResult(
                "web_search",
                new ToolResultView.WebSearchCard(
                    [
                        new WebSource("https://example.com/docs", "Docs", "摘要", "2026-01-02"),
                        new WebSource("https://mirror.test/a"),
                    ],
                    Truncated: true,
                    Answer: "答案")),
        ]);

        var row = Assert.Single(Rows(window));
        Assert.Equal("event-0-web", row.Name);
        Assert.Equal(
            "答案\n1. Docs\n摘要\n2026-01-02\n2. mirror.test\n来源已截断",
            row.Text);
        Assert.Empty(Buttons(window));
    }

    [AvaloniaFact]
    public void T2423EmptyWebSearchShowsNoResults()
    {
        var window = new MainWindow(new DesktopStatus("/tmp/ws", ["read"], Error: null));
        window.RenderEvents([
            new DesktopTurnEvent.ToolResult(
                "web_search",
                new ToolResultView.WebSearchCard([], Truncated: false)),
        ]);

        var row = Assert.Single(Rows(window));
        Assert.Equal("event-0-web", row.Name);
        Assert.Equal("未找到结果", row.Text);
        Assert.Empty(Buttons(window));
    }

    [AvaloniaFact]
    public void T2424WebFetchShowsHostnameStatusAndTruncation()
    {
        var window = new MainWindow(new DesktopStatus("/tmp/ws", ["read"], Error: null));
        window.RenderEvents([
            new DesktopTurnEvent.ToolResult(
                "web_fetch",
                new ToolResultView.WebFetchCard("https://example.com/page", 200, Truncated: true)),
        ]);

        var row = Assert.Single(Rows(window));
        Assert.Equal("event-0-web", row.Name);
        Assert.Equal("example.com\nHTTP 200\n内容已截断", row.Text);
        Assert.Empty(Buttons(window));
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
}
