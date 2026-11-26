namespace Dsh.Tools.Fs;

using Dsh.Tools;

using Dsh.Fs;

/// <summary>
/// 受保护改动的模型侧诊断（上游 <c>fs/tool-fs/src/error.ts</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一层只改「给模型看的话」，不改码。</b> provider 与 policy 保留各自的具体原因，
/// 本层负责把它翻译成一句稳定、可操作的话——因为模型要据此决定下一步，
/// 而「edit requires reading "x" first」这种内部措辞不该进模型上下文。
/// </para>
/// <para>
/// <b>原始错误仍是 cause。</b> 码也照原样保留（机器路由要用它分派），
/// 只有 <c>Message</c> 变了。
/// </para>
/// </remarks>
public static class FsDiagnostics
{
    /// <summary>渲染受保护改动失败的稳定诊断。</summary>
    /// <param name="error">写入／编辑执行时捕获的值。</param>
    /// <param name="displayPath">解析后的目标路径（模型看到的那个）。</param>
    /// <returns>
    /// 两个受保护码返回改写后的 <see cref="FsError"/>，其余**原样返回同一个对象**。
    /// </returns>
    /// <remarks>
    /// <para>
    /// <b><c>FS_STALE_VERSION</c> 保留 provider 的理由、只追加复读补救。</b>
    /// 因为它叙述的是「文件在你读过之后变了」，那个理由本身是信息；
    /// 而 <c>FS_NOT_OBSERVED</c> 则**整句换掉**——provider 会写各种措辞
    /// （policy 说「edit requires reading first」、write 说「cannot overwrite without
    /// reading first」），模型不需要读两种版本。
    /// </para>
    /// <para>
    /// <b>非 <see cref="FsError"/> 原样返回。</b> 这条是「只处理我知道怎么处理的」，
    /// 不是兜底包装——把任意异常包成 FsError 会伪造一个并不存在的分类。
    /// </para>
    /// </remarks>
    public static object? RemediateFsError(object? error, string displayPath)
    {
        ArgumentNullException.ThrowIfNull(displayPath);

        if (error is not FsError fsError)
        {
            return error;
        }

        if (string.Equals(fsError.Code, "FS_NOT_OBSERVED", StringComparison.Ordinal))
        {
            return new FsError(
                $"cannot modify \"{displayPath}\": file has not been read — read the file, then retry",
                fsError.Code,
                fsError);
        }

        if (string.Equals(fsError.Code, "FS_STALE_VERSION", StringComparison.Ordinal))
        {
            return new FsError(
                $"{fsError.Message} — re-read the file, then retry",
                fsError.Code,
                fsError);
        }

        return error;
    }
}
