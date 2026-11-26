namespace Dsh.Fs.Local;

using Dsh.Fs;

/// <summary>
/// 一次字面量编辑的结果（上游 <c>applyLiteralEdit</c> 的返回）。
/// </summary>
/// <param name="Content">编辑后的内容（**LF 规范化**）。</param>
/// <param name="Replacements">替换了多少处。</param>
public sealed record LiteralEditResult(string Content, int Replacements);

/// <summary>
/// 文件内容的行尾风格（上游 <c>LineEndings</c>）。
/// </summary>
public enum LineEndings
{
    /// <summary>只有 LF。</summary>
    Lf,

    /// <summary>以 CRLF 为主。</summary>
    Crlf,
}

/// <summary>
/// 字面量编辑与行尾规范化（上游 <c>packages/fs/fs-local/src/fsio.ts</c> 的
/// <c>applyLiteralEdit</c>／<c>normalizeLineEndings</c>／<c>restoreLineEndings</c>／
/// <c>countOccurrences</c>；判据 <c>tests/fsio.spec.ts</c> 的 <c>describe('applyLiteralEdit')</c> 6 条）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片边界：</b> <c>fs-local</c> 有 1271 行、155 条判据，绝大多数要**真实文件系统**
/// （<c>probe</c>／<c>listDirectory</c>／<c>writeFileAtomic</c>／<c>watch</c>／<c>readForEdit</c> 等）。
/// 本片只落**纯字符串的那一块**：字面量编辑与行尾处理。其余留后。
/// </para>
/// <para>
/// <b>⚠️ 判重（§470 落片时）：</b> 全仓 <c>ApplyLiteralEdit</c>／<c>NormalizeLineEndings</c>／
/// <c>RestoreLineEndings</c>／<c>CountOccurrences</c> 零引用；按**功能**再查
/// <c>FS_EDIT_NOT_FOUND</c>／<c>FS_AMBIGUOUS_EDIT</c>／<c>old_string</c> 也是零命中
/// （§467 的教训：只按导出名判重会漏）。
/// <para>
/// <b>后续：<c>RestoreLineEndings</c> 已被 §474 的 <c>LocalFsListTests</c> 复用</b>——
/// 这正是「纯字符串块该被别处拿去用」的样子，与本片判重意图一致。
/// </para>
/// </para>
/// <para>
/// <b>⚠️ 三条容易写错的规则：</b>
/// </para>
/// <list type="number">
/// <item>
/// <b>空查找串必须**先**单独拒绝。</b> 它的错误码与「找不到」相同（<c>FS_EDIT_NOT_FOUND</c>），
/// 但检查必须在前：<c>IndexOf("")</c> 永远返回 0，计数循环会**永远不前进**。
/// 上游注释写的是 <c>rejects an empty oldString without scanning forever</c>——
/// 「不死循环」才是这条的真正含义。
/// </item>
/// <item>
/// <b>查找与替换串都要先做行尾规范化。</b> 文件内容在读取时已被规整成 LF，而调用方给的
/// <c>old_string</c> 可能带 CRLF；不规范化就会「明明看得见却匹配不上」。
/// </item>
/// <item>
/// <b>非 <c>replaceAll</c> 时多处匹配必须抛 <c>FS_AMBIGUOUS_EDIT</c>。</b>
/// 静默只替换第一处是这类工具最危险的错误——它「成功」了，但改错了地方。
/// </item>
/// </list>
/// </remarks>
public static class LiteralEdit
{
    /// <summary>把内容里的 CRLF 全部规整成 LF（上游 <c>normalizeLineEndings</c>）。</summary>
    /// <param name="content">原始内容。</param>
    /// <returns>只剩 LF 的内容。</returns>
    /// <remarks>
    /// <b>只处理 CRLF → LF</b>，不动孤立的 CR——那与上游一致：孤立 CR 是罕见且语义不明的，
    /// 当成行尾处理会把二进制内容改坏。
    /// </remarks>
    public static string NormalizeLineEndings(string content)
    {
        ArgumentNullException.ThrowIfNull(content);
        return content.Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    /// <summary>把 LF 内容还原成给定的行尾风格（上游 <c>restoreLineEndings</c>）。</summary>
    /// <param name="content">LF 内容。</param>
    /// <param name="lineEndings">目标风格。</param>
    /// <returns>按目标风格写出内容。</returns>
    public static string RestoreLineEndings(string content, LineEndings lineEndings)
    {
        ArgumentNullException.ThrowIfNull(content);
        return lineEndings == LineEndings.Lf
            ? content
            : NormalizeLineEndings(content).Replace("\n", "\r\n", StringComparison.Ordinal);
    }

    /// <summary>统计一处字面量在内容里出现多少次（上游 <c>countOccurrences</c>）。</summary>
    /// <param name="content">要搜索的内容。</param>
    /// <param name="needle">要找的字面量；**必须非空**。</param>
    /// <returns>出现次数（**不重叠**计数）。</returns>
    /// <remarks>
    /// <b>计数不重叠：</b> 找到一处后从「它的末尾」继续，所以 <c>"aa"</c> 在 <c>"aaa"</c> 里算
    /// **一次**而不是两次。这与 <c>Replace</c> 的语义一致——否则「计数」与「替换」会分岔。
    /// </remarks>
    public static int CountOccurrences(string content, string needle)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(needle);

        if (needle.Length == 0)
        {
            throw new ArgumentException("needle must be non-empty", nameof(needle));
        }

        var count = 0;
        var index = 0;
        while (true)
        {
            var found = content.IndexOf(needle, index, StringComparison.Ordinal);
            if (found < 0)
            {
                return count;
            }

            count += 1;
            index = found + needle.Length;
        }
    }

    /// <summary>
    /// 对 **LF 规范化后**的内容应用一次字面量替换（上游 <c>applyLiteralEdit</c>）。
    /// </summary>
    /// <param name="content">当前文件内容，**已做 LF 规范化**。</param>
    /// <param name="oldString">要找的字面量；其中的 CRLF 在匹配前先规范成 LF。</param>
    /// <param name="newString">替换文本，同样先规范化。</param>
    /// <param name="replaceAll">替换每一处，而不是要求恰好一处。</param>
    /// <param name="displayPath">错误消息里给调用方看的路径。</param>
    /// <returns>编辑后的 LF 内容与替换处数。</returns>
    /// <exception cref="FsError">
    /// 查找串为空或找不到（<c>FS_EDIT_NOT_FOUND</c>）；多处匹配且未要求全替换（<c>FS_AMBIGUOUS_EDIT</c>）。
    /// </exception>
    public static LiteralEditResult Apply(
        string content,
        string oldString,
        string newString,
        bool replaceAll,
        string displayPath)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(oldString);
        ArgumentNullException.ThrowIfNull(newString);
        ArgumentNullException.ThrowIfNull(displayPath);

        var oldNormalized = NormalizeLineEndings(oldString);

        // ⚠️ 空查找串必须**先**拒绝：错误码与「找不到」相同，但检查必须在前——
        // `IndexOf("")` 永远返回 0，计数循环会永远不前进。
        if (oldNormalized.Length == 0)
        {
            throw new FsError("old_string must be a non-empty string", "FS_EDIT_NOT_FOUND");
        }

        var newNormalized = NormalizeLineEndings(newString);
        var replacements = CountOccurrences(content, oldNormalized);

        if (replacements == 0)
        {
            throw new FsError($"old_string was not found in \"{displayPath}\"", "FS_EDIT_NOT_FOUND");
        }

        if (!replaceAll && replacements > 1)
        {
            throw new FsError(
                $"old_string matched {replacements} times in \"{displayPath}\"; "
                + "provide a more specific old_string or set replace_all to true",
                "FS_AMBIGUOUS_EDIT");
        }

        return new LiteralEditResult(
            content.Replace(oldNormalized, newNormalized, StringComparison.Ordinal),
            replacements);
    }
}
