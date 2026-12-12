namespace Dsh.Infra;

/// <summary>上游 shiki token 的 fontStyle 位；颜色永远单独携带，不由这些位决定。</summary>
[Flags]
public enum HighlightFontBits
{
    None = 0,
    Italic = 1,
    Bold = 2,
    Underline = 4,
    LineThrough = 8,
}

/// <summary>tokenize 后的一支 token；颜色是 CSS 变量值，fontStyle 是 vscode-textmate 位掩码。</summary>
public sealed record HighlightToken(string Text, string Color, HighlightFontBits FontStyle = HighlightFontBits.None);

/// <summary>一个可渲染 span；样式字段为 null 表示该 CSS 通道不出现。</summary>
public sealed record HighlightSpan(
    string Text,
    string Color,
    string? FontStyle = null,
    string? FontWeight = null,
    string? TextDecoration = null);

/// <summary>
/// 从上游 markdown/highlight.ts 剥出的 span 纯规则：fontStyle 位映射、
/// 空白 run 折叠、长行明文回退与终止空行裁剪。不调用 shiki，也不碰 DOM/React/CSS。
/// </summary>
public static class HighlightSpanRules
{
    /// <summary>至少这么长的 UTF-16 行不分词，整行作为一支无色 run。</summary>
    public const int TokenizeMaxLineLength = 1000;

    private static readonly (HighlightFontBits Bit, string Value)[] Decorations =
    [
        (HighlightFontBits.Underline, "underline"),
        (HighlightFontBits.LineThrough, "line-through"),
    ];

    /// <summary>一支 token 是否要折叠到下一支；空串不算空白 run。</summary>
    public static bool IsWhitespaceOnly(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length == 0) return false;
        foreach (var value in text)
        {
            if (!char.IsWhiteSpace(value)) return false;
        }

        return true;
    }

    /// <summary>行长度是否触发明文回退；边界是「至少 1000」，不是「超过 1000」。</summary>
    public static bool ShouldSkipLine(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return line.Length >= TokenizeMaxLineLength;
    }

    /// <summary>跳过分词的整行 run：只带空颜色，让主题保持等宽但不着色。</summary>
    public static HighlightSpan PlainLine(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return new HighlightSpan(line, string.Empty);
    }

    /// <summary>把 fontStyle 位映射成 span 样式；颜色始终出现，背景色永不出现。</summary>
    public static HighlightSpan FromToken(HighlightToken token)
    {
        ArgumentNullException.ThrowIfNull(token);
        var bits = token.FontStyle;
        var italic = (bits & HighlightFontBits.Italic) != 0 ? "italic" : null;
        var bold = (bits & HighlightFontBits.Bold) != 0 ? "bold" : null;
        var decorationValues = Decorations
            .Where(entry => (bits & entry.Bit) != 0)
            .Select(entry => entry.Value)
            .ToArray();
        var decoration = decorationValues.Length == 0 ? null : string.Join(' ', decorationValues);
        return new HighlightSpan(token.Text, token.Color, italic, bold, decoration);
    }

    /// <summary>
    /// 把一行 token 收窄为 span：空白 run 折叠进后面那一支，并采用后面那一支的样式；
    /// 行尾空白没有后继，保留自己的 span。
    /// </summary>
    public static IReadOnlyList<HighlightSpan> LineSpans(IReadOnlyList<HighlightToken> tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        var spans = new List<HighlightSpan>();
        var pendingWhitespace = string.Empty;
        for (var index = 0; index < tokens.Count; index += 1)
        {
            var token = tokens[index];
            if (IsWhitespaceOnly(token.Text) && index + 1 < tokens.Count)
            {
                pendingWhitespace += token.Text;
                continue;
            }

            var span = FromToken(token);
            spans.Add(span with { Text = pendingWhitespace + token.Text });
            pendingWhitespace = string.Empty;
        }

        return spans;
    }

    /// <summary>shiki 在末尾换行后多给的一支空行要裁掉，其余空行保留。</summary>
    public static IReadOnlyList<IReadOnlyList<HighlightSpan>> DropTrailingTerminator(
        IReadOnlyList<IReadOnlyList<HighlightSpan>> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (lines.Count <= 1) return lines;
        var last = lines[^1];
        if (last.Count != 0) return lines;
        var trimmed = lines.ToList();
        trimmed.RemoveAt(trimmed.Count - 1);
        return trimmed;
    }
}
