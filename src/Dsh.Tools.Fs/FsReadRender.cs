namespace Dsh.Tools.Fs;

using System.Text;

using Dsh.Fs;

/// <summary>文件里的一行：1 基行号 ＋ 去掉行尾换行的文本。</summary>
/// <param name="Number">文件自己的 1 基行号（窗口不从 1 重数）。</param>
/// <param name="Text">行文本，已去掉行尾换行、已按单行上限截断。</param>
public sealed record FileTextLine(long Number, string Text);

/// <summary>一次读窗口的请求（上游 <c>ReadWindow</c>；调用方已套过默认值与上限）。</summary>
/// <param name="Offset">1 基首行。</param>
/// <param name="Limit">最多返回多少行。</param>
/// <param name="MaxLineLength">单行最多多少字符；溢出截断并加后缀。</param>
/// <param name="MaxBytes">所选输出合计最多多少字节；溢出即停并标记。</param>
public sealed record ReadWindow(long Offset, long Limit, int MaxLineLength, int MaxBytes);

/// <summary>窗口的结果。</summary>
/// <param name="Lines">已编号的行。</param>
/// <param name="TotalLines">文件的**精确**总行数。</param>
/// <param name="TruncatedByBytes">是否撞到字节上限。</param>
public sealed record WindowResult(IReadOnlyList<FileTextLine> Lines, long TotalLines, bool TruncatedByBytes);

/// <summary>一次读的可渲染结果（上游 <c>FileReadOutcome</c>）。</summary>
/// <param name="Offset">请求的 1 基首行。</param>
/// <param name="Lines">已编号的行。</param>
/// <param name="TotalLines">精确总行数。</param>
/// <param name="TruncatedByBytes">是否撞到字节上限。</param>
public sealed record FileReadOutcome(
    long Offset,
    IReadOnlyList<FileTextLine> Lines,
    long TotalLines,
    bool TruncatedByBytes = false);

/// <summary>`read` 的呈现元数据（上游 <c>FsReadMeta</c>，随结果落盘、回放时重建卡片）。</summary>
/// <param name="Path">模型可见路径。</param>
/// <param name="Offset">1 基首行（行列表为空时也保留）。</param>
/// <param name="Lines">窗口内的行。</param>
/// <param name="TotalLines">精确总行数。</param>
/// <param name="Lang">语法高亮提示；纯文本时为 <see langword="null"/>。</param>
public sealed record FsReadMeta(
    string Path,
    long Offset,
    IReadOnlyList<FileTextLine> Lines,
    long TotalLines,
    string? Lang = null);

/// <summary>
/// 读的呈现层：把后端解码出来的文本切成有界的、带行号的窗口，并渲染成模型可见信封
/// （上游 <c>tool-fs/src/read-render.ts</c>，244 行）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它按块扫描，而且**当前行本身就截断**。</b> 上游原话：*"Chunk scanning caps the current line,
/// so even one newline-free giant line cannot grow memory without bound."* 一个没有换行的大文件
/// 如果先把整行攒进缓冲再截断，缓冲就已经是整份文件了。
/// </para>
/// <para>
/// <b>三个上限叠加，优先级不能换。</b> 行数（<c>limit</c>）→ 字节（<c>maxBytes</c>，撞上就**停**）
/// → 单行（<c>maxLineLength</c>，先截断再算字节）。顺序一换，同样的输入就会给出不同的
/// <c>truncatedByBytes</c> 与不同的续读提示。
/// </para>
/// </remarks>
public static class FsReadRender
{
    /// <summary>单行默认上限（上游 <c>READ_MAX_LINE_LENGTH</c>）。</summary>
    public const int DefaultMaxLineLength = 2000;

    /// <summary>所选输出的默认字节上限（上游 <c>READ_MAX_BYTES</c>，50 KiB）。</summary>
    public const int DefaultMaxBytes = 50 * 1024;

    /// <summary>把（可能是流的）文本块切成一个窗口。</summary>
    /// <param name="chunks">按文件顺序的解码文本块；块边界没有语义。</param>
    /// <param name="request">已套过默认值与上限的窗口。</param>
    /// <param name="displayPath">错误消息里的展示路径。</param>
    /// <returns>带行号的窗口、扫到的精确总行数、是否撞字节上限。</returns>
    /// <exception cref="FsError">请求的 <paramref name="request"/>.Offset 落在 EOF 之后（<c>FS_NOT_FOUND</c>）。</exception>
    public static async Task<WindowResult> BuildWindowAsync(
        IAsyncEnumerable<string> chunks,
        ReadWindow request,
        string displayPath)
    {
        ArgumentNullException.ThrowIfNull(chunks);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(displayPath);

        var lines = new List<FileTextLine>();
        long totalLines = 0;
        long outputBytes = 0;
        var truncated = false;

        // ⚠️ 一个字符就够证明这一行溢出：缓冲因此被钉在 maxLineLength + 1，与文件大小无关。
        var cap = request.MaxLineLength + 1;
        var buffer = new StringBuilder(cap + 1);

        void Append(string segment)
        {
            if (buffer.Length >= cap)
            {
                return;
            }

            _ = buffer.Append(segment);
            if (buffer.Length > cap)
            {
                _ = buffer.Remove(cap, buffer.Length - cap);
            }
        }

        void Flush()
        {
            var raw = buffer.ToString();
            if (raw.EndsWith('\r'))
            {
                raw = raw[..^1];
            }

            ConsumeLine(raw);
            _ = buffer.Clear();
        }

        void ConsumeLine(string rawLine)
        {
            totalLines++;
            if (truncated || totalLines < request.Offset || lines.Count >= request.Limit)
            {
                return;
            }

            var text = TruncateLine(rawLine, request.MaxLineLength);
            var bytes = Encoding.UTF8.GetByteCount(text) + (lines.Count > 0 ? 1 : 0);
            if (outputBytes + bytes > request.MaxBytes)
            {
                truncated = true;
                return;
            }

            outputBytes += bytes;
            lines.Add(new FileTextLine(totalLines, text));
        }

        await foreach (var chunk in chunks.ConfigureAwait(false))
        {
            var start = 0;
            int newline;
            while ((newline = chunk.IndexOf('\n', start)) >= 0)
            {
                Append(chunk[start..newline]);
                Flush();
                start = newline + 1;
            }

            Append(chunk[start..]);
        }

        if (buffer.Length > 0)
        {
            Flush();
        }

        // ⚠️ 只在**没撞字节上限**时判"offset 越界"：撞了上限说明我们提前停了，
        //    此时"没有更多行"是我们的限制造成的，不是文件真的到头了。
        return !truncated
            && request.Offset > totalLines
            && !(totalLines == 0 && request.Offset == 1)
            ? throw new FsError(
                $"offset {request.Offset} is out of range for \"{displayPath}\" ({totalLines} lines)",
                FsErrorCodes.NotFound)
            : new WindowResult(lines, totalLines, truncated);
    }

    /// <summary>把一次读渲染成带行号的模型可见信封（上游 <c>formatReadOutput</c>）。</summary>
    /// <param name="displayPath">后端解析出来的展示路径。</param>
    /// <param name="outcome">要渲染的窗口。</param>
    /// <returns>信封正文：编号行 ＋ 续读／到头页脚。</returns>
    public static string FormatReadOutput(string displayPath, FileReadOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(displayPath);
        ArgumentNullException.ThrowIfNull(outcome);

        var endLine = outcome.Lines.Count > 0
            ? outcome.Lines[^1].Number
            : Math.Max(0, outcome.Offset - 1);

        string footer;
        if (outcome.TruncatedByBytes)
        {
            // ⚠️ 撞字节上限时**不报总行数**：它可能还没扫完，报出来会让人以为那就是全部。
            footer = $"(Output capped. Showing lines {outcome.Offset}-{endLine}. Use offset={endLine + 1} to continue.)";
        }
        else if (endLine < outcome.TotalLines)
        {
            footer = $"(Showing lines {outcome.Offset}-{endLine} of {outcome.TotalLines}. Use offset={endLine + 1} to continue.)";
        }
        else
        {
            footer = $"(End of file - total {outcome.TotalLines} lines)";
        }

        var body = outcome.Lines.Count > 0
            ? string.Join('\n', outcome.Lines.Select(line => $"{line.Number}: {line.Text}")) + "\n\n" + footer
            : footer;

        return "<path>" + displayPath + "</path>\n<type>file</type>\n<content>\n" + body + "\n</content>";
    }

    /// <summary>把不透明的结果元数据窄化成一份可渲染的读窗口（上游 <c>readMetaFromMeta</c>）。</summary>
    /// <param name="meta">结果元数据（活的或回放的）。</param>
    /// <returns>校验过的窗口；缺席、形状不对或语义不合法时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>坏数据退回通用卡片，不抛。</b> 元数据来自会话日志——回放一段旧输出时抛出去等于
    /// 一次重放就把 UI 打死。除了形状，还要验语义：行号必须**严格递增**、不得小于 <c>offset</c>、
    /// 不得超过 <c>totalLines</c>——否则卡片会把行号标错或把总数报多。
    /// </remarks>
    public static FsReadMeta? ReadMetaFromMeta(object? meta)
    {
        if (meta is not IReadOnlyDictionary<string, object?> map)
        {
            return null;
        }

        if ((map.TryGetValue("path", out var path) ? path as string : null) is not { } displayPath
            || !TryInteger(map, "offset", out var offset)
            || !TryInteger(map, "totalLines", out var totalLines))
        {
            return null;
        }

        if (offset < 1 || totalLines < 0)
        {
            return null;
        }

        if (!map.TryGetValue("lines", out var raw) || raw is not IEnumerable<object?> entries)
        {
            return null;
        }

        var lines = new List<FileTextLine>();
        long previous = offset - 1;
        foreach (var entry in entries)
        {
            if (entry is not IReadOnlyDictionary<string, object?> line
                || !TryInteger(line, "number", out var number)
                || (line.TryGetValue("text", out var text) ? text as string : null) is not { } body)
            {
                return null;
            }

            // 1 基、严格递增、不得越过总数——三条一起才排除"标错号"和"多报总数"。
            if (number <= previous || number > totalLines)
            {
                return null;
            }

            previous = number;
            lines.Add(new FileTextLine(number, body));
        }

        if (map.TryGetValue("lang", out var rawLang) && rawLang is not null and not string)
        {
            return null;
        }

        return new FsReadMeta(displayPath, offset, lines, totalLines, rawLang as string);
    }

    /// <summary>截断一行并加上说明后缀（上游 <c>truncateLine</c>）。</summary>
    /// <param name="line">原始行。</param>
    /// <param name="maxLineLength">单行上限。</param>
    /// <returns>截断后的行。</returns>
    private static string TruncateLine(string line, int maxLineLength) =>
        line.Length > maxLineLength
            ? line[..maxLineLength] + $"... (line truncated to {maxLineLength} chars)"
            : line;

    /// <summary>从一个不透明字典里读整数。</summary>
    /// <param name="map">字典。</param>
    /// <param name="key">键。</param>
    /// <param name="value">读到的值。</param>
    /// <returns>存在且是整数为 <see langword="true"/>。</returns>
    private static bool TryInteger(IReadOnlyDictionary<string, object?> map, string key, out long value)
    {
        value = 0;
        if (!map.TryGetValue(key, out var raw))
        {
            return false;
        }

        switch (raw)
        {
            case int i: value = i; return true;
            case long l: value = l; return true;
            case double d when double.IsInteger(d): value = (long)d; return true;
            default: return false;
        }
    }
}
