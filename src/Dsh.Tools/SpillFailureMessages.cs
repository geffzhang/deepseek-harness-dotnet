namespace Dsh.Tools;

/// <summary>
/// 落盘失败的两条日志文案（上游 <c>subprocess-local/src/output.ts</c> 的
/// <c>logSpillFailure</c> 与 <c>reportSpillFailureToStderr</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片只落<strong>文案</strong>，不落落盘与 stderr 写。</b> 真正的落盘（私有目录、独占创建、
/// 写/关/删）与「没有 plugin logger 时写一行 stderr」都属于 <c>C373</c> 的真 fs 族。
/// 这里落的是两条消息<strong>怎么拼</strong>——那是纯字符串，判据零平台依赖。
/// </para>
/// <para>
/// <b>两条文案各自的用途不同。</b> <c>logSpillFailure</c> 是给<strong>有 logger 的 owner</strong>：
/// 一行 error 级日志，点名 owner 与流名，并把错误对象一起传给 logger（让它自己的 <c>code</c>／
/// <c>syscall</c>／<c>path</c> 进日志）。<c>reportSpillFailureToStderr</c> 是给<strong>没有 logger
/// 的裸调用方</strong>：直接写一行 stderr，带 <c>dsh-subprocess-local:</c> 前缀。
/// </para>
/// <para>
/// <b>ENOENT 才追加那句提示。</b> 上游只在 <c>error.code === 'ENOENT'</c> 时补
/// 「临时文件清理器把空目录删了是常见原因」——那是<strong>最常见</strong>的成因，不是唯一成因；
/// 其它 code（<c>ENOSPC</c>／<c>EACCES</c>）照原样报，不猜原因。
/// </para>
/// </remarks>
public static class SpillFailureMessages
{
    /// <summary>裸 reporter 的 stderr 行前缀（上游 <c>dsh-subprocess-local:</c>）。</summary>
    public const string StderrPrefix = "dsh-subprocess-local:";

    /// <summary>
    /// 目录被删时的补充说明（只在 <c>ENOENT</c> 时追加）。
    /// </summary>
    public const string RemovedDirectoryHint =
        " The spill directory no longer exists; a temporary-file cleaner removing it while empty is the usual cause.";

    /// <summary>
    /// 构造有 logger 时的 error 日志行（上游 <c>logSpillFailure</c> 的那个模板）。
    /// </summary>
    /// <param name="owner">点名在行里的组件。</param>
    /// <param name="label">失败的流标签（<c>stdout</c>／<c>stderr</c>）。</param>
    /// <param name="errorCode">错误的 Node 形状 <c>code</c>；<see langword="null"/> 表示没有。</param>
    /// <returns>一整行消息；<c>ENOENT</c> 时尾部多一句目录已删的提示。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="owner"/> 或 <paramref name="label"/> 为 <see langword="null"/>。</exception>
    public static string LogMessage(string owner, string label, string? errorCode)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(label);

        var message =
            $"{owner} could not write the complete {label} stream to its spill file; " +
            "the result keeps only the in-memory tail and reports no full-output path.";

        return string.Equals(errorCode, "ENOENT", StringComparison.Ordinal)
            ? message + RemovedDirectoryHint
            : message;
    }

    /// <summary>
    /// 构造裸 reporter 的 stderr 行（上游 <c>reportSpillFailureToStderr</c>）。
    /// </summary>
    /// <param name="label">失败的流标签。</param>
    /// <param name="errorText">错误的字符串形式（上游 <c>String(error)</c>）。</param>
    /// <returns>一整行（不含行尾换行符——写不写由调用方决定）。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="label"/> 或 <paramref name="errorText"/> 为 <see langword="null"/>。</exception>
    public static string StderrLine(string label, string errorText)
    {
        ArgumentNullException.ThrowIfNull(label);
        ArgumentNullException.ThrowIfNull(errorText);

        return $"{StderrPrefix} {label} spill failed; only the in-memory tail is retained: {errorText}";
    }
}
