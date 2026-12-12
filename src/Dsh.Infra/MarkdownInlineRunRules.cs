namespace Dsh.Infra;

/// <summary>行内 Markdown 投到 Run 的样式位；只覆盖最小 Avalonia 竖切用到的通道。</summary>
[Flags]
public enum MarkdownInlineRunStyle
{
    None = 0,
    Bold = 1 << 0,
    Italic = 1 << 1,
    Strikethrough = 1 << 2,
    Monospace = 1 << 3,
    Link = 1 << 4,
}

/// <summary>一段可见文本及其样式位；不是 DOM/React 节点。</summary>
public sealed record MarkdownInlineRun(string Text, MarkdownInlineRunStyle Style);

/// <summary>
/// 把 Markdown 行内树投影成有序 Run。strong/emphasis/delete/link 累加样式位，
/// inlineCode 归一化行尾并打等宽位，break 产换行，image 取 alt，inlineMath 逐字保留。
/// 不是 KaTeX、外链跳转、图片加载或 CSS 等价。
/// </summary>
public static class MarkdownInlineRunRules
{
    /// <summary>与上游 inlineCode 一致：CRLF/CR/LF 都变成单个空格。</summary>
    public static string InlineCodeText(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return value
            .Replace("\r\n", " ", StringComparison.Ordinal)
            .Replace('\r', ' ')
            .Replace('\n', ' ');
    }

    /// <summary>投影节点及其后代；空文本不产 Run。</summary>
    public static IReadOnlyList<MarkdownInlineRun> Project(MarkdownTextNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        var runs = new List<MarkdownInlineRun>();
        Add(node, MarkdownInlineRunStyle.None, runs);
        return runs;
    }

    private static void Add(
        MarkdownTextNode node,
        MarkdownInlineRunStyle style,
        List<MarkdownInlineRun> runs)
    {
        switch (node.Type)
        {
            case "text":
                Emit(node.Value, style, runs);
                return;
            case "inlineCode":
                Emit(InlineCodeText(node.Value ?? string.Empty), style | MarkdownInlineRunStyle.Monospace, runs);
                return;
            case "image":
            case "imageReference":
                Emit(node.Alt, style, runs);
                return;
            case "break":
                Emit("\n", style, runs);
                return;
            case "inlineMath":
                Emit(node.Value, style, runs);
                return;
            case "strong":
                AddChildren(node, style | MarkdownInlineRunStyle.Bold, runs);
                return;
            case "emphasis":
                AddChildren(node, style | MarkdownInlineRunStyle.Italic, runs);
                return;
            case "delete":
                AddChildren(node, style | MarkdownInlineRunStyle.Strikethrough, runs);
                return;
            case "link":
            case "linkReference":
                AddChildren(node, style | MarkdownInlineRunStyle.Link, runs);
                return;
            case "root":
            case "inline":
            case "paragraph":
            case "heading":
            case "blockquote":
            case "list":
            case "listItem":
                AddChildren(node, style, runs);
                return;
            default:
                return;
        }
    }

    private static void AddChildren(
        MarkdownTextNode node,
        MarkdownInlineRunStyle style,
        List<MarkdownInlineRun> runs)
    {
        if (node.Children is null) return;
        foreach (var child in node.Children) Add(child, style, runs);
    }

    private static void Emit(string? text, MarkdownInlineRunStyle style, List<MarkdownInlineRun> runs)
    {
        if (string.IsNullOrEmpty(text)) return;
        runs.Add(new MarkdownInlineRun(text, style));
    }
}
