namespace Dsh.Desktop.Tests;

using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.VisualTree;
using Dsh.Desktop.Host;
using Dsh.Tools;

/// <summary>
/// Markdown 行内样式的 Headless 判据：只证明标题/段落的 Run 投影链，
/// 不做 KaTeX、外链跳转、图片显示或 DOM/CSS 等价。
/// </summary>
public sealed class MainWindowMarkdownInlineTests
{
    [AvaloniaFact]
    public void T2425ParagraphStrongAndPlainTextBecomeSeparateRuns()
    {
        var window = new MainWindow(new DesktopStatus("/tmp/ws", ["read"], Error: null));
        window.RenderEvents([new DesktopTurnEvent.TextDelta("plain **bold**")]);

        var row = Assert.Single(Rows(window));
        Assert.Equal("event-0-stream", row.Name);

        var runs = row.Inlines!.OfType<Run>().ToArray();
        Assert.Equal(2, runs.Length);
        Assert.Equal("模型：plain ", runs[0].Text);
        Assert.NotEqual(FontWeight.Bold, runs[0].FontWeight);
        Assert.Equal("bold", runs[1].Text);
        Assert.Equal(FontWeight.Bold, runs[1].FontWeight);
    }

    [AvaloniaFact]
    public void T2426InlineCodeDeleteAndLinkRenderObservedDecorations()
    {
        const string markdown = "a `code` ~~gone~~ [链](https://x.test)";
        var window = new MainWindow(new DesktopStatus("/tmp/ws", ["read"], Error: null));
        window.RenderEvents([new DesktopTurnEvent.TextDelta(markdown)]);

        var row = Assert.Single(Rows(window));
        var runs = row.Inlines!.OfType<Run>().ToArray();

        Assert.Equal(
            ["模型：a ", "code", " ", "gone", " ", "链"],
            runs.Select(run => run.Text));
        Assert.Equal("模型：a ", runs[0].Text);
        Assert.Equal("code", runs[1].Text);
        Assert.Contains("Consolas", runs[1].FontFamily.ToString(), StringComparison.Ordinal);
        Assert.Equal(" ", runs[2].Text);
        Assert.Equal("gone", runs[3].Text);
        Assert.Equal(TextDecorationLocation.Strikethrough, Assert.Single(runs[3].TextDecorations!).Location);
        Assert.Equal("链", runs[5].Text);
        Assert.Equal(TextDecorationLocation.Underline, Assert.Single(runs[5].TextDecorations!).Location);
    }

    [AvaloniaFact]
    public void T2427ImageAltAndInlineMathStayLiteralWithoutImageControl()
    {
        const string markdown = "看图 ![替代](https://x.test/a.png) $x$";
        var window = new MainWindow(new DesktopStatus("/tmp/ws", ["read"], Error: null));
        window.RenderEvents([new DesktopTurnEvent.TextDelta(markdown)]);

        var row = Assert.Single(Rows(window));
        var runs = row.Inlines!.OfType<Run>().ToArray();

        Assert.Equal(4, runs.Length);
        Assert.Equal("模型：看图 ", runs[0].Text);
        Assert.Equal("替代", runs[1].Text);
        Assert.Equal(" ", runs[2].Text);
        Assert.Equal("x", runs[3].Text);
        Assert.Empty(row.GetVisualDescendants().OfType<Image>());
    }

    private static IEnumerable<TextBlock> Rows(MainWindow window) =>
        window.FindControl<StackPanel>("Timeline")!.Children.OfType<TextBlock>();
}
