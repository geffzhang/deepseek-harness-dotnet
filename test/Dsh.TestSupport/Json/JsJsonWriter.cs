namespace Dsh.TestSupport.Json;

using System.Globalization;
using System.Text;

/// <summary>
/// 复现 <c>JSON.stringify(value)</c> 的紧凑输出（无缩进、无多余空格）。
/// </summary>
/// <remarks>
/// <para>
/// 归一化产出的每一字节都要与上游比对，所以这里不是"一个 JSON 序列化器"，而是
/// <c>JSON.stringify</c> 的等价实现。三条规则必须照抄：
/// </para>
/// <list type="number">
/// <item><description>属性顺序 = 插入顺序，不排序、不分组；</description></item>
/// <item><description>转义集合只有 <c>" \ \b \f \n \r \t</c> 与 <c>&lt; 0x20</c> 的 <c>\u00XX</c>，
/// 其余字符（含 <c>0x7f</c> 与全部非 ASCII）原样输出；</description></item>
/// <item><description>不成对的代理项按 ES2019 "well-formed JSON.stringify" 转成 <c>\udXXX</c>。</description></item>
/// </list>
/// <para>
/// 数字直接输出源拼写（<see cref="JsonNumber.RawText"/>）——这是与 JS 的刻意偏差（<c>N012</c>）：
/// JS 会把 <c>1e3</c> 变成 <c>1000</c>、把超过 2^53 的整数静默截断，我们两者都不复制。
/// 上游日志里出现的数字都是小整数，所以正常输入下本偏差**不可观测**。
/// </para>
/// </remarks>
public static class JsJsonWriter
{
    /// <summary>把一个 JSON 值写成紧凑文本。</summary>
    /// <param name="value">要写的值。</param>
    /// <param name="builder">目标缓冲区。</param>
    /// <exception cref="ArgumentOutOfRangeException">遇到未知节点类型。</exception>
    public static void Write(JsonValue value, StringBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(builder);

        switch (value)
        {
            case JsonNull:
                builder.Append("null");
                break;
            case JsonBoolean boolean:
                builder.Append(boolean.Value ? "true" : "false");
                break;
            case JsonNumber number:
                builder.Append(number.RawText);
                break;
            case JsonString text:
                WriteString(text.Value, builder);
                break;
            case JsonArray array:
                WriteArray(array, builder);
                break;
            case JsonObject instance:
                WriteObject(instance, builder);
                break;
            default:
                throw new ArgumentOutOfRangeException(
                    nameof(value), value.GetType(), "Unknown JSON node type");
        }
    }

    /// <summary>把一个 JSON 值写成紧凑文本。</summary>
    /// <param name="value">要写的值。</param>
    /// <returns>紧凑 JSON 文本。</returns>
    public static string ToCompactJson(JsonValue value)
    {
        var builder = new StringBuilder();
        Write(value, builder);
        return builder.ToString();
    }

    /// <summary>按 <c>JSON.stringify</c> 规则写一个字符串字面量（含引号）。</summary>
    /// <param name="value">字符串值。</param>
    /// <param name="builder">目标缓冲区。</param>
    public static void WriteString(string value, StringBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(builder);

        builder.Append('"');
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            switch (c)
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
                    if (c < 0x20)
                    {
                        AppendUnicodeEscape(c, builder);
                    }
                    else if (char.IsHighSurrogate(c) && i + 1 < value.Length
                             && char.IsLowSurrogate(value[i + 1]))
                    {
                        builder.Append(c).Append(value[i + 1]);
                        i++;
                    }
                    else if (char.IsSurrogate(c))
                    {
                        AppendUnicodeEscape(c, builder);
                    }
                    else
                    {
                        builder.Append(c);
                    }

                    break;
            }
        }

        builder.Append('"');
    }

    private static void AppendUnicodeEscape(char c, StringBuilder builder) =>
        builder.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));

    private static void WriteArray(JsonArray array, StringBuilder builder)
    {
        builder.Append('[');
        for (var i = 0; i < array.Count; i++)
        {
            if (i > 0)
            {
                builder.Append(',');
            }

            Write(array[i], builder);
        }

        builder.Append(']');
    }

    private static void WriteObject(JsonObject instance, StringBuilder builder)
    {
        builder.Append('{');
        var first = true;
        foreach (var member in instance.Members)
        {
            if (!first)
            {
                builder.Append(',');
            }

            first = false;
            WriteString(member.Key, builder);
            builder.Append(':');
            Write(member.Value, builder);
        }

        builder.Append('}');
    }
}
