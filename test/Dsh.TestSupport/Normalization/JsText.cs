namespace Dsh.TestSupport.Normalization;

/// <summary>JavaScript 字符串语义的几处细节。</summary>
/// <remarks>
/// 这些看起来像"工具函数"，其实是**行为约定**：上游的每一处 <c>trim()</c>、
/// <c>split('\n')</c>、<c>split(/\r?\n/)</c> 都在决定"哪一行算空行"，
/// 一旦与 JS 不一致，产出就会在空白行上分叉。所以单独成类、单独立名，不做隐式近似。
/// </remarks>
internal static class JsText
{
    /// <summary>
    /// JS 的 <c>WhiteSpace</c> + <c>LineTerminator</c> 集合（ES2015 之后）。
    /// </summary>
    /// <remarks>
    /// 与 .NET <see cref="char.IsWhiteSpace(char)"/> 的差别不能忽略：
    /// JS 含 <c>\uFEFF</c>（BOM 也算空白），.NET 含 <c>\u0085</c>（NEL）而 JS 不含；
    /// <c>\u180E</c> 自 ES2016 起已不是空白。逐字符判断而不是调 BCL，就是为了不偷偷换集合。
    /// </remarks>
    /// <param name="c">字符。</param>
    /// <returns>是 JS 空白为 <see langword="true"/>。</returns>
    public static bool IsJsWhitespace(char c) => c switch
    {
        '\t' or '\n' or '\v' or '\f' or '\r' or ' ' => true,
        '\u00a0' or '\u1680' => true,
        >= '\u2000' and <= '\u200a' => true,
        '\u2028' or '\u2029' or '\u202f' or '\u205f' or '\u3000' or '\ufeff' => true,
        _ => false,
    };

    /// <summary>复现 <c>String.prototype.trim()</c>。</summary>
    /// <param name="value">输入。</param>
    /// <returns>去掉首尾 JS 空白后的字符串。</returns>
    public static string Trim(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        var start = 0;
        var end = value.Length;
        while (start < end && IsJsWhitespace(value[start]))
        {
            start++;
        }

        while (end > start && IsJsWhitespace(value[end - 1]))
        {
            end--;
        }

        return start == 0 && end == value.Length ? value : value[start..end];
    }

    /// <summary>是否为空行（<c>line.trim().length === 0</c>）。</summary>
    /// <param name="line">一行文本。</param>
    /// <returns>空行为 <see langword="true"/>。</returns>
    public static bool IsBlank(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        foreach (var c in line)
        {
            if (!IsJsWhitespace(c))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>等价于 <c>text.split('\n')</c>：只按 LF 切，CR 留在行尾。</summary>
    /// <param name="text">输入。</param>
    /// <returns>行数组；末尾 LF 会产出一个空尾元素（与 JS 一致）。</returns>
    public static string[] SplitOnLineFeed(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Split('\n');
    }

    /// <summary>等价于 <c>text.split(/\r?\n/)</c>：LF 与 CRLF 都切。</summary>
    /// <param name="text">输入。</param>
    /// <returns>行数组。</returns>
    public static string[] SplitOnLineBreaks(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var lines = new List<string>();
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '\n')
            {
                continue;
            }

            var end = i > start && text[i - 1] == '\r' ? i - 1 : i;
            lines.Add(text[start..end]);
            start = i + 1;
        }

        lines.Add(text[start..]);
        return [.. lines];
    }

    /// <summary>
    /// 复现 <c>String.prototype.split(separator).join(replacement)</c>，即整体替换。
    /// </summary>
    /// <param name="value">输入。</param>
    /// <param name="separator">非空分隔串。</param>
    /// <param name="replacement">替换文本。</param>
    /// <returns>替换结果。</returns>
    /// <remarks>
    /// 仅对非空 <paramref name="separator"/> 等价于 <see cref="string.Replace(string,string,StringComparison)"/>：
    /// JS 的 <c>split('')</c> 会把字符串拆成字符数组，语义完全不同。
    /// 上游所有调用点的分隔串要么是 cwd 拼写（过滤过空串）要么是会话 id / 作业 id（uuid 或 17 位十六进制），
    /// 都不可能为空，但这里显式拒绝，免得将来有人传入空串而静默得到怪结果。
    /// </remarks>
    public static string ReplaceAll(string value, string separator, string replacement)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(separator);
        ArgumentNullException.ThrowIfNull(replacement);

        if (separator.Length == 0)
        {
            throw new ArgumentException(
                "JS split('') semantics are not reproduced; separator must be non-empty.", nameof(separator));
        }

        return value.Replace(separator, replacement, StringComparison.Ordinal);
    }
}
