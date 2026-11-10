namespace Dsh.Infra;

/// <summary>
/// <c>E006</c>：行协议的增量行切分状态机 —— 保留跨 chunk 残留，
/// **禁止假设一个 chunk 就是一行**。
/// </summary>
/// <remarks>
/// <para>
/// 只有 <c>\n</c> 算行结束；紧邻其前的 <c>\r</c> 属于 CRLF 终止符，
/// 不进内容（哪怕 <c>\r</c> 来自上一个 chunk、<c>\n</c> 来自这一个）。
/// 裸 <c>\r</c> 不当行尾，否则 CRLF 被拆开时会先吐出半行再吐一个空行。
/// </para>
/// <para>
/// <see cref="Append"/> 只返回**本次刚刚完成**的完整行；
/// 末尾没有终止符的片段留在 <see cref="Pending"/>，绝不当成一行交出去。
/// 上游 <c>ndJsonStream</c> 的定义不在 dsh 仓内（从 npm 包导入），
/// 本类型按 <c>E006.decision</c> 的状态机语义落地，
/// 不假装逐字复刻一个读不到的实现。
/// </para>
/// <para>
/// ⚠️ 输入是已解码的 <see cref="string"/> chunk；字节级 UTF-8 跨 chunk
/// 解码由 <c>Dsh.Ai.DeepSeek</c> 的 SSE 那一族负责（<c>N002</c> 已收口），
/// 本类型不重复做一遍。
/// </para>
/// </remarks>
public sealed class IncrementalLineReader
{
    private string _pending = string.Empty;

    /// <summary>尚未遇到行结束符的残留（只读，不参与行输出）。</summary>
    public string Pending => _pending;

    /// <summary>喂一个 chunk，返回本 chunk 内刚完成的完整行（不含换行符）。</summary>
    public IReadOnlyList<string> Append(string chunk)
    {
        var combined = _pending + chunk;
        var lines = new List<string>();
        var start = 0;

        for (var index = 0; index < combined.Length; index++)
        {
            if (combined[index] != '\n')
            {
                continue;
            }

            var length = index - start;
            if (length > 0 && combined[index - 1] == '\r')
            {
                length--;
            }

            lines.Add(combined.Substring(start, length));
            start = index + 1;
        }

        _pending = combined[start..];
        return lines;
    }
}
