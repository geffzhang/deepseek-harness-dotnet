namespace Dsh.Infra;

/// <summary>
/// 一个按语法 id 分词的高亮接缝。实现可以接真实 tokenizer；判据用假 tokenizer
/// 钉住规则层，不把 shiki/TextMate/正则引擎当作本片依赖。
/// </summary>
public interface ICodeHighlightTokenizer
{
    IReadOnlyList<IReadOnlyList<HighlightToken>> Tokenize(string code, string grammar);
}

/// <summary>未知/未加载语法的明文回退：一行一支无色 token。</summary>
public sealed class PlainCodeHighlightTokenizer : ICodeHighlightTokenizer
{
    public static PlainCodeHighlightTokenizer Instance { get; } = new();

    public IReadOnlyList<IReadOnlyList<HighlightToken>> Tokenize(string code, string grammar)
    {
        ArgumentNullException.ThrowIfNull(code);
        var lines = new List<IReadOnlyList<HighlightToken>>();
        foreach (var line in code.Split('\n')) lines.Add([new HighlightToken(line, string.Empty)]);
        return lines;
    }
}

/// <summary>
/// 把一段代码投成逐行高亮 span：语言别名解析、长行明文回退、空白 run 折叠、
/// 终止空行裁剪都复用已有规则。分词本身由注入的 tokenizer 提供；本片不实现
/// shiki、TextMate 状态机、CSS 变量主题或跨行 grammar state。
/// </summary>
public static class CodeHighlightRules
{
    public static IReadOnlyList<IReadOnlyList<HighlightSpan>> ProjectLines(
        string code,
        string? language,
        ICodeHighlightTokenizer tokenizer)
    {
        ArgumentNullException.ThrowIfNull(code);
        ArgumentNullException.ThrowIfNull(tokenizer);

        var grammar = GrammarHints.GrammarForHint(language);
        if (grammar is null) return PlainLines(code);

        var rawLines = code.Split('\n');
        IReadOnlyList<IReadOnlyList<HighlightToken>> tokens;
        if (rawLines.Any(HighlightSpanRules.ShouldSkipLine))
        {
            // 长行不进 tokenizer；其余行逐行喂入，保持跳过行的 grammar state 不变。
            var perLine = new List<IReadOnlyList<HighlightToken>>(rawLines.Length);
            foreach (var line in rawLines)
            {
                perLine.Add(HighlightSpanRules.ShouldSkipLine(line)
                    ? [new HighlightToken(line, string.Empty)]
                    : FirstLine(tokenizer.Tokenize(line, grammar), line));
            }

            tokens = perLine;
        }
        else
        {
            tokens = tokenizer.Tokenize(code, grammar);
        }

        var spans = new List<IReadOnlyList<HighlightSpan>>(rawLines.Length);
        for (var index = 0; index < rawLines.Length; index += 1)
        {
            spans.Add(HighlightSpanRules.ShouldSkipLine(rawLines[index])
                ? [HighlightSpanRules.PlainLine(rawLines[index])]
                : HighlightSpanRules.LineSpans(index < tokens.Count ? tokens[index] : [new HighlightToken(rawLines[index], string.Empty)]));
        }

        return HighlightSpanRules.DropTrailingTerminator(spans);
    }

    private static IReadOnlyList<HighlightToken> FirstLine(
        IReadOnlyList<IReadOnlyList<HighlightToken>> lines,
        string fallback)
    {
        if (lines.Count > 0) return lines[0];
        return [new HighlightToken(fallback, string.Empty)];
    }

    private static IReadOnlyList<IReadOnlyList<HighlightSpan>> PlainLines(string code)
    {
        var lines = new List<IReadOnlyList<HighlightSpan>>();
        foreach (var line in code.Split('\n')) lines.Add([HighlightSpanRules.PlainLine(line)]);
        return lines;
    }
}
