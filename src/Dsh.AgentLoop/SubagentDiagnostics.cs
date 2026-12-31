namespace Dsh.AgentLoop;

using System.Text;

/// <summary>
/// 外部 provider 返回的诊断文本上限（上游 <c>out-of-process.ts</c> 的
/// <c>limitSubagentDiagnostic</c> ＋ <c>normalizeSubagentDiagnostic</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>截断，不拒绝。</b> 诊断是 provider 自己写的失败细节，消费方把它与 <see cref="SubagentResult.Output"/>
/// 分开呈现；一条超长的诊断不该让整个 run 的结果失效——上游在 4096 UTF-8 字节内截断并加一个
/// 可见的后缀，消费方看得出"这里有被剪掉的部分"。
/// </para>
/// <para>
/// <b>不劈 UTF-8 序列。</b> 超长时先留出后缀的字节数，再从那个边界往回退过所有
/// continuation 字节（<c>0b10xxxxxx</c>），保证前缀以完整字符结尾；UTF-8 解码因此是干净的。
/// </para>
/// </remarks>
public static class SubagentDiagnostics
{
    /// <summary>诊断文本的 UTF-8 字节上限（上游 <c>MAX_SUBAGENT_DIAGNOSTIC_BYTES</c>）。</summary>
    public const int MaxBytes = 4_096;

    /// <summary>截断后缀（上游 <c>DIAGNOSTIC_TRUNCATION_SUFFIX</c>）。</summary>
    public const string TruncationSuffix = "\n[diagnostic truncated]";

    /// <summary>
    /// 限制 provider 写的失败细节，不劈 UTF-8 序列（上游 <c>limitSubagentDiagnostic</c>）。
    /// </summary>
    /// <param name="diagnostic">provider 产生的安全诊断文本。</param>
    /// <returns>原文，或一个带可见后缀的截断值。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="diagnostic"/> 为 <see langword="null"/>。</exception>
    public static string Limit(string diagnostic)
    {
        ArgumentNullException.ThrowIfNull(diagnostic);
        var bytes = Encoding.UTF8.GetBytes(diagnostic);
        if (bytes.Length <= MaxBytes)
        {
            return diagnostic;
        }

        var prefixBytes = MaxBytes - Encoding.UTF8.GetByteCount(TruncationSuffix);
        while (prefixBytes > 0 && (bytes[prefixBytes] & 0b1100_0000) == 0b1000_0000)
        {
            prefixBytes -= 1;
        }

        return Encoding.UTF8.GetString(bytes, 0, prefixBytes) + TruncationSuffix;
    }

    /// <summary>对 provider 返回的结果强制字节上限（上游 <c>normalizeSubagentDiagnostic</c>）。</summary>
    /// <remarks>
    /// <b>诊断缺席时原样返回同一个结果对象</b>——这一路的调用方靠引用不变分辨"没动过"。
    /// </remarks>
    public static SubagentResult Normalize(SubagentResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.Diagnostic is null ? result : result with { Diagnostic = Limit(result.Diagnostic) };
    }
}
