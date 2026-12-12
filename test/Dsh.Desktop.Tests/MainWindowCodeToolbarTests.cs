namespace Dsh.Desktop.Tests;

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Media;
using Dsh.Desktop.Host;

/// <summary>
/// CodeBlock 共享工具栏的 Headless 判据：只钉语言标签、wrap 状态切换和
/// 代码块专用复制负载；不做图标、Tooltip portal、ARIA 或 CSS/DOM 等价。
/// </summary>
public sealed class MainWindowCodeToolbarTests
{
    [AvaloniaFact]
    public void T2430ToolbarShowsLanguageAndFallsBackForUnknownHint()
    {
        var supported = WindowWithCode("```ts\nconst a=1;\n```");
        var supportedLabel = Assert.Single(Labels(supported));
        Assert.Equal("ts", supportedLabel.Content);
        Assert.Equal("data-code-block-banner", supportedLabel.Tag);

        var unknown = WindowWithCode("```constructor\nx\n```");
        var unknownLabel = Assert.Single(Labels(unknown));
        Assert.Equal("代码块", unknownLabel.Content);
        Assert.Equal("data-code-block-banner", unknownLabel.Tag);
    }

    [AvaloniaFact]
    public void T2431WrapButtonFlipsLabelAndTextBlockWrapping()
    {
        var window = WindowWithCode("```ts\nconst a=1;\n```");
        var code = Assert.Single(Rows(window));
        var wrap = Assert.Single(Buttons(window), button => button.Name!.Contains("toolbar-wrap"));

        Assert.Equal(TextWrapping.Wrap, code.TextWrapping);
        Assert.Equal("取消自动换行", wrap.Content);

        wrap.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(TextWrapping.NoWrap, code.TextWrapping);
        Assert.Equal("自动换行", wrap.Content);

        wrap.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(TextWrapping.Wrap, code.TextWrapping);
        Assert.Equal("取消自动换行", wrap.Content);
    }

    [AvaloniaFact]
    public void T2432ToolbarCopyWritesTrimmedCodeAndShowsToolbarFeedback()
    {
        var clipboard = new FakeClipboard();
        var window = new MainWindow(
            new DesktopStatus("/tmp/ws", ["read"], Error: null),
            null,
            null,
            null,
            clipboard);
        window.RenderEvents([new DesktopTurnEvent.TextDelta("```ts\nconst a=1;\n```")]);

        var buttons = Buttons(window);
        Assert.Equal(2, buttons.Count);
        Assert.DoesNotContain(buttons, button => button.Name == "event-0-code-copy");
        var copy = Assert.Single(buttons, button => button.Name!.Contains("toolbar-copy"));
        Assert.Equal("复制", copy.Content);

        copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        Assert.Equal(["const a=1;"], clipboard.Writes);
        Assert.Equal("复制成功", copy.Content);
    }

    private static MainWindow WindowWithCode(string delta)
    {
        var window = new MainWindow(
            new DesktopStatus("/tmp/ws", ["read"], Error: null),
            null,
            null,
            null,
            null);
        window.RenderEvents([new DesktopTurnEvent.TextDelta(delta)]);
        return window;
    }

    private static IEnumerable<TextBlock> Rows(MainWindow window) =>
        window.FindControl<StackPanel>("Timeline")!.Children.OfType<TextBlock>();

    private static IEnumerable<Label> Labels(MainWindow window) =>
        window.FindControl<StackPanel>("Timeline")!.Children.OfType<Label>();

    private static IReadOnlyList<Button> Buttons(MainWindow window) =>
        window.FindControl<StackPanel>("Timeline")!.Children.OfType<Button>().ToArray();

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
