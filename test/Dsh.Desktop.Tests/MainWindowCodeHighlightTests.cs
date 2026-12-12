namespace Dsh.Desktop.Tests;

using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Dsh.Desktop.Host;
using Dsh.Infra;
using Dsh.Tools;

/// <summary>
/// CodeBlock 高亮 span 的 Headless 判据：只证明 tokenizer 接缝、主题色与字重
/// 能落到 Avalonia Run；不实现 shiki、TextMate 状态机、跨行 grammar state 或 CSS。
/// </summary>
public sealed class MainWindowCodeHighlightTests
{
    [AvaloniaFact]
    public void T2428SupportedFenceRendersInjectedHighlightSpans()
    {
        var tokenizer = new FakeTokenizer(
            [
                [
                    new HighlightToken("const", "var(--shiki-token-keyword)", HighlightFontBits.Bold),
                    new HighlightToken("answer", "var(--shiki-token-string-expression)"),
                    new HighlightToken("=1", "var(--shiki-token-constant)"),
                ],
            ]);
        var window = new MainWindow(
            new DesktopStatus("/tmp/ws", ["read"], Error: null),
            null,
            null,
            null,
            null,
            tokenizer);
        window.RenderEvents([new DesktopTurnEvent.TextDelta("```ts\nconst answer=1\n```")]);

        var code = Assert.Single(Rows(window));
        var runs = code.Inlines!.OfType<Run>().ToArray();

        Assert.Equal("typescript", tokenizer.Grammar);
        Assert.Equal(4, runs.Length);
        Assert.Equal(" 1  ", runs[0].Text);
        Assert.Equal("const", runs[1].Text);
        Assert.Equal(Color.FromRgb(0xd6, 0x33, 0x6c), Solid(runs[1]).Color);
        Assert.Equal(FontWeight.Bold, runs[1].FontWeight);
        Assert.Equal("answer", runs[2].Text);
        Assert.Equal(Color.FromRgb(0x2b, 0x8a, 0x3e), Solid(runs[2]).Color);
        Assert.Equal("=1", runs[3].Text);
        Assert.Equal(Color.FromRgb(0x1c, 0x7e, 0xd6), Solid(runs[3]).Color);
    }

    [AvaloniaFact]
    public void T2429UnknownFenceSkipsTokenizerAndStaysPlain()
    {
        var tokenizer = new FakeTokenizer([[new HighlightToken("mutated", "red")]]);
        var window = new MainWindow(
            new DesktopStatus("/tmp/ws", ["read"], Error: null),
            null,
            null,
            null,
            null,
            tokenizer);
        window.RenderEvents([new DesktopTurnEvent.TextDelta("```constructor\nx\n```")]);

        var code = Assert.Single(Rows(window));
        var runs = code.Inlines!.OfType<Run>().ToArray();

        Assert.Equal(0, tokenizer.Calls);
        Assert.Equal(2, runs.Length);
        Assert.Equal(" 1  ", runs[0].Text);
        Assert.Equal("x", runs[1].Text);
        Assert.Equal(Colors.Black, Solid(runs[1]).Color);
    }

    private static IEnumerable<TextBlock> Rows(MainWindow window) =>
        window.FindControl<StackPanel>("Timeline")!.Children.OfType<TextBlock>();

    private static ISolidColorBrush Solid(Run run) =>
        Assert.IsAssignableFrom<ISolidColorBrush>(run.Foreground!);

    private sealed class FakeTokenizer(IReadOnlyList<IReadOnlyList<HighlightToken>> lines)
        : ICodeHighlightTokenizer
    {
        public int Calls { get; private set; }

        public string? Grammar { get; private set; }

        public IReadOnlyList<IReadOnlyList<HighlightToken>> Tokenize(string code, string grammar)
        {
            _ = code;
            Calls += 1;
            Grammar = grammar;
            return lines;
        }
    }
}
