namespace Dsh.Cosmokit;

using System.Globalization;

/// <summary>JS <c>String(number)</c> / <c>JSON.stringify(number)</c> 的数字落地格式（ECMA-262 的 Number::toString）。</summary>
/// <remarks>
/// <para>
/// <b>为什么不能直接用 <c>double.ToString()</c>。</b> 两边都是"最短往返"，但落地格式的规则不同：
/// .NET 给 <c>1E-05</c>，JS 给 <c>0.00001</c>；.NET 给 <c>1E+21</c>，JS 给 <c>1e+21</c>。
/// 于是"把同一个数字写进 JSON"这件事在两个运行时里产出不同字节——对那些
/// **字节本身就是契约**的地方（配置指纹、投影状态键、会话 JSONL）这是行为差异，不是排版差异。
/// </para>
/// <para>
/// <b>为什么住在 <see cref="Dsh.Cosmokit"/>。</b> 这个格式化器原本长在
/// <c>Dsh.Schema.JsValue</c> 上，当时的唯一消费者是 schemastery 的错误消息。
/// 到 B1.4 出现了第二个消费者（重试策略键要复现 <c>JSON.stringify([...])</c>），
/// 而那个消费者所在的工程**不该**引 <c>Dsh.Schema</c>（它会带进整条校验链）。
/// 与其抄第二份，不如把唯一一份放到两者都能引的叶子层。`C091` 里记的那笔
/// "将来要在 Dsh.Cosmokit 合流"从这里开始还。
/// </para>
/// <para>
/// <b>它只做数字。</b> 字符串转义在 <see cref="JsStrings.Quote"/>，
/// 容器与嵌套在 <c>Dsh.Ai</c> 的 <c>ContainerJson</c>。三者拼起来才是 <c>JSON.stringify</c>，
/// 但它们的消费者各不相同，合成一个"大而全的 JS 序列化器"会把三个依赖方向绑死。
/// </para>
/// </remarks>
public static class JsNumbers
{
    /// <summary>把数字格式化成 JS 的 <c>String(value)</c>。</summary>
    /// <param name="value">数字。</param>
    /// <returns>JS 会产出的文本。</returns>
    /// <remarks>
    /// 非有限值在这里返回 <c>NaN</c> / <c>Infinity</c> / <c>-Infinity</c>，
    /// 因为在 JS 里 <c>String(NaN)</c> 确实是那三个词。但 <c>JSON.stringify</c> 对它们
    /// 写的是 <see langword="null"/>——**那是序列化器的规则，不是格式化器的规则**，
    /// 所以由调用方（<c>ContainerJson</c>）单独判断，别在这里提前合并。
    /// </remarks>
    public static string Format(double value)
    {
        if (double.IsNaN(value))
        {
            return "NaN";
        }

        if (double.IsPositiveInfinity(value))
        {
            return "Infinity";
        }

        if (double.IsNegativeInfinity(value))
        {
            return "-Infinity";
        }

        if (value == 0)
        {
            // JS 的 String(-0) 是 "0"，符号被丢掉。
            return "0";
        }

        var negative = value < 0;
        var (digits, pointPosition) = Decompose(Math.Abs(value).ToString("R", CultureInfo.InvariantCulture));

        var body = Render(digits, pointPosition);
        return negative ? "-" + body : body;
    }

    private static (string Digits, int PointPosition) Decompose(string shortest)
    {
        var exponent = 0;
        var exponentAt = shortest.AsSpan().IndexOfAny('E', 'e');
        if (exponentAt >= 0)
        {
            exponent = int.Parse(shortest[(exponentAt + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
            shortest = shortest[..exponentAt];
        }

        var pointPosition = shortest.IndexOf('.', StringComparison.Ordinal);
        if (pointPosition < 0)
        {
            pointPosition = shortest.Length;
        }
        else
        {
            shortest = shortest.Remove(pointPosition, 1);
        }

        var trimmed = shortest.TrimStart('0');
        pointPosition -= shortest.Length - trimmed.Length;
        trimmed = trimmed.TrimEnd('0');

        return trimmed.Length == 0 ? ("0", 1) : (trimmed, pointPosition + exponent);
    }

    private static string Render(string digits, int pointPosition)
    {
        var length = digits.Length;

        // k ≤ n ≤ 21：整数，后面补零
        if (length <= pointPosition && pointPosition <= 21)
        {
            return digits + new string('0', pointPosition - length);
        }

        // 0 < n ≤ 21：小数点落在数字串中间
        if (pointPosition is > 0 and <= 21)
        {
            return digits[..pointPosition] + "." + digits[pointPosition..];
        }

        // −6 < n ≤ 0：小数的 0.000… 形式
        if (pointPosition is > -6 and <= 0)
        {
            return "0." + new string('0', -pointPosition) + digits;
        }

        // 其余走指数形式，且指数部分不带前导零
        var head = length > 1 ? digits[..1] + "." + digits[1..] : digits;
        var exponent = pointPosition - 1;
        var sign = exponent >= 0 ? "+" : "-";
        return head + "e" + sign + Math.Abs(exponent).ToString(CultureInfo.InvariantCulture);
    }
}
