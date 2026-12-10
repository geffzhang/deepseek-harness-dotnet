namespace Dsh.Infra;

using System.Text.RegularExpressions;

/// <summary>投影所需的最小 Markdown 树节点；解析由调用方负责。</summary>
public sealed record MarkdownTextNode(
    string Type,
    string? Value = null,
    string? Alt = null,
    IReadOnlyList<MarkdownTextNode>? Children = null);

/// <summary>纯文本投影的边界。</summary>
public enum MarkdownPlainTextMode
{
    /// <summary>整个文档。</summary>
    All,
    /// <summary>第一条可见行。</summary>
    FirstLine,
    /// <summary>第一个语义段落。</summary>
    FirstParagraph,
}

/// <summary>
/// 从上游 plain-text.ts 剥出的树投影：去掉呈现标记，保留原始 HTML、链接文案与图片 alt。
/// 不含 parseGfm，也不解析 Markdown 源码。
/// </summary>
public static partial class MarkdownPlainTextProjection
{
    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespaceRun();

    [GeneratedRegex(@"\n{3,}", RegexOptions.CultureInvariant)]
    private static partial Regex BlankLineRun();

    /// <summary>按 mode 投影整棵树。</summary>
    public static string Extract(MarkdownTextNode root, MarkdownPlainTextMode mode = MarkdownPlainTextMode.All)
    {
        var all = FullText(root);
        return mode switch
        {
            MarkdownPlainTextMode.All => all,
            MarkdownPlainTextMode.FirstLine => FirstNonEmptyLine(all),
            MarkdownPlainTextMode.FirstParagraph => FindFirstParagraph(root) ?? FirstNonEmptyLine(all),
            _ => all,
        };
    }

    /// <summary>行内节点投影：代码保留源码，图片取 alt，换行保留，HTML 逐字保留。</summary>
    public static string InlineText(MarkdownTextNode node)
    {
        return node.Type switch
        {
            "text" or "inlineCode" or "code" or "html" => node.Value ?? string.Empty,
            "image" or "imageReference" => node.Alt ?? string.Empty,
            "break" => "\n",
            _ => node.Children is null ? string.Empty : string.Concat(node.Children.Select(InlineText)),
        };
    }

    /// <summary>把连续空白压成单个空格并去掉首尾。</summary>
    public static string CompactInline(string text) => WhitespaceRun().Replace(text, " ").Trim();

    /// <summary>块节点投影：块之间空行、列表逐项、表格行按制表符分隔。</summary>
    public static string BlockText(MarkdownTextNode node)
    {
        switch (node.Type)
        {
            case "root":
            case "blockquote":
                return JoinBlocks(node, "\n\n");
            case "paragraph":
            case "heading":
                return CompactInline(InlineText(node));
            case "code":
                return (node.Value ?? string.Empty).Trim();
            case "list":
                return JoinBlocks(node, "\n");
            case "listItem":
                return JoinBlocks(node, " ");
            case "table":
                return JoinBlocks(node, "\n");
            case "tableRow":
                return node.Children is null
                    ? string.Empty
                    : string.Join("\t", node.Children.Select(BlockText));
            case "tableCell":
                return CompactInline(InlineText(node));
            case "html":
                return node.Value ?? string.Empty;
            case "thematicBreak":
            case "definition":
                return string.Empty;
            default:
                return CompactInline(InlineText(node));
        }
    }

    /// <summary>深度优先找第一个非空段落；没有则返回 null。</summary>
    public static string? FindFirstParagraph(MarkdownTextNode node)
    {
        if (node.Type == "paragraph")
        {
            var text = CompactInline(InlineText(node));
            if (text.Length > 0) return text;
        }

        if (node.Children is not null)
        {
            foreach (var child in node.Children)
            {
                var text = FindFirstParagraph(child);
                if (text is not null) return text;
            }
        }
        return null;
    }

    /// <summary>全文档投影后逐行 trim、折叠三段以上空行，再去掉首尾空白。</summary>
    public static string FullText(MarkdownTextNode root)
    {
        var lines = BlockText(root).Split('\n').Select(line => line.Trim());
        return BlankLineRun().Replace(string.Join("\n", lines), "\n\n").Trim();
    }

    private static string JoinBlocks(MarkdownTextNode node, string separator)
    {
        if (node.Children is null) return string.Empty;
        return string.Join(separator, node.Children.Select(BlockText).Where(text => text.Length > 0));
    }

    private static string FirstNonEmptyLine(string text)
    {
        foreach (var line in text.Split('\n'))
        {
            if (line.Length > 0) return line;
        }
        return string.Empty;
    }
}
