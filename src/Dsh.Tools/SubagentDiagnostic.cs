using System.Text;

namespace Dsh.Tools;

/// <summary>
/// 子代理诊断文本的 UTF-8 字节裁剪（上游 <c>subagent/src/out-of-process.ts</c> 的
/// <c>limitSubagentDiagnostic</c>）。
/// </summary>
/// <remarks>
/// <b>⚠️ 为什么按字节而不是字符。</b> 诊断来自 provider、可能很长且含多字节字符；
/// 日志/协议面按 UTF-8 字节给预算（4 KiB），按 C# <see cref="string.Length"/>（UTF-16 码元）
/// 会系统性高估——中文/emoji 的字节数是码元数的 1.5–2 倍，结果写出去会超预算。
/// <para>
/// <b>⚠️ 切点必须退到码点边界。</b> 预算切点可能落在一个多字节序列中间：直接
/// <c>GetString</c> 会把半个序列换成 U+FFFD（替换字符），诊断里出现假符号。所以从切点
/// 往回退，跳过所有 continuation byte（<c>0b10xxxxxx</c>），再解码。
/// </para>
/// <para>
/// <b>⚠️ 后缀算在预算内。</b> 先给 <c>\n[diagnostic truncated]</c> 留字节，前缀只用剩下的，
/// 否则"裁剪后的文本 + 提示"仍会超上限。
/// </para>
/// </remarks>
public static class SubagentDiagnostic
{
    /// <summary>诊断文本的最大 UTF-8 字节数。</summary>
    public const int MaxBytes = 4096;

    /// <summary>超界时追加的后缀（带前导换行）。</summary>
    public const string TruncationSuffix = "\n[diagnostic truncated]";

    /// <summary>把一段诊断文本裁进字节预算。</summary>
    /// <param name="diagnostic">provider 给的诊断。</param>
    /// <returns>原文（未超界）或「边界安全的前缀＋后缀」。</returns>
    public static string Limit(string diagnostic)
    {
        var bytes = Encoding.UTF8.GetBytes(diagnostic);
        if (bytes.Length <= MaxBytes)
        {
            return diagnostic;
        }

        var suffixBytes = Encoding.UTF8.GetByteCount(TruncationSuffix);
        var prefixBytes = MaxBytes - suffixBytes;
        // UTF-8 continuation byte 是 0b10xxxxxx；从切点往回退到码点起点。
        while (prefixBytes > 0 && (bytes[prefixBytes] & 0b1100_0000) == 0b1000_0000)
        {
            prefixBytes -= 1;
        }

        return Encoding.UTF8.GetString(bytes, 0, prefixBytes) + TruncationSuffix;
    }
}
