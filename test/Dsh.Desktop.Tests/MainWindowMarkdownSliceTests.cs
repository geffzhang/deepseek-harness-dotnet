namespace Dsh.Desktop.Tests;

using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Dsh.Desktop.Host;

/// <summary>
/// 最小 Avalonia 视觉竖切：模型文本不再只有一整块纯文本，标题/代码/引用/列表
/// 会拆成带稳定名字的块。只判控件与文本，不做截图比对，也不宣称 Markdown 视觉等价。
/// </summary>
public sealed class MainWindowMarkdownSliceTests
{
    [AvaloniaFact]
    public void T2405MarkdownBlocksRenderAsSeparateStyledRows()
    {
        const string markdown = "# 标题\n\n```\nvar x=1;\n```\n\n> 引\n\n- 一\n- 二";

        var window = new MainWindow(new DesktopStatus("/tmp/ws", ["read"], Error: null));
        window.RenderEvents([
            new DesktopTurnEvent.UserText("hi"),
            new DesktopTurnEvent.TextDelta(markdown),
        ]);

        var rows = window.FindControl<StackPanel>("Timeline")!
            .Children
            .OfType<TextBlock>()
            .ToArray();

        Assert.Equal(5, rows.Length);
        Assert.Equal("你：hi", rows[0].Text);
        Assert.Equal("event-0-user", rows[0].Name);

        Assert.Equal("模型：标题", rows[1].Text);
        Assert.Equal("event-1-heading-0", rows[1].Name);
        Assert.Equal(FontWeight.Bold, rows[1].FontWeight);

        var codeRuns = rows[2].Inlines!.OfType<Run>().Select(run => run.Text).ToArray();
        Assert.Contains("var x=1;", codeRuns, StringComparer.Ordinal);
        Assert.Equal("event-1-code-1", rows[2].Name);
        Assert.Contains("Consolas", rows[2].FontFamily.ToString(), StringComparison.Ordinal);

        Assert.Equal("引", rows[3].Text);
        Assert.Equal("event-1-quote-2", rows[3].Name);
        Assert.Equal(FontStyle.Italic, rows[3].FontStyle);

        Assert.Equal("一\n二", rows[4].Text);
        Assert.Equal("event-1-list-3", rows[4].Name);
    }

    [AvaloniaFact]
    public void T2406CodeBlockRendersGrayGutterRuns()
    {
        const string markdown = "```cs\nint a=1;\nint b=2;\n```";

        var window = new MainWindow(new DesktopStatus("/tmp/ws", ["read"], Error: null));
        window.RenderEvents([
            new DesktopTurnEvent.TextDelta(markdown),
        ]);

        var rows = window.FindControl<StackPanel>("Timeline")!
            .Children
            .OfType<TextBlock>()
            .ToArray();
        var code = Assert.Single(rows);
        Assert.Equal("event-0-code", code.Name);
        Assert.Contains("Consolas", code.FontFamily.ToString(), StringComparison.Ordinal);

        var runs = code.Inlines!.OfType<Run>().ToArray();
        Assert.Equal(5, runs.Length);
        Assert.Equal(" 1  ", runs[0].Text);
        Assert.NotNull(runs[0].Foreground);
        Assert.Equal("int a=1;", runs[1].Text);
        Assert.Equal("\n", runs[2].Text);
        Assert.Equal(" 2  ", runs[3].Text);
        Assert.NotNull(runs[3].Foreground);
        Assert.Equal("int b=2;", runs[4].Text);
    }
}
