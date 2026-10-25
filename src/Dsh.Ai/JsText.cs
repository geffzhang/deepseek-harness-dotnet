namespace Dsh.Ai;

/// <summary>dsh 输出文本里用到的、几处必须与 JavaScript 逐字一致的字符串语义。</summary>
/// <remarks>
/// <para>
/// <b>这不是"工具函数"，是行为约定。</b> 本层的输出会被写进会话日志、拼进模型请求、
/// 出现在用户看到的通知里。任何一处与 JS 偏一个字符，逐字节比对就会红——
/// 而红的位置离原因很远（比如"图片占位符的空格多了半个"）。
/// </para>
/// <para>
/// <b>为什么单独一个类而不是散在各处：</b> 这三个语义各自都只有一个"正确集合"，
/// 写两遍必然分叉。<c>test/Dsh.TestSupport/Normalization/JsText.cs</c> 里已经有一份
/// 面向归一化的同族实现——那是**测试侧**的判据，不能作为生产实现的依赖方向。
/// 等 B2 的会话日志与 B4 的 CLI 也需要 <c>trim</c> / <c>split</c> / <c>quote</c> 时，
/// 应当把这一份提升到 <c>Dsh.Cosmokit</c> 并让 <c>Dsh.TestSupport</c> 改为引用它；
/// 现在两份都在，是有记录的技术债（<c>05-roadmap.md</c> §15 末）。
/// </para>
/// </remarks>
public static class JsText
{
    /// <summary>
    /// JS 的 <c>WhiteSpace</c> + <c>LineTerminator</c> 集合（ES2015 之后）。
    /// </summary>
    /// <remarks>
    /// <b>不能换成 <see cref="char.IsWhiteSpace(char)"/>。</b> 两者在四个字符上分歧，
    /// 且分歧方向相反：JS 认为 <c>U+FEFF</c>（BOM）是空白而 .NET 不认；
    /// .NET 认为 <c>U+0085</c>（NEL）与 <c>U+001C</c>–<c>U+001F</c> 是空白而 JS 不认。
    /// 于是"一段只有 BOM 的文本算不算有内容"这个问题，两个实现给出相反答案，
    /// 而它决定的正是"这条流算不算产出了可见内容"。
    /// </remarks>
    /// <param name="c">字符。</param>
    /// <returns>是 JS 空白为 <see langword="true"/>。</returns>
    public static bool IsWhitespace(char c) => c switch
    {
        '\t' or '\n' or '\v' or '\f' or '\r' or ' ' => true,
        '\u00a0' or '\u1680' => true,
        >= '\u2000' and <= '\u200a' => true,
        '\u2028' or '\u2029' or '\u202f' or '\u205f' or '\u3000' or '\ufeff' => true,
        _ => false,
    };

    /// <summary>复现 <c>/\S/.test(text)</c>：是否含至少一个非空白字符。</summary>
    /// <param name="text">输入。</param>
    /// <returns>含非空白为 <see langword="true"/>。</returns>
    /// <remarks>
    /// 上游用正则而不是 <c>trim()</c>，本仓用逐字符扫描。两者等价且都不分配，
    /// 但逐字符版本让"集合是什么"写在明处。
    /// </remarks>
    public static bool HasNonWhitespace(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        foreach (var c in text)
        {
            if (!IsWhitespace(c))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>复现 <c>String.prototype.trim()</c>。</summary>
    /// <param name="value">输入。</param>
    /// <returns>去掉首尾 JS 空白后的字符串。</returns>
    /// <remarks>
    /// 上游用它处理"从 <c>.env</c> 行、shell 导出、设置页输入框里读出来的 API key"——
    /// 这三处都会带上首尾空白。静默 trim 是刻意的：一个前后带空格的 key 只有一种读法。
    /// </remarks>
    public static string Trim(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        var start = 0;
        var end = value.Length;
        while (start < end && IsWhitespace(value[start]))
        {
            start++;
        }

        while (end > start && IsWhitespace(value[end - 1]))
        {
            end--;
        }

        return start == 0 && end == value.Length ? value : value[start..end];
    }

    /// <summary>复现 <c>String.prototype.slice(start, end)</c>：越界按长度截断，从不抛。</summary>
    /// <param name="value">输入。</param>
    /// <param name="start">起始下标（非负）。</param>
    /// <param name="end">结束下标（不含）。</param>
    /// <returns>切片；<paramref name="start"/> 超过长度时为空串。</returns>
    /// <remarks>
    /// 上游用它从一个 <c>sha256:…</c> 标识里取 8 位做短摘要。之所以不能用
    /// <see cref="string.Substring(int,int)"/>：那个在长度不足时抛异常，
    /// 而上游在这里**从不抛**——标识长度不合规是不该让整条消息渲染失败的。
    /// </remarks>
    public static string Slice(string value, int start, int end)
    {
        ArgumentNullException.ThrowIfNull(value);

        var from = Math.Min(start, value.Length);
        var to = Math.Min(end, value.Length);
        return to <= from ? string.Empty : value[from..to];
    }

    /// <summary>
    /// 复现 <c>JSON.stringify(someString)</c>：带引号，转义集合与 <c>JSON.stringify</c> 完全一致。
    /// </summary>
    /// <param name="value">要渲染的字符串。</param>
    /// <returns>形如 <c>"abc"</c> 的 JSON 字符串字面量。</returns>
    /// <remarks>
    /// <para>
    /// <b>不能用 <c>JsonSerializer.Serialize(string)</c>。</b> 它默认的编码器会额外转义
    /// 非 ASCII、尖括号、&amp;、'、" 以及 U+2028/U+2029——产出与 <c>JSON.stringify</c>
    /// 不同。而这里的产物是**模型读到的文本**（<c>File "name.md" (12 bytes, sha256:…)`</c>），
    /// 多一个 <c>\u003C</c> 就是模型看到一个转义序列而不是一个字符。
    /// </para>
    /// <para>
    /// <c>JSON.stringify</c> 的转义集合只有四类：<c>"</c>、<c>\</c>、
    /// <c>\b \f \n \r \t</c> 这五个短转义、其余 C0 控制字符用 <c>\u00XX</c>（小写十六进制，
    /// 四位）、以及孤立代理项用 <c>\uD800</c> 形式。**斜杠不转义，U+2028/U+2029 也不转义**
    /// （后者是 JSON 合法但 JS 源码里不合法，<c>JSON.stringify</c> 照旧原样输出）。
    /// </para>
    /// <para>
    /// <b>本类从 B1.4 起是 <c>public</c>。</b> 重试策略键要复现 <c>JSON.stringify([...])</c>，
    /// 那个工程只引 <c>Dsh.Ai</c> + <c>Dsh.Cosmokit</c>，而这里不能反向加
    /// <c>Dsh.Ai → Dsh.Cosmokit</c> 这条引用——"<c>Dsh.Ai</c> 零依赖"是承重不变量
    /// （适配器为了拿一个词表就不该被拖进任何东西）。于是选择把这个类开放，
    /// 而不是在叶子层再放一份副本。
    /// </para>
    /// </remarks>
    public static string Quote(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        var builder = new System.Text.StringBuilder(value.Length + 2);
        builder.Append('"');
        for (var index = 0; index < value.Length; index++)
        {
            var c = value[index];
            switch (c)
            {
                case '"': builder.Append("\\\""); continue;
                case '\\': builder.Append("\\\\"); continue;
                case '\b': builder.Append("\\b"); continue;
                case '\f': builder.Append("\\f"); continue;
                case '\n': builder.Append("\\n"); continue;
                case '\r': builder.Append("\\r"); continue;
                case '\t': builder.Append("\\t"); continue;
                default: break;
            }

            if (c < '\u0020')
            {
                builder.Append("\\u").Append(((int)c).ToString("x4", System.Globalization.CultureInfo.InvariantCulture));
                continue;
            }

            if (char.IsHighSurrogate(c))
            {
                // 成对代理：原样输出两个 code unit（与 JSON.stringify 相同，因为
                // 成对代理在 UTF-8 里是合法的一个码点）。
                if (index + 1 < value.Length && char.IsLowSurrogate(value[index + 1]))
                {
                    builder.Append(c).Append(value[index + 1]);
                    index++;
                    continue;
                }

                builder.Append("\\u").Append(((int)c).ToString("x4", System.Globalization.CultureInfo.InvariantCulture));
                continue;
            }

            if (char.IsLowSurrogate(c))
            {
                // 孤立低代理。JS 的 well-formed JSON.stringify 也这样输出。
                builder.Append("\\u").Append(((int)c).ToString("x4", System.Globalization.CultureInfo.InvariantCulture));
                continue;
            }

            builder.Append(c);
        }

        builder.Append('"');
        return builder.ToString();
    }
}
