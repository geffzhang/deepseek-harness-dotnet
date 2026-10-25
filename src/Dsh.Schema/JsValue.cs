namespace Dsh.Schema;

using System.Collections;
using System.Globalization;
using System.Text;
using Dsh.Cosmokit;

/// <summary>JS 值与 JSON 文本之间的那几个"隐式规则"。</summary>
/// <remarks>
/// <para>
/// <b>为什么一个校验库需要这个。</b> 上游的错误消息里到处是把值插进字符串：
/// <c>`expected number but got ${data}`</c>（JS 的 <c>String()</c> 强制转换），
/// 以及 <c>`expected ${toString()} but got ${JSON.stringify(data)}`</c>（JSON 序列化）。
/// 判据⑤要求逐字一致，所以这两条隐式规则必须显式实现一遍——<c>value.ToString()</c> 顶不上。
/// </para>
/// <para>
/// <b>最扎眼的一条</b>：<c>String({a:1})</c> 在 JS 里是 <c>"[object Object]"</c>。
/// 于是 <c>Schema.const({a:1})</c> 拿到 <c>{a:2}</c> 时报的是
/// <c>expected [object Object] but got [object Object]</c>——两条完全没用的消息。
/// 这不是我们该"修好"的地方：改了就没法跟上游对照；要改也该改在常量表里，而不是改在这里。
/// </para>
/// </remarks>
internal static class JsValue
{
    /// <summary>JS 的 <c>String(value)</c>。</summary>
    /// <param name="value">值。</param>
    /// <returns>强制转换结果。</returns>
    public static string ToJsString(object? value) => value switch
    {
        null => "null",
        // 注意 C# 的 null 同时覆盖 JS 的 null 与 undefined（C004）。
        // 所以 `got null` 在上游可能本来是 `got undefined`，两者没法在这里分开。
        bool flag => flag ? "true" : "false",
        string text => text,
        double number => FormatNumber(number),
        float number => FormatNumber(number),
        decimal number => number.ToString(CultureInfo.InvariantCulture),
        int or long or short or byte or sbyte or uint or ulong or ushort => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "null",
        IEnumerable sequence => JoinSequence(sequence),
        _ => "[object Object]",
    };

    /// <summary>JS 的 <c>JSON.stringify(value)</c>。</summary>
    /// <param name="value">值。</param>
    /// <returns>JSON 文本。</returns>
    public static string ToJson(object? value)
    {
        var builder = new StringBuilder();
        WriteJson(builder, value);
        return builder.ToString();
    }

    /// <summary>把数字格式化成 JS <c>String(number)</c> 的样子（ECMA-262 的 Number::toString）。</summary>
    /// <param name="value">数字。</param>
    /// <returns>文本。</returns>
    /// <remarks>
    /// <b>实现在 <see cref="JsNumbers.Format"/>。</b> 这里只留一个转发，因为 B1.4 的重试策略键
    /// 需要同一套语义而 <c>Dsh.Ai.Retry</c> 不该引 <c>Dsh.Schema</c>。留着这个入口是因为
    /// 本工程里已经有十几处调用点，改签名换来的只是"两处名字"变成"一处名字 + 一次大范围 diff"。
    /// </remarks>
    public static string FormatNumber(double value) => JsNumbers.Format(value);

    private static string JoinSequence(IEnumerable sequence)
    {
        var items = new List<string>();
        foreach (var item in sequence)
        {
            // JS 的 Array.prototype.join 把 null 与 undefined 变成空串。
            items.Add(item is null ? string.Empty : ToJsString(item));
        }

        return string.Join(",", items);
    }

    internal static bool IsNumber(object? value) =>
        value is double or float or decimal or int or long or short or byte or sbyte or uint or ulong or ushort;

    internal static double ToDouble(object value) => value switch
    {
        double number => number,
        float number => number,
        decimal number => (double)number,
        _ => Convert.ToDouble(value, CultureInfo.InvariantCulture),
    };

    private static void WriteJson(StringBuilder builder, object? value)
    {
        switch (value)
        {
            case null:
                builder.Append("null");
                return;
            case bool flag:
                builder.Append(flag ? "true" : "false");
                return;
            case string text:
                WriteQuoted(builder, text);
                return;
            case double number when double.IsFinite(number):
                builder.Append(FormatNumber(number));
                return;
            case double:
                // JSON.stringify 把 NaN / Infinity 写成 null。
                builder.Append("null");
                return;
            // IDictionary 必须排在 IEnumerable 前面：字典本身就是可枚举的，
            // 顺序反了这条分支永远进不来（编译器直接报 CS8120）。
            case IDictionary map:
                builder.Append('{');
                var firstEntry = true;
                foreach (DictionaryEntry entry in map)
                {
                    if (!firstEntry)
                    {
                        builder.Append(',');
                    }

                    firstEntry = false;
                    WriteQuoted(builder, Convert.ToString(entry.Key, CultureInfo.InvariantCulture) ?? string.Empty);
                    builder.Append(':');
                    WriteJson(builder, entry.Value);
                }

                builder.Append('}');
                return;
            case IEnumerable sequence and not string:
                builder.Append('[');
                var first = true;
                foreach (var item in sequence)
                {
                    if (!first)
                    {
                        builder.Append(',');
                    }

                    first = false;
                    WriteJson(builder, item);
                }

                builder.Append(']');
                return;
            default:
                if (IsNumber(value))
                {
                    builder.Append(FormatNumber(ToDouble(value)));
                    return;
                }

                // 未知类型在上游会是"枚举自有属性"，C# 里没有对应概念。
                // 配置值本来就只可能是 JSON 形状，走到这里说明有人塞了别的东西。
                builder.Append("{}");
                return;
        }
    }

    private static void WriteQuoted(StringBuilder builder, string text)
    {
        builder.Append('"');
        foreach (var character in text)
        {
            switch (character)
            {
                case '"':
                    builder.Append("\\\"");
                    break;
                case '\\':
                    builder.Append("\\\\");
                    break;
                case '\b':
                    builder.Append("\\b");
                    break;
                case '\f':
                    builder.Append("\\f");
                    break;
                case '\n':
                    builder.Append("\\n");
                    break;
                case '\r':
                    builder.Append("\\r");
                    break;
                case '\t':
                    builder.Append("\\t");
                    break;
                default:
                    if (character < 0x20)
                    {
                        // 与 JS 一致：控制字符走 \u00XX，其余（含全部中文）原样输出。
                        builder.Append("\\u").Append(((int)character).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        builder.Append(character);
                    }

                    break;
            }
        }

        builder.Append('"');
    }
}
