using System.Text;
using System.Text.Unicode;

namespace Dsh.Infra;

/// <summary>解析语法的两条 arm，对应上游 parseGfm / parseGfmWithMath。</summary>
public enum MarkdownParseArm
{
    /// <summary>流式 arm：不启用 TeX，避免半成品公式闪 KaTeX 错误。</summary>
    Streaming,
    /// <summary>定稿 arm：启用 TeX delimiters。</summary>
    Settled,
}

/// <summary>带全文绝对偏移的顶层块。</summary>
/// <param name="Node">与 MarkdownPlainTextProjection 兼容的节点。</param>
/// <param name="StartOffset">块首字符在原文中的偏移。</param>
/// <param name="EndOffset">块末字符之后、行终止符之前的偏移。</param>
public sealed record MarkdownParsedBlock(MarkdownTextNode Node, int StartOffset, int EndOffset);

/// <summary>
/// 为最小 Avalonia 竖切提供确定性 Markdown 子集解析：标题、段落、围栏代码、
/// 引用、列表、分割线与行内强调/代码/链接。不是完整 GFM/mdast 解析器，
/// 不解析脚注、表格、引用定义、HTML 块与嵌套列表。
/// </summary>
public static class MarkdownSourceRules
{
    /// <summary>顶层块最多保留两位数的缩进探测上限。</summary>
    public const int MaximumIndent = 3;

    private static readonly HashSet<char> ListBullets = ['-', '*', '+'];

    /// <summary>该 arm 是否收 TeX 分隔符；只有定稿 arm 收。</summary>
    public static bool UsesMath(MarkdownParseArm arm) => arm == MarkdownParseArm.Settled;

    /// <summary>解析成与 MarkdownPlainTextProjection 兼容的根节点。</summary>
    public static MarkdownTextNode Parse(string source, MarkdownParseArm arm = MarkdownParseArm.Settled)
    {
        var blocks = ParseBlocks(source, arm);
        return new MarkdownTextNode("root", Children: blocks.Select(block => block.Node).ToArray());
    }

    /// <summary>解析顶层块，并给出每个块在原文中的偏移。</summary>
    public static IReadOnlyList<MarkdownParsedBlock> ParseBlocks(
        string source,
        MarkdownParseArm arm = MarkdownParseArm.Settled)
    {
        ArgumentNullException.ThrowIfNull(source);
        var lines = SplitLines(source);
        var blocks = new List<MarkdownParsedBlock>();
        var index = 0;
        while (index < lines.Count)
        {
            var line = lines[index];
            if (IsBlank(line.Text))
            {
                index += 1;
                continue;
            }

            if (TryParseFence(lines, index, arm, out var fenced, out var next))
            {
                blocks.Add(fenced);
                index = next;
                continue;
            }

            if (UsesMath(arm) && TryParseMathBlock(lines, index, out var math, out next))
            {
                blocks.Add(math);
                index = next;
                continue;
            }

            if (TryParseHeading(line, arm, out var heading))
            {
                blocks.Add(heading);
                index += 1;
                continue;
            }

            if (IsThematicBreak(line.Text))
            {
                blocks.Add(new MarkdownParsedBlock(
                    new MarkdownTextNode("thematicBreak"), line.Start, line.End));
                index += 1;
                continue;
            }

            if (TryParseBlockquote(lines, index, arm, out var quote, out next))
            {
                blocks.Add(quote);
                index = next;
                continue;
            }

            if (TryParseList(lines, index, arm, out var list, out next))
            {
                blocks.Add(list);
                index = next;
                continue;
            }

            blocks.Add(ParseParagraph(lines, ref index, arm));
        }

        return blocks;
    }

    /// <summary>解析一行行内 Markdown；流式 arm 的 TeX 逐字保留为 text。</summary>
    public static MarkdownTextNode ParseInline(string text, MarkdownParseArm arm = MarkdownParseArm.Settled)
    {
        ArgumentNullException.ThrowIfNull(text);
        var children = ParseInlineChildren(text, arm);
        return children.Count == 1 ? children[0] : new MarkdownTextNode("inline", Children: children);
    }

    private readonly record struct SourceLine(string Text, int Start, int End);

    private static List<SourceLine> SplitLines(string source)
    {
        var lines = new List<SourceLine>();
        var start = 0;
        while (start < source.Length)
        {
            var end = start;
            while (end < source.Length && source[end] is not ('\n' or '\r')) end += 1;
            lines.Add(new SourceLine(source[start..end], start, end));
            if (end == source.Length) break;
            start = source[end] == '\r' && end + 1 < source.Length && source[end + 1] == '\n'
                ? end + 2
                : end + 1;
        }

        if (lines.Count == 0) lines.Add(new SourceLine(string.Empty, 0, 0));
        return lines;
    }

    private static bool IsBlank(string line)
    {
        foreach (var value in line)
        {
            if (!char.IsWhiteSpace(value)) return false;
        }
        return true;
    }

    private static int LeadingSpaces(string line)
    {
        var indent = 0;
        while (indent < line.Length && line[indent] == ' ') indent += 1;
        return indent;
    }

    private static bool TryParseHeading(
        SourceLine line,
        MarkdownParseArm arm,
        out MarkdownParsedBlock block)
    {
        var indent = LeadingSpaces(line.Text);
        var cursor = indent;
        while (cursor < line.Text.Length && line.Text[cursor] == '#') cursor += 1;
        var count = cursor - indent;
        if (count is < 1 or > 6 || !AtxAfterHash(line.Text, cursor, indent))
        {
            block = null!;
            return false;
        }

        var value = line.Text[cursor..].Trim();
        value = TrimTrailingHashes(value);
        var start = line.Start + indent;
        block = new MarkdownParsedBlock(
            new MarkdownTextNode("heading", Children: ParseInlineChildren(value, arm)),
            start,
            line.End);
        return true;
    }

    private static bool AtxAfterHash(string line, int cursor, int indent) =>
        cursor == line.Length || cursor > indent && char.IsWhiteSpace(line[cursor]);

    private static string TrimTrailingHashes(string value)
    {
        var end = value.Length;
        while (end > 0 && value[end - 1] == '#') end -= 1;
        if (end < value.Length && end > 0 && char.IsWhiteSpace(value[end - 1])) return value[..end].TrimEnd();
        return value;
    }

    private static bool IsThematicBreak(string line)
    {
        var indent = LeadingSpaces(line);
        if (indent > MaximumIndent || indent == line.Length) return false;
        var marker = line[indent];
        if (marker is not ('-' or '*' or '_')) return false;
        var count = 0;
        for (var index = indent; index < line.Length; index += 1)
        {
            var value = line[index];
            if (value == marker) count += 1;
            else if (!char.IsWhiteSpace(value)) return false;
        }
        return count >= 3;
    }

    private static bool TryParseFence(
        IReadOnlyList<SourceLine> lines,
        int index,
        MarkdownParseArm arm,
        out MarkdownParsedBlock block,
        out int next)
    {
        var line = lines[index];
        var indent = LeadingSpaces(line.Text);
        var cursor = indent;
        if (cursor >= line.Text.Length || line.Text[cursor] is not ('`' or '~'))
        {
            block = null!;
            next = index;
            return false;
        }

        var marker = line.Text[cursor];
        var run = 0;
        while (cursor < line.Text.Length && line.Text[cursor] == marker)
        {
            run += 1;
            cursor += 1;
        }
        if (run < 3)
        {
            block = null!;
            next = index;
            return false;
        }

        var info = line.Text[cursor..].Trim();
        var codeLines = new List<string>();
        var scan = index + 1;
        var endOffset = line.End;
        while (scan < lines.Count)
        {
            var candidate = lines[scan];
            if (IsClosingFence(candidate.Text, marker, run))
            {
                endOffset = candidate.End;
                scan += 1;
                break;
            }
            codeLines.Add(RemoveIndent(candidate.Text, indent));
            endOffset = candidate.End;
            scan += 1;
        }

        var node = new MarkdownTextNode("code", Value: string.Join("\n", codeLines), Alt: info);
        _ = arm;
        block = new MarkdownParsedBlock(node, line.Start + indent, endOffset);
        next = scan;
        return true;
    }

    private static bool IsClosingFence(string line, char marker, int markerLength)
    {
        var indent = LeadingSpaces(line);
        if (indent > MaximumIndent) return false;
        var cursor = indent;
        var run = 0;
        while (cursor < line.Length && line[cursor] == marker)
        {
            run += 1;
            cursor += 1;
        }
        return run >= markerLength && IsBlank(line[cursor..]);
    }

    private static string RemoveIndent(string line, int indent)
    {
        var removed = 0;
        while (removed < indent && removed < line.Length && line[removed] == ' ') removed += 1;
        return line[removed..];
    }

    private static bool TryParseMathBlock(
        IReadOnlyList<SourceLine> lines,
        int index,
        out MarkdownParsedBlock block,
        out int next)
    {
        var line = lines[index];
        var indent = LeadingSpaces(line.Text);
        if (indent > MaximumIndent || !line.Text[indent..].StartsWith("$$", StringComparison.Ordinal))
        {
            block = null!;
            next = index;
            return false;
        }

        var first = line.Text[(indent + 2)..];
        var closeInFirst = first.IndexOf("$$", StringComparison.Ordinal);
        if (closeInFirst >= 0)
        {
            block = new MarkdownParsedBlock(
                new MarkdownTextNode("math", Value: first[..closeInFirst]),
                line.Start + indent,
                line.End);
            next = index + 1;
            return true;
        }

        var values = new List<string> { first };
        var scan = index + 1;
        var endOffset = line.End;
        while (scan < lines.Count)
        {
            var candidate = lines[scan];
            var position = candidate.Text.IndexOf("$$", StringComparison.Ordinal);
            endOffset = candidate.End;
            scan += 1;
            if (position < 0)
            {
                values.Add(candidate.Text);
                continue;
            }
            values.Add(candidate.Text[..position]);
            break;
        }

        block = new MarkdownParsedBlock(
            new MarkdownTextNode("math", Value: string.Join("\n", values)),
            line.Start + indent,
            endOffset);
        next = scan;
        return true;
    }

    private static bool TryParseBlockquote(
        IReadOnlyList<SourceLine> lines,
        int index,
        MarkdownParseArm arm,
        out MarkdownParsedBlock block,
        out int next)
    {
        var first = lines[index];
        var indent = LeadingSpaces(first.Text);
        if (indent > MaximumIndent || indent >= first.Text.Length || first.Text[indent] != '>')
        {
            block = null!;
            next = index;
            return false;
        }

        var inner = new List<string>();
        var scan = index;
        var endOffset = first.End;
        while (scan < lines.Count)
        {
            var line = lines[scan];
            var lineIndent = LeadingSpaces(line.Text);
            if (lineIndent > MaximumIndent || lineIndent >= line.Text.Length || line.Text[lineIndent] != '>') break;
            var content = line.Text[(lineIndent + 1)..];
            if (content.StartsWith(' ')) content = content[1..];
            inner.Add(content);
            endOffset = line.End;
            scan += 1;
        }

        var children = ParseBlocks(string.Join("\n", inner), arm).Select(entry => entry.Node).ToArray();
        block = new MarkdownParsedBlock(
            new MarkdownTextNode("blockquote", Children: children),
            first.Start + indent,
            endOffset);
        next = scan;
        return true;
    }

    private readonly record struct ListMarker(int ContentStart, bool Ordered, char Bullet);

    private static bool TryGetListMarker(string line, out ListMarker marker)
    {
        var indent = LeadingSpaces(line);
        if (indent > MaximumIndent || indent >= line.Length)
        {
            marker = default;
            return false;
        }

        var cursor = indent;
        var bullet = line[cursor];
        if (ListBullets.Contains(bullet) && cursor + 1 < line.Length && char.IsWhiteSpace(line[cursor + 1]))
        {
            marker = new ListMarker(cursor + 2, false, bullet);
            return true;
        }

        if (char.IsAsciiDigit(bullet))
        {
            var digits = 0;
            while (cursor < line.Length && char.IsAsciiDigit(line[cursor]))
            {
                digits += 1;
                cursor += 1;
            }
            if (digits is >= 1 and <= 9 && cursor + 1 < line.Length
                && line[cursor] is '.' or ')' && char.IsWhiteSpace(line[cursor + 1]))
            {
                marker = new ListMarker(cursor + 2, true, line[cursor]);
                return true;
            }
        }

        marker = default;
        return false;
    }

    private static bool TryParseList(
        IReadOnlyList<SourceLine> lines,
        int index,
        MarkdownParseArm arm,
        out MarkdownParsedBlock block,
        out int next)
    {
        var first = lines[index];
        if (!TryGetListMarker(first.Text, out var firstMarker))
        {
            block = null!;
            next = index;
            return false;
        }

        var items = new List<MarkdownTextNode>();
        var scan = index;
        var endOffset = first.End;
        while (scan < lines.Count)
        {
            var line = lines[scan];
            if (!TryGetListMarker(line.Text, out var marker) || marker.Ordered != firstMarker.Ordered)
            {
                var indent = LeadingSpaces(line.Text);
                if (IsBlank(line.Text) || indent < firstMarker.ContentStart)
                {
                    if (scan == index)
                    {
                        block = null!;
                        next = index;
                        return false;
                    }
                    break;
                }

                items[^1] = AppendInlineChild(items[^1], line.Text.Trim(), arm);
                endOffset = line.End;
                scan += 1;
                continue;
            }

            var text = line.Text[marker.ContentStart..];
            items.Add(new MarkdownTextNode("listItem", Children: ParseInlineChildren(text, arm)));
            endOffset = line.End;
            scan += 1;
        }

        block = new MarkdownParsedBlock(
            new MarkdownTextNode("list", Children: items.ToArray()),
            first.Start + LeadingSpaces(first.Text),
            endOffset);
        next = scan;
        return true;
    }

    private static MarkdownTextNode AppendInlineChild(MarkdownTextNode item, string text, MarkdownParseArm arm)
    {
        var children = item.Children is null
            ? new List<MarkdownTextNode>()
            : new List<MarkdownTextNode>(item.Children);
        children.Add(new MarkdownTextNode("text", Value: "\n" + text));
        return item with { Children = children };
    }

    private static MarkdownParsedBlock ParseParagraph(
        IReadOnlyList<SourceLine> lines,
        ref int index,
        MarkdownParseArm arm)
    {
        var first = lines[index];
        var texts = new List<string>();
        var endOffset = first.End;
        while (index < lines.Count)
        {
            var line = lines[index];
            if (IsBlank(line.Text)) break;
            if (texts.Count > 0 && StartsNewBlock(line)) break;
            texts.Add(line.Text.Trim());
            endOffset = line.End;
            index += 1;
        }

        var value = string.Join("\n", texts);
        return new MarkdownParsedBlock(
            new MarkdownTextNode("paragraph", Children: ParseInlineChildren(value, arm)),
            first.Start + LeadingSpaces(first.Text),
            endOffset);
    }

    private static bool StartsNewBlock(SourceLine line)
    {
        var text = line.Text[LeadingSpaces(line.Text)..];
        return text.StartsWith('#') || text.StartsWith('>') || text.StartsWith("```", StringComparison.Ordinal)
            || text.StartsWith("~~~", StringComparison.Ordinal) || text.StartsWith("$$", StringComparison.Ordinal)
            || IsThematicBreak(line.Text) || TryGetListMarker(line.Text, out _);
    }

    private static List<MarkdownTextNode> ParseInlineChildren(string text, MarkdownParseArm arm)
    {
        var children = new List<MarkdownTextNode>();
        var pending = new StringBuilder();
        var index = 0;

        void Flush()
        {
            if (pending.Length == 0) return;
            children.Add(new MarkdownTextNode("text", Value: pending.ToString()));
            pending.Clear();
        }

        while (index < text.Length)
        {
            var ch = text[index];
            if (ch == '\\' && index + 1 < text.Length)
            {
                pending.Append(text[index + 1]);
                index += 2;
                continue;
            }

            if (ch == '`')
            {
                var run = CountRun(text, index, '`');
                var close = FindBacktickClose(text, index + run, run);
                if (close >= 0)
                {
                    Flush();
                    children.Add(new MarkdownTextNode("inlineCode", Value: text[(index + run)..close]));
                    index = close + run;
                    continue;
                }
            }

            if (ch == '!' && index + 1 < text.Length && text[index + 1] == '[' && TryParseBracket(text, index + 1, out var alt, out var url, out var bracketEnd))
            {
                Flush();
                children.Add(new MarkdownTextNode("image", Alt: alt, Value: url));
                index = bracketEnd;
                continue;
            }

            if (ch == '[' && TryParseBracket(text, index, out var label, out var target, out var linkEnd))
            {
                Flush();
                children.Add(new MarkdownTextNode(
                    "link",
                    Alt: target,
                    Children: ParseInlineChildren(label, arm)));
                index = linkEnd;
                continue;
            }

            if (ch == '*' || ch == '_' || ch == '~')
            {
                var length = CountRun(text, index, ch);
                var delimiter = ch == '~' ? "~~" : new string(ch, Math.Min(length, 2));
                var isStrong = ch != '~' && length >= 2;
                var effective = isStrong || ch == '~' ? 2 : 1;
                var open = index + effective;
                var close = FindAttentionClose(text, open, ch, effective, isStrong || ch == '~');
                if (close >= 0)
                {
                    Flush();
                    var type = ch == '~' ? "delete" : isStrong ? "strong" : "emphasis";
                    children.Add(new MarkdownTextNode(
                        type,
                        Children: ParseInlineChildren(text[open..close], arm)));
                    index = close + effective;
                    continue;
                }
                _ = delimiter;
            }

            if (ch == '$' && UsesMath(arm))
            {
                var close = text.IndexOf('$', index + 1);
                if (close > index + 1)
                {
                    Flush();
                    children.Add(new MarkdownTextNode("inlineMath", Value: text[(index + 1)..close]));
                    index = close + 1;
                    continue;
                }
            }

            if (ch == '\n' && pending.Length >= 2 && pending[^1] == ' ' && pending[^2] == ' ')
            {
                pending.Length -= 2;
                Flush();
                children.Add(new MarkdownTextNode("break"));
                index += 1;
                continue;
            }

            pending.Append(ch);
            index += 1;
        }

        Flush();
        return children;
    }

    private static int CountRun(string text, int start, char value)
    {
        var count = 0;
        while (start + count < text.Length && text[start + count] == value) count += 1;
        return count;
    }

    private static int FindBacktickClose(string text, int start, int run)
    {
        for (var index = start; index < text.Length;)
        {
            if (text[index] != '`')
            {
                index += 1;
                continue;
            }
            var length = CountRun(text, index, '`');
            if (length == run) return index;
            index += length;
        }
        return -1;
    }

    private static int FindAttentionClose(
        string text,
        int start,
        char marker,
        int length,
        bool requireRun)
    {
        for (var index = start; index + length <= text.Length; index += 1)
        {
            if (text[index] != marker) continue;
            if (requireRun && CountRun(text, index, marker) < length) continue;
            var previous = index == 0 ? '\0' : text[index - 1];
            var next = index + length >= text.Length ? '\0' : text[index + length];
            if (index == start) continue;
            if (char.IsWhiteSpace(previous) || previous == '\0') continue;
            var commonClose = next == '\0' || char.IsWhiteSpace(next) || IsPunctuation(next);
            var cjkClose = length >= 2 && IsPunctuation(previous) && IsCjk(next);
            if (commonClose || cjkClose) return index;
        }
        return -1;
    }

    private static bool TryParseBracket(
        string text,
        int open,
        out string label,
        out string url,
        out int end)
    {
        var close = text.IndexOf(']', open + 1);
        if (close < 0 || close + 1 >= text.Length || text[close + 1] != '(')
        {
            label = string.Empty;
            url = string.Empty;
            end = open + 1;
            return false;
        }

        var targetStart = close + 2;
        var targetEnd = text.IndexOf(')', targetStart);
        if (targetEnd < 0)
        {
            label = string.Empty;
            url = string.Empty;
            end = open + 1;
            return false;
        }

        label = text[(open + 1)..close];
        url = text[targetStart..targetEnd];
        end = targetEnd + 1;
        return true;
    }

    private static bool IsPunctuation(char value)
    {
        if (value == '\0') return false;
        var category = System.Globalization.CharUnicodeInfo.GetUnicodeCategory(value);
        return category is System.Globalization.UnicodeCategory.ConnectorPunctuation
            or System.Globalization.UnicodeCategory.DashPunctuation
            or System.Globalization.UnicodeCategory.OpenPunctuation
            or System.Globalization.UnicodeCategory.ClosePunctuation
            or System.Globalization.UnicodeCategory.InitialQuotePunctuation
            or System.Globalization.UnicodeCategory.FinalQuotePunctuation
            or System.Globalization.UnicodeCategory.OtherPunctuation;
    }

    private static bool IsCjk(char value) => value switch
    {
        >= '\u3400' and <= '\u9FFF' => true,
        >= '\u3040' and <= '\u30FF' => true,
        >= '\uAC00' and <= '\uD7AF' => true,
        >= '\u3100' and <= '\u312F' => true,
        _ => false,
    };
}
