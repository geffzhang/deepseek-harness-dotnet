namespace Dsh.Desktop.Tests;

using Avalonia.Controls;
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

        Assert.Equal("var x=1;", rows[2].Text);
        Assert.Equal("event-1-code-1", rows[2].Name);
        Assert.Contains("Consolas", rows[2].FontFamily.ToString(), StringComparison.Ordinal);

        Assert.Equal("引", rows[3].Text);
        Assert.Equal("event-1-quote-2", rows[3].Name);
        Assert.Equal(FontStyle.Italic, rows[3].FontStyle);

        Assert.Equal("一\n二", rows[4].Text);
        Assert.Equal("event-1-list-3", rows[4].Name);
    }
}
