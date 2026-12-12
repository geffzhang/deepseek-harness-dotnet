namespace Dsh.Infra.Tests;

public sealed class CodeHighlightRulesTests
{
    [Fact]
    public void T1426SupportedLanguageUsesInjectedTokens()
    {
        var tokenizer = new FakeTokenizer(
            [
                [
                    new HighlightToken("const", "var(--shiki-token-keyword)", HighlightFontBits.Bold),
                    new HighlightToken(" ", string.Empty),
                    new HighlightToken("answer", "var(--shiki-token-constant)"),
                ],
            ]);

        var lines = CodeHighlightRules.ProjectLines("const answer", "TS", tokenizer);

        Assert.Equal(1, tokenizer.Calls);
        Assert.Equal("typescript", tokenizer.Grammar);
        Assert.Equal(
            [
                new HighlightSpan("const", "var(--shiki-token-keyword)", null, "bold", null),
                new HighlightSpan(" answer", "var(--shiki-token-constant)"),
            ],
            Assert.Single(lines));
    }

    [Fact]
    public void T1427UnknownLanguageSkipsTokenizerAndStaysPlain()
    {
        var tokenizer = new FakeTokenizer([[new HighlightToken("mutated", "red")]]);

        var lines = CodeHighlightRules.ProjectLines("x", "constructor", tokenizer);

        Assert.Equal(0, tokenizer.Calls);
        Assert.Null(tokenizer.Grammar);
        Assert.Equal([new HighlightSpan("x", string.Empty)], Assert.Single(lines));
    }

    [Fact]
    public void T1428LongLineSkipsTokenizerAtTheExactBoundary()
    {
        var line = new string('a', HighlightSpanRules.TokenizeMaxLineLength);
        var tokenizer = new FakeTokenizer([[new HighlightToken("mutated", "red")]]);

        var lines = CodeHighlightRules.ProjectLines(line, "ts", tokenizer);

        Assert.Equal(0, tokenizer.Calls);
        Assert.Equal([new HighlightSpan(line, string.Empty)], Assert.Single(lines));
    }

    [Fact]
    public void T1429WhitespaceFoldsForwardAndTrailingTerminatorIsDropped()
    {
        var tokenizer = new FakeTokenizer(
            [
                [
                    new HighlightToken("  ", string.Empty),
                    new HighlightToken("x", "var(--shiki-token-string)"),
                ],
                [],
            ]);

        var lines = CodeHighlightRules.ProjectLines("  x\n", "json", tokenizer);

        Assert.Equal(
            [new HighlightSpan("  x", "var(--shiki-token-string)")],
            Assert.Single(lines));
    }

    [Fact]
    public void T1431CompletedLineSpansKeepIdentityAndOnlyNewSegmentsAreTokenized()
    {
        var tokenizer = new RecordingStreamingTokenizer();
        var session = new StreamingHighlightSession(tokenizer);

        var first = session.Update("const a=1\nlet", "ts");
        var second = session.Update("const a=1\nlet b=2", "ts");

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Same(first[0], second[0]);
        Assert.NotSame(first[1], second[1]);
        Assert.Equal(["const a=1", "let", "let b=2"], tokenizer.Codes);
    }

    [Fact]
    public void T1432FrameReportsOnlyNewLinesAndResetsGenerationOnReplacement()
    {
        var session = new StreamingHighlightSession(new RecordingStreamingTokenizer());
        var first = session.UpdateFrame("const a=1\nlet", "ts");
        var second = session.UpdateFrame("const a=1\nlet b=2\n// tail", "ts");

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Single(first.Appended);
        Assert.Single(first.Tail);
        Assert.Single(second.Appended);
        Assert.Equal("let b=2", Join(second.Appended[0]));
        Assert.Equal("// tail", Join(Assert.Single(second.Tail)));
        Assert.Equal(first.Generation, second.Generation);
        Assert.Same(second, session.UpdateFrame("const a=1\nlet b=2\n// tail", "ts"));

        var replaced = session.UpdateFrame("let c=3", "ts");
        Assert.NotNull(replaced);
        Assert.Equal(first.Generation + 1, replaced.Generation);
    }

    [Fact]
    public void T1433CarriageReturnNeverReachesTokenizerOrCompletedSpans()
    {
        const string code = "echo a \\\r\nb\r\n";
        var tokenizer = new RecordingStreamingTokenizer();
        var frame = new StreamingHighlightSession(tokenizer).UpdateFrame(code, "bash");

        Assert.NotNull(frame);
        Assert.Equal(2, frame.Appended.Count);
        Assert.Equal("echo a \\", Join(frame.Appended[0]));
        Assert.Equal("b", Join(frame.Appended[1]));
        Assert.DoesNotContain(tokenizer.Codes, value => value.Contains('\r'));
    }

    [Fact]
    public void T1434TrailingNewlineKeepsTheEmptyTailLine()
    {
        var lines = new StreamingHighlightSession(new RecordingStreamingTokenizer())
            .Update("const a=1\n", "ts");

        Assert.NotNull(lines);
        Assert.Equal(2, lines.Count);
        Assert.Equal("const a=1", Join(lines[0]));
        Assert.Empty(lines[1]);
    }

    [Fact]
    public void T1435LongLineIsPlainAndDoesNotAdvanceGrammarState()
    {
        var longLine = new string('x', HighlightSpanRules.TokenizeMaxLineLength);
        var tokenizer = new RecordingStreamingTokenizer();
        var lines = new StreamingHighlightSession(tokenizer).Update(longLine + "\ny", "ts");

        Assert.NotNull(lines);
        Assert.Equal(2, lines.Count);
        Assert.DoesNotContain(tokenizer.Codes, value => value.Length == longLine.Length);
        Assert.Equal(string.Empty, Assert.Single(lines[0]).Color);
        Assert.Equal("var(--shiki-token-keyword)", lines[1][0].Color);
    }

    private static string Join(IReadOnlyList<HighlightSpan> spans) =>
        string.Concat(spans.Select(span => span.Text));

    private sealed class RecordingStreamingTokenizer : IStreamingCodeHighlightTokenizer
    {
        public List<string> Codes { get; } = [];

        public StreamingTokenizeResult Tokenize(string code, string grammar, object? entryState)
        {
            _ = grammar;
            Codes.Add(code);
            var lines = new List<IReadOnlyList<HighlightSpan>>();
            foreach (var line in code.Split('\n'))
            {
                lines.Add(line.Length == 0
                    ? Array.Empty<HighlightSpan>()
                    : [new HighlightSpan(line, "var(--shiki-token-keyword)")]);
            }

            return new StreamingTokenizeResult(lines, (entryState as int? ?? 0) + 1);
        }
    }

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
