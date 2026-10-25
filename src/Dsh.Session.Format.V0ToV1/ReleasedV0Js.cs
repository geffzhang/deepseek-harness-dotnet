namespace Dsh.Session.Format.V0ToV1;

using Dsh.Cosmokit;

/// <summary>JS 语义里那些"照抄一句话"的小工具。</summary>
/// <remarks>
/// <para>
/// <b>它们存在的理由都是"行为差异"，不是"写起来顺手"。</b> 三个都直接决定错误消息、
/// 策略键或合法性判定，而 .NET 的默认工具在这三处都与 JS 不一致。
/// </para>
/// <para>
/// <b>为什么是公开的。</b> 后一代的迁移包也在用它：v1→v2 的错误消息里有
/// <c>${JSON.stringify(event.type)}</c>，那串字节必须与 v0→v1 报错时的那串一致，
/// 否则同一份坏日志在两代里报出两种写法。上游也是这种"已发布家族内部共用"的关系
/// （v1→v2 直接 import v0→v1 的 dispositions 与校验器）。
/// </para>
/// </remarks>
public static class ReleasedV0Js
{
    /// <summary>模板字符串里 <c>${value}</c> 会得到的文本。</summary>
    /// <param name="value">JSON 值；<see langword="null"/> 表示这个键不存在。</param>
    /// <returns>文本。</returns>
    /// <remarks>
    /// 与 <c>String(value)</c> 一致：数字照 JS 的 <c>Number::toString</c>，对象是
    /// <c>[object Object]</c>，数组是把每个成员再走一遍后逗号相连，缺席是 <c>undefined</c>。
    /// 用它只有一个场景——把"顺序号不是个整数"写进错误消息。上游那句
    /// <c>got ${seq}</c> 对字符串不加引号、对对象印出 <c>[object Object]</c>，
    /// 而 <c>JSON.stringify</c> 会给前者加引号、给后者印出内容。
    /// <para>
    /// <b>公开的理由与 <see cref="JsonString"/> 相同：</b> 后一代的迁移包也在拼
    /// <c>${row.seq}</c> 这类片段（v3→v4 的退役语法诊断里就有两处）。让它自己再写一份
    /// 只会多出一份会漂的实现——`C134` 的教训就是"同一条规则出现第二份实现"。
    /// </para>
    /// </remarks>
    public static string JsString(SessionJsonValue? value) => value switch
    {
        null => "undefined",
        SessionJsonNull => "null",
        SessionJsonBoolean boolean => boolean.Value ? "true" : "false",
        SessionJsonNumber number => JsNumbers.Format(number.Value),
        SessionJsonString text => text.Value,
        SessionJsonArray array => string.Join(",", array.Items.Select(JsString)),
        _ => "[object Object]",
    };

    /// <summary><c>JSON.stringify</c> 的结果（用于把一段字符串写进错误消息）。</summary>
    /// <param name="value">JSON 值。</param>
    /// <returns>紧凑 JSON。</returns>
    /// <remarks>
    /// 参数可空：键不存在时上游把 <c>undefined</c> 直接拼进消息里（<c>`... ${JSON.stringify(x)}`</c>），
    /// 于是消息里出现的就是 <c>undefined</c> 这个词，而不是空串。
    /// </remarks>
    public static string JsonString(SessionJsonValue? value) =>
        value is null ? "undefined" : SessionJsonText.Render(value);

    /// <summary><c>JSON.stringify(value)</c> 的结果。</summary>
    /// <param name="value">JSON 值；<see langword="null"/> 表示这个键不存在。</param>
    /// <returns>紧凑 JSON；缺席时是 <see langword="null"/>（JS 的 <c>undefined</c>）。</returns>
    /// <remarks>
    /// 只在一个地方用到：<c>llm/retry</c> 的策略键。上游把它算成
    /// <c>[turn, step, provider, policyKey].map(v =&gt; JSON.stringify(v)).join('\0')</c>，
    /// 而 <c>JSON.stringify(undefined)</c> 返回的是 <c>undefined</c>（不是字符串），
    /// 于是 <c>join</c> 把它当空串——这个细节决定了"缺 turn 的坏行"与"turn 为 0 的坏行"
    /// 会不会落到同一个策略键上。
    /// </remarks>
    internal static string? JsonStringify(SessionJsonValue? value) =>
        value is null ? null : SessionJsonText.Render(value);

    /// <summary>按 ECMA-262 的 <c>String.prototype.trim</c> 裁掉两端空白。</summary>
    /// <param name="value">原文。</param>
    /// <returns>裁过的文本。</returns>
    /// <remarks>
    /// <para>
    /// <b>不能用 <c>string.Trim()</c>。</b> 它的集合来自 Unicode 的 <c>White_Space</c>，
    /// 而 JS 的集合是规范里硬写的 <c>WhiteSpace + LineTerminator</c>，两边在四个字符上
    /// 方向相反：U+0085（NEL）是 .NET 的空白、不是 JS 的；U+FEFF（BOM）是 JS 的空白、
    /// 不是 .NET 的；U+180E 两边都不算；U+000B 两边都算。这里按规范逐个列出。
    /// </para>
    /// <para>
    /// 只有一处用到：调度 id 不许有首尾空白。而"有空白"与"没空白"决定了这条日志收不收。
    /// </para>
    /// </remarks>
    internal static string Trim(string value)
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

        return value[start..end];
    }

    /// <summary>按 <see cref="SessionFormatJson.SafeInteger(SessionJsonValue?, string)"/> 的口径校验一个已算好的数。</summary>
    /// <param name="value">数字。</param>
    /// <param name="label">诊断主语。</param>
    /// <returns>整数值。</returns>
    internal static long SafeInteger(double value, string label) =>
        SessionFormatJson.SafeInteger(SessionJsonNumber.Of(value), label);

    /// <summary>数是不是 JS 的空白。</summary>
    /// <param name="value">字符。</param>
    /// <returns>是不是。</returns>
    private static bool IsJsWhitespace(char value) => value switch
    {
        '\u0009' or '\u000A' or '\u000B' or '\u000C' or '\u000D' => true,
        '\u0020' or '\u00A0' or '\u1680' => true,
        >= '\u2000' and <= '\u200A' => true,
        '\u2028' or '\u2029' or '\u202F' or '\u205F' or '\u3000' or '\uFEFF' => true,
        _ => false,
    };

    /// <summary>造一个不含某个键的副本（等价于解构里的 <c>const { key: _, ...rest } = object</c>）。</summary>
    /// <param name="source">源对象。</param>
    /// <param name="key">要去掉的键。</param>
    /// <returns>新对象；其余键的顺序不变。</returns>
    /// <remarks>
    /// <b>去掉而不是写成空值。</b> 上游每次 <c>delete</c>/解构之后，这个键就**不存在**了，
    /// 于是后续的 <c>Object.hasOwn</c> 判否、<c>JSON.stringify</c> 也不写它。
    /// 写成一个 JSON 空值会让"没有这个成员"变成"这个成员是空"，那是另一种数据。
    /// </remarks>
    internal static SessionJsonObject Without(SessionJsonObject source, string key)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new SessionJsonObject(source.Entries.Where(entry => entry.Key != key));
    }
}
