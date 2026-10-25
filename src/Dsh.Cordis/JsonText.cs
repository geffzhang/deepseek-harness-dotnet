namespace Dsh.Cordis;

/// <summary>诊断标签里的最小 JSON 字符串处理。</summary>
/// <remarks>
/// <b>这不是一个 JSON 写入器。</b> 它只服务一件事：把事件名 / 服务名拼进
/// <c>ctx.on("x")</c> 这类标签里，让标签可读且不歧义。真正的 JSON 写入器在 T 批的
/// <c>Dsh.TestSupport.Json</c>（逐字节对齐 <c>JSON.stringify</c>），B2 会有一个生产版本。
/// 在这里引一个完整的写入器，只会让两个实现分叉。
/// </remarks>
internal static class JsonText
{
    /// <summary>把字符串包成 JSON 字面量（转义 <c>"</c> 与 <c>\</c>，控制字符转 <c>\u00XX</c>）。</summary>
    /// <param name="value">原始文本。</param>
    /// <returns>带引号的字面量。</returns>
    public static string Quote(string value)
    {
        var builder = new System.Text.StringBuilder(value.Length + 2);
        builder.Append('"');
        foreach (var ch in value)
        {
            switch (ch)
            {
                case '"':
                    builder.Append("\\\"");
                    break;
                case '\\':
                    builder.Append("\\\\");
                    break;
                case < ' ':
                    builder.Append("\\u").Append(((int)ch).ToString("x4", System.Globalization.CultureInfo.InvariantCulture));
                    break;
                default:
                    builder.Append(ch);
                    break;
            }
        }

        builder.Append('"');
        return builder.ToString();
    }
}
