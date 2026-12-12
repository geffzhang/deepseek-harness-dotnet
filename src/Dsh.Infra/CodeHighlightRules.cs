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

/// <summary>一次带 grammar state 的分词结果；state 对本仓是不透明值，由 tokenizer 自己解释。</summary>
public sealed record StreamingTokenizeResult(
    IReadOnlyList<IReadOnlyList<HighlightSpan>> Lines,
    object? GrammarState);

/// <summary>可续接 grammar state 的分词接缝；真实 shiki/TextMate 不进本仓。</summary>
public interface IStreamingCodeHighlightTokenizer
{
    StreamingTokenizeResult Tokenize(string code, string grammar, object? entryState);
}

/// <summary>把无状态 tokenizer 接成流式接缝；grammar state 恒为 null。</summary>
public sealed class CodeHighlightTokenizerAdapter(ICodeHighlightTokenizer inner)
    : IStreamingCodeHighlightTokenizer
{
    public StreamingTokenizeResult Tokenize(string code, string grammar, object? entryState)
    {
        ArgumentNullException.ThrowIfNull(inner);
        var lines = inner.Tokenize(code, grammar).Select(HighlightSpanRules.LineSpans).ToArray();
        return new StreamingTokenizeResult(lines, entryState);
    }
}

/// <summary>明文流式分词：空串保留一行空 span，其余行无色，state 原样带回。</summary>
public sealed class PlainStreamingCodeHighlightTokenizer : IStreamingCodeHighlightTokenizer
{
    public static PlainStreamingCodeHighlightTokenizer Instance { get; } = new();

    public StreamingTokenizeResult Tokenize(string code, string grammar, object? entryState)
    {
        ArgumentNullException.ThrowIfNull(code);
        return new StreamingTokenizeResult(
            code.Split('\n')
                .Select(line => (IReadOnlyList<HighlightSpan>)(
                    line.Length == 0 ? [] : [HighlightSpanRules.PlainLine(line)]))
                .ToArray(),
            entryState);
    }
}

/// <summary> retained renderer 的一帧：新完成的行、当前尾行与缓存代数。</summary>
public sealed record StreamingHighlightFrame(
    int Generation,
    IReadOnlyList<IReadOnlyList<HighlightSpan>> Appended,
    IReadOnlyList<IReadOnlyList<HighlightSpan>> Tail);

/// <summary>
/// 流式围栏的增量高亮会话：只把上次换行前缀之后的新段交给 tokenizer，已完成的
/// 行连同其 span 数组身份保留；非追加输入或语法改变才换 generation 重来。
/// 不实现真实 shiki/TextMate 状态机，grammar state 只是 tokenizer 携带的不透明值。
/// </summary>
public sealed class StreamingHighlightSession
{
    private readonly IStreamingCodeHighlightTokenizer _tokenizer;
    private readonly List<IReadOnlyList<HighlightSpan>> _spans = [];
    private string _prefix = string.Empty;
    private string? _resolved;
    private object? _state;
    private string? _lastCode;
    private string? _lastLang;
    private IReadOnlyList<IReadOnlyList<HighlightSpan>>? _lastResult;
    private StreamingHighlightFrame? _lastFrame;
    private int _generation;

    public StreamingHighlightSession(IStreamingCodeHighlightTokenizer? tokenizer = null)
    {
        _tokenizer = tokenizer ?? PlainStreamingCodeHighlightTokenizer.Instance;
    }

    /// <summary>投出一帧增量；相同输入重复调用返回同一帧对象。</summary>
    public StreamingHighlightFrame? UpdateFrame(string code, string? language)
    {
        ArgumentNullException.ThrowIfNull(code);
        if (code == _lastCode && language == _lastLang && _lastFrame is not null)
        {
            return _lastFrame;
        }

        _lastCode = code;
        _lastLang = language;
        _lastResult = null;
        var resolved = GrammarHints.GrammarForHint(language);
        if (resolved is null)
        {
            Reset(null);
            return null;
        }

        if (!string.Equals(resolved, _resolved, StringComparison.Ordinal)
            || !code.StartsWith(_prefix, StringComparison.Ordinal))
        {
            Reset(resolved);
        }

        var firstNewLine = _spans.Count;
        var rest = code[_prefix.Length..];
        var lastNewline = rest.LastIndexOf('\n');
        if (lastNewline >= 0)
        {
            // CRLF 的 \r 属于行终止符，不能进 tokenizer 影响 grammar state。
            var grownEnd = lastNewline > 0 && rest[lastNewline - 1] == '\r'
                ? lastNewline - 1
                : lastNewline;
            var grown = TokenizeSegment(rest[..grownEnd], resolved!);
            foreach (var line in grown.Lines) _spans.Add(line);
            _state = grown.GrammarState;
            _prefix = code[..(_prefix.Length + lastNewline + 1)];
        }

        var tail = TokenizeSegment(rest[(lastNewline + 1)..], resolved!).Lines;
        _lastFrame = new StreamingHighlightFrame(
            _generation,
            _spans.Skip(firstNewLine).ToArray(),
            tail);
        return _lastFrame;
    }

    /// <summary>materialize 当前完整结果；相同输入重复调用返回同一个外层数组。</summary>
    public IReadOnlyList<IReadOnlyList<HighlightSpan>>? Update(string code, string? language)
    {
        if (code == _lastCode && language == _lastLang && _lastResult is not null)
        {
            return _lastResult;
        }

        var frame = UpdateFrame(code, language);
        if (frame is null) return null;
        _lastResult = [.. _spans, .. frame.Tail];
        return _lastResult;
    }

    private void Reset(string? resolved)
    {
        _resolved = resolved;
        _prefix = string.Empty;
        _spans.Clear();
        _state = null;
        _generation += 1;
        _lastFrame = null;
    }

    private StreamingTokenizeResult TokenizeSegment(string code, string grammar)
    {
        // shiki 把 CRLF 当一个行边界，span 文本里没有 \r；这里先归一再分词，
        // 前缀长度仍按原始 code 推进，避免把 \r 当成普通字符影响 grammar state。
        var normalized = code.Replace("\r\n", "\n", StringComparison.Ordinal);
        var rawLines = normalized.Split('\n');
        if (rawLines.Any(HighlightSpanRules.ShouldSkipLine))
        {
            var state = _state;
            var lines = new List<IReadOnlyList<HighlightSpan>>(rawLines.Length);
            foreach (var line in rawLines)
            {
                if (line.Length == 0) lines.Add([]);
                else if (HighlightSpanRules.ShouldSkipLine(line)) lines.Add([HighlightSpanRules.PlainLine(line)]);
                else
                {
                    var one = _tokenizer.Tokenize(line, grammar, state);
                    state = one.GrammarState;
                    lines.Add(one.Lines.Count > 0 ? one.Lines[0] : [HighlightSpanRules.PlainLine(line)]);
                }
            }

            return new StreamingTokenizeResult(lines, state);
        }

        var tokenized = _tokenizer.Tokenize(normalized, grammar, _state);
        var spans = new List<IReadOnlyList<HighlightSpan>>(rawLines.Length);
        for (var index = 0; index < rawLines.Length; index += 1)
        {
            spans.Add(rawLines[index].Length == 0
                ? []
                : index < tokenized.Lines.Count
                    ? tokenized.Lines[index]
                    : [HighlightSpanRules.PlainLine(rawLines[index])]);
        }

        return new StreamingTokenizeResult(spans, tokenized.GrammarState);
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
