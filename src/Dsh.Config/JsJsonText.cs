namespace Dsh.Config;

/// <summary>
/// 一个字符串的 <c>JSON.stringify</c> 形式——**全仓唯一实现**。
/// </summary>
/// <remarks>
/// <para>
/// 只做 <c>JSON.stringify</c> 做的那些事：转义 <c>"</c> 与 <c>\</c>、给控制字符用短形式
/// （<c>\b \f \n \r \t</c>）或小写四位 <c>\u00XX</c>、其余字符（含非 ASCII、U+2028/U+2029、
/// <c>&lt;</c>、<c>&amp;</c>）**原样输出**。
/// </para>
/// <para>
/// <b>为什么不用 <c>System.Text.Json</c>。</b> 它的默认编码器会把非 ASCII 转成 <c>\uXXXX</c>、
/// 把 <c>&lt;</c>/<c>&amp;</c>/<c>+</c> 也转掉，与 <c>JSON.stringify</c> 不同；换
/// <c>UnsafeRelaxedJsonEscaping</c> 又会在 trim/AOT 下牵进反射路径。二十行的本地实现反而最短，
/// 且语义可逐条对。同一份规则在 <c>Dsh.Cmdline.Quote</c> 里还有一份（那个工程不引
/// <c>Dsh.Config</c>，为了一条诊断文本引进来不值得），两处都对着 <c>JSON.stringify</c> 核准过。
/// </para>
/// <para>
/// <b>为什么放在 <c>Dsh.Config</c> 而不是别处。</b> 第一个需要它的是补丁告警
/// （<see cref="PatchWarning"/>，<c>%C</c> 占位符的渲染就是 <c>JSON.stringify</c>）；
/// 第二个是 <c>Dsh.Boot.AppBoot</c> 的 profile 诊断，那个工程引 <c>Dsh.Config</c>，
/// 于是把实现提出来共用，而不是抄第三份。
/// </para>
/// </remarks>
public static class JsJsonText
{
    /// <summary>
    /// 把一个"字符串到字符串"的有序映射写成 <c>JSON.stringify(record)</c> 的形式（紧凑、无空格）。
    /// </summary>
    /// <param name="pairs">按声明顺序给出的键值对。</param>
    /// <returns>形如 <c>{"a":"b","c":"d"}</c> 的文本；空映射是 <c>{}</c>。</returns>
    /// <remarks>
    /// <para>
    /// <b>顺序是契约。</b> <c>JSON.stringify</c> 按对象自身的键顺序写出，而这条文本会原样出现在
    /// 用户看到的不兼容告警里（"requirements {...}"）；顺序变了，同一条告警在两个运行时里就
    /// 不再逐字节相同，diff 会假报"诊断文案改了"。所以入参要的是**有序**序列，不是
    /// <see cref="System.Collections.IDictionary"/>——后者的枚举顺序没有承诺。
    /// </para>
    /// <para>
    /// 值一律当字符串（上游这里唯一的用法是 <c>Record&lt;string, string&gt;</c> 的
    /// requirements）。真需要嵌套对象时另有 <c>Dsh.Ai</c> 的 <c>ContainerJson</c>，
    /// 那一个的消费者与这边不同，合并会把两个依赖方向绑死。
    /// </para>
    /// </remarks>
    public static string Record(IEnumerable<KeyValuePair<string, string>> pairs)
    {
        ArgumentNullException.ThrowIfNull(pairs);

        var builder = new System.Text.StringBuilder();
        builder.Append('{');
        var first = true;
        foreach (var (key, value) in pairs)
        {
            if (!first) builder.Append(',');
            first = false;
            builder.Append(Quote(key)).Append(':').Append(Quote(value));
        }

        builder.Append('}');
        return builder.ToString();
    }

    /// <summary>把文本包成 JSON 字符串字面量；<see langword="null"/> 写作 <c>null</c>（同 <c>JSON.stringify</c>）。</summary>
    /// <param name="text">原始文本。</param>
    /// <returns>带引号的字面量。</returns>
    public static string Quote(string? text)
    {
        if (text is null) return "null";

        var builder = new System.Text.StringBuilder(text.Length + 2);
        builder.Append('"');
        foreach (var character in text)
        {
            switch (character)
            {
                case '"': builder.Append("\\\""); break;
                case '\\': builder.Append("\\\\"); break;
                case '\b': builder.Append("\\b"); break;
                case '\f': builder.Append("\\f"); break;
                case '\n': builder.Append("\\n"); break;
                case '\r': builder.Append("\\r"); break;
                case '\t': builder.Append("\\t"); break;
                default:
                    if (character < 0x20)
                    {
                        builder.Append("\\u").Append(((int)character).ToString("x4", System.Globalization.CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        builder.Append(character);
                    }

                    break;
            }
        }

        builder.Append('"');
        return builder.ToString();
    }
}
