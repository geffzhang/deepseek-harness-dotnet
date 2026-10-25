namespace Dsh.Session.Persistence.Jsonl;

/// <summary>JSONL 会话日志的物理编码（上游 <c>JsonlCompression</c>）。</summary>
/// <remarks>
/// 上游是字符串联合 <c>'zstd' | 'none'</c>，本仓写成枚举：字符串字段会允许第三个值，
/// 而"第三种压缩方式"在上游表达不出来。配置文件里的字面量仍须是 <c>zstd</c> / <c>none</c>，
/// 映射放在配置前端（B2 层）而不是这里——布局层不认识配置方言。
/// </remarks>
public enum JsonlCompression
{
    /// <summary>纯文本 <c>.jsonl</c>。默认值，因为它是上游 <c>DEFAULT_COMPRESSION</c> 的取值。</summary>
    None,

    /// <summary>Zstandard 帧容器 <c>.jsonl.zstd</c>。</summary>
    Zstd,
}

/// <summary>压缩方式与名字后缀之间的唯一映射（上游 <c>compressionSuffix</c> / <c>logSuffix</c>）。</summary>
public static class JsonlNaming
{
    /// <summary>一种编码的压缩后缀（纯文本是空串）。</summary>
    /// <param name="compression">编码。</param>
    /// <returns><c>.zstd</c> 或空串。</returns>
    public static string CompressionSuffix(JsonlCompression compression) =>
        compression == JsonlCompression.Zstd ? ".zstd" : string.Empty;

    /// <summary>一种编码下的日志后缀。</summary>
    /// <param name="compression">编码。</param>
    /// <returns><c>.jsonl.zstd</c> 或 <c>.jsonl</c>。</returns>
    public static string LogSuffix(JsonlCompression compression) =>
        ".jsonl" + CompressionSuffix(compression);

    /// <summary>某一代的规范文件名（含压缩后缀）。</summary>
    /// <param name="version">非负安全整数版本号。</param>
    /// <param name="compression">编码。</param>
    /// <returns>会话目录内的文件名。</returns>
    /// <exception cref="Dsh.Session.Format.SessionFormatException">版本号不是非负安全整数。</exception>
    public static string GenerationLogFilename(long version, JsonlCompression compression) =>
        Dsh.Session.Format.SessionFormatLogFilename.For(version) + CompressionSuffix(compression);

    /// <summary>按给定编码解析一个世代文件名。</summary>
    /// <param name="filename">会话目录里的一个条目。</param>
    /// <param name="compression">编码。</param>
    /// <returns>版本号；名字不规范时为空。</returns>
    /// <remarks>
    /// <para>
    /// <b>后缀先剥、规则后判，顺序即行为。</b> 纯文本的后缀是空串，剥掉等于没剥，
    /// 于是"<c>session.v1.jsonl.zstd</c> 在纯文本模式下算什么"由世代名规则自己回答
    /// （不算）——而在 zstd 模式下它是规范的 v1。同一份目录在两种配置下看到的世代集合
    /// 不同，这是刻意的：压缩方式变了，可读的日志就变了。
    /// </para>
    /// <para>
    /// <b>先判 EndsWith 再切。</b> 上游写的是 <c>filename.slice(0, length - suffix.length)</c>；
    /// 后缀不匹配时它直接返回 <c>undefined</c>，所以永远不会出现负长度切片。
    /// </para>
    /// </remarks>
    public static Dsh.Cosmokit.Optional<long> ParseGenerationLogFilename(
        string filename,
        JsonlCompression compression)
    {
        ArgumentNullException.ThrowIfNull(filename);
        var suffix = CompressionSuffix(compression);
        if (!filename.EndsWith(suffix, StringComparison.Ordinal))
        {
            return Dsh.Cosmokit.Optional<long>.Unset;
        }

        return Dsh.Session.Format.SessionFormatLogFilename.Parse(filename[..^suffix.Length]);
    }
}
