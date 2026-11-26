namespace Dsh.Tools.Fs;

/// <summary>
/// `read` 的各项上限（上游 <c>ReadToolCaps</c>，插件配置归一之后的那份）。
/// </summary>
/// <param name="Limit">一次调用默认且最大的行数。</param>
/// <param name="MaxLineLength">单行最多返回多少字符。</param>
/// <param name="MaxBytes">所选行合计最多返回多少字节。</param>
/// <param name="StreamMinSize">达到这个大小的文件走流式；更小的整份读进内存。</param>
public sealed record ReadToolCaps(
    int Limit,
    int MaxLineLength,
    int MaxBytes,
    long StreamMinSize);

/// <summary>
/// `read` 的参数校验（上游 <c>tool-fs/src/read.ts</c> 的 <c>parseReadArgs</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>三条 schema 表达不了的约束</b>：路径非空白、<paramref name="offset"/>／<paramref name="limit"/>
/// 给出来时必须是**正整数**、以及 <c>limit</c> 不得超过部署上限。第三条最容易被漏：
/// schema 只能说"是个数"，说不了"不许超过配置里那个数"。
/// </para>
/// <para>
/// <b><c>offset</c> 是 1 基。</b> 与行号一致——模型看到的是从 1 数的行，
/// 让它再自己减一等于给每次续读埋一个差一错。
/// </para>
/// </remarks>
public static class FsReadToolArgs
{
    /// <summary>一次 <c>read</c> 默认且最大的行数（上游 <c>READ_LIMIT</c>）。</summary>
    public const int DefaultLimit = 2000;

    /// <summary>流式阈值（上游 <c>STREAM_MIN_SIZE</c>）：10 MiB。</summary>
    public const long DefaultStreamMinSize = 10L * 1024 * 1024;

    /// <summary>校验并归一一次 <c>read</c> 的参数（上游 <c>parseReadArgs</c>）。</summary>
    /// <param name="filePath">模型给的路径（**不修剪**）。</param>
    /// <param name="offset">1 基首行；<see langword="null"/> 表示从 1 开始。</param>
    /// <param name="limit">最多几行；<see langword="null"/> 表示用部署上限。</param>
    /// <param name="maxLimit">部署的每调用行数上限（同时是默认值）。</param>
    /// <returns>归一后的路径、1 基首行与行数。</returns>
    /// <exception cref="ArgumentException">
    /// 路径全空白；<paramref name="offset"/>／<paramref name="limit"/> 不是正整数；或超出行数上限。
    /// </exception>
    public static (string FilePath, int Offset, int Limit) Parse(
        string filePath,
        int? offset,
        int? limit,
        int maxLimit)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxLimit, 1);

        if (filePath.Trim().Length == 0)
        {
            throw new ArgumentException("file_path must be a non-empty string", nameof(filePath));
        }

        var first = offset is null ? 1 : PositiveInteger(offset.Value, "offset");
        var count = limit is null ? maxLimit : PositiveInteger(limit.Value, "limit");

        // ⚠️ schema 只能说"这是个整数"，说不了"不许超过配置里那个上限"。
        return count > maxLimit
            ? throw new ArgumentException($"limit must be less than or equal to {maxLimit}", nameof(limit))
            : (filePath, first, count);
    }

    /// <summary>要求一个正整数（上游 <c>parsePositiveInteger</c>）。</summary>
    /// <param name="value">值。</param>
    /// <param name="name">参数名（进错误消息）。</param>
    /// <returns>原值。</returns>
    /// <exception cref="ArgumentException">不是正整数。</exception>
    private static int PositiveInteger(int value, string name) =>
        value < 1 ? throw new ArgumentException($"{name} must be a positive integer", name) : value;
}
