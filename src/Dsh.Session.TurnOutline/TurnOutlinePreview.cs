namespace Dsh.Session.TurnOutline;

using System.Text;

using Dsh.Ai;

/// <summary>
/// 纲目预览纯函数（上游 <c>projection.ts</c> 的 <c>preview</c> 与两个预算常量）。
/// </summary>
/// <remarks>
/// <para>
/// <b>逐块拼接、空白折叠、超预算带省略号。</b> 单块超过 <c>limit * 2</c> 只读前
/// <c>limit * 2</c> 个 UTF-16 码元并标记"还有未读"，因为折叠在每条消息事件上都会跑，
/// 一条数兆字节的块不能被整段拼接与正则归一化。
/// </para>
/// <para>
/// <b>空白集合按 JavaScript 的 <c>\s</c> 算</b>（<see cref="JsText.IsWhitespace"/>），
/// 不用 <c>char.IsWhiteSpace</c> 或正则 <c>\s</c>：BOM 与 NEL 上的分歧会改变预览长度。
/// 省略号是 U+2026。
/// </para>
/// </remarks>
internal static class TurnOutlinePreview
{
    /// <summary>提示预算：纲目卡片一行（上游 <c>PROMPT_PREVIEW_LIMIT</c>）。</summary>
    public const int PromptPreviewLimit = 50;

    /// <summary>回复预算：纲目卡片三行（上游 <c>RESPONSE_PREVIEW_LIMIT</c>）。</summary>
    public const int ResponsePreviewLimit = 120;

    /// <summary>把消息内容块压成至多 <paramref name="limit"/> 个码元的预览。</summary>
    /// <param name="content">消息内容块。</param>
    /// <param name="limit">字符预算。</param>
    /// <returns>预览文本。</returns>
    public static string Preview(IReadOnlyList<ContentBlock> content, int limit)
    {
        ArgumentNullException.ThrowIfNull(content);

        var text = string.Empty;
        var unread = false;
        foreach (var block in content)
        {
            if (block is not TextBlock textBlock)
            {
                continue;
            }

            if (text.Length >= limit * 2)
            {
                unread = true;
                break;
            }

            var clipped = textBlock.Text.Length > limit * 2;
            var chunk = clipped ? JsText.Slice(textBlock.Text, 0, limit * 2) : textBlock.Text;
            text += text.Length == 0 ? chunk : " " + chunk;
            if (clipped)
            {
                unread = true;
                break;
            }
        }

        var normalized = CollapseWhitespace(text);
        if (normalized.Length > limit - 1)
        {
            return TrimEnd(JsText.Slice(normalized, 0, limit - 1)) + "…";
        }

        return unread ? normalized + "…" : normalized;
    }

    /// <summary>复现 <c>text.replace(/\s+/g, ' ').trim()</c>（按 JS 空白集合）。</summary>
    /// <param name="text">输入。</param>
    /// <returns>折叠并去掉首尾空白后的文本。</returns>
    private static string CollapseWhitespace(string text)
    {
        var builder = new StringBuilder(text.Length);
        var pendingSpace = false;
        foreach (var c in text)
        {
            if (JsText.IsWhitespace(c))
            {
                pendingSpace = true;
                continue;
            }

            if (pendingSpace && builder.Length > 0)
            {
                builder.Append(' ');
            }

            pendingSpace = false;
            builder.Append(c);
        }

        return builder.ToString();
    }

    /// <summary>复现 <c>String.prototype.trimEnd()</c>（按 JS 空白集合）。</summary>
    /// <param name="value">输入。</param>
    /// <returns>去掉结尾 JS 空白的字符串。</returns>
    private static string TrimEnd(string value)
    {
        var end = value.Length;
        while (end > 0 && JsText.IsWhitespace(value[end - 1]))
        {
            end--;
        }

        return end == value.Length ? value : value[..end];
    }
}
