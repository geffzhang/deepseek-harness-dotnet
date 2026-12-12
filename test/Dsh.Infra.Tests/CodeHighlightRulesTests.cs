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
