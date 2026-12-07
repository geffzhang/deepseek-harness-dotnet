namespace Dsh.Infra;

/// <summary>tool-web 里 HTML→Markdown 的纯规则面。</summary>
public static class WebFetchHtmlRules
{
    /// <summary>词法元素栈的深度上限。</summary>
    public const int MaxConversionDepth = 512;

    private static readonly HashSet<string> VoidElements = new(StringComparer.Ordinal)
    {
        "area", "base", "br", "col", "embed", "hr", "img", "input",
        "link", "meta", "param", "source", "track", "wbr",
    };

    private static readonly HashSet<string> RawTextElements = new(StringComparer.Ordinal)
    {
        "script", "style", "noscript",
    };

    /// <summary>渲染一个 GFM 表格单元格；不展开 colspan。</summary>
    public static string RenderTableCell(string content, int index)
    {
        var escaped = content.Trim()
            .Replace("\n\r", "<br>", StringComparison.Ordinal)
            .Replace("\n", "<br>", StringComparison.Ordinal)
            .Replace("|", "\\|", StringComparison.Ordinal)
            .PadRight(3);
        var prefix = index == 0 ? "| " : " ";
        return $"{prefix}{escaped} |";
    }

    /// <summary>把单元格对齐属性映成 GFM 分隔行标记。</summary>
    public static string TableBorder(string? alignment) => alignment?.ToLowerInvariant() switch
    {
        "left" => ":---",
        "right" => "---:",
        "center" => ":---:",
        _ => "---",
    };

    /// <summary>在 raw-text 里找结束标签；名字后面必须是标签边界。</summary>
    public static int FindRawTextEnd(string lowerHtml, string name, int from)
    {
        var prefix = "</" + name;
        var candidate = lowerHtml.IndexOf(prefix, from, StringComparison.Ordinal);
        while (candidate != -1)
        {
            var next = candidate + prefix.Length;
            if (next >= lowerHtml.Length) return candidate;
            var boundary = lowerHtml[next];
            if (boundary is '>' or '/' || char.IsWhiteSpace(boundary)) return candidate;
            candidate = lowerHtml.IndexOf(prefix, next, StringComparison.Ordinal);
        }
        return -1;
    }

    /// <summary>保守地判断 HTML 的词法嵌套是否越过转换深度。</summary>
    public static bool ExceedsConversionDepth(string html)
    {
        var lower = html.ToLowerInvariant();
        var stack = new List<string>();
        var offset = 0;
        var inComment = false;

        while (offset < html.Length)
        {
            var start = html.IndexOf('<', offset);
            if (inComment)
            {
                var commentEnd = html.IndexOf("-->", offset, StringComparison.Ordinal);
                if (commentEnd != -1 && (start == -1 || commentEnd < start))
                {
                    inComment = false;
                    offset = commentEnd + 3;
                    continue;
                }
            }
            if (start == -1) break;
            if (!inComment && html.AsSpan(start).StartsWith("<!--", StringComparison.Ordinal))
            {
                inComment = true;
                offset = start + 4;
                continue;
            }

            var cursor = start + 1;
            var closing = cursor < html.Length && html[cursor] == '/';
            if (closing) cursor += 1;
            var nameStart = cursor;
            while (cursor < html.Length && IsTagNameChar(html[cursor])) cursor += 1;
            if (cursor == nameStart || !IsAsciiLetter(html[nameStart]))
            {
                offset = start + 1;
                continue;
            }

            var name = lower[nameStart..cursor];
            char? quote = null;
            while (cursor < html.Length)
            {
                var ch = html[cursor];
                cursor += 1;
                if (quote is not null)
                {
                    if (ch == quote) quote = null;
                }
                else if (ch is '"' or '\'')
                {
                    quote = ch;
                }
                else if (ch == '>')
                {
                    break;
                }
            }
            if (cursor == 0 || html[cursor - 1] != '>') break;

            if (closing)
            {
                if (!inComment && stack.Count > 0 && stack[^1] == name) stack.RemoveAt(stack.Count - 1);
            }
            else
            {
                var last = cursor - 2;
                while (last >= 0 && char.IsWhiteSpace(html[last])) last -= 1;
                if (!VoidElements.Contains(name) && (last < 0 || html[last] != '/'))
                {
                    stack.Add(name);
                    if (stack.Count > MaxConversionDepth) return true;
                    if (!inComment && RawTextElements.Contains(name))
                    {
                        var end = FindRawTextEnd(lower, name, cursor);
                        if (end == -1) break;
                        offset = end;
                        continue;
                    }
                }
            }
            offset = cursor;
        }
        return false;
    }

    private static bool IsTagNameChar(char ch) => char.IsAsciiLetterOrDigit(ch) || ch == '-';

    private static bool IsAsciiLetter(char ch) => char.IsAsciiLetter(ch);
}
