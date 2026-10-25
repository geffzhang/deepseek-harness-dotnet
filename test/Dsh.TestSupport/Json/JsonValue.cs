namespace Dsh.TestSupport.Json;

/// <summary>
/// 一个保留**属性插入顺序**与**数字源拼写**的 JSON 值树。
/// </summary>
/// <remarks>
/// <para>
/// 为什么不用 <c>JsonNode</c> / <c>JsonSerializer</c>：dsh 的会话 JSONL 与 stdout 帧都要求
/// 逐字节一致（<c>S002</c>：字段顺序本身是契约），而 <c>System.Text.Json</c> 的默认序列化
/// 既不保证属性顺序也不保证数字/字符串的转义拼写与 <c>JSON.stringify</c> 一致。
/// 上游的归一化实现（<c>packages/test-support/session-snapshot/src/normalize.ts</c>）是
/// "parse 成 JS 对象 → 改值 → JSON.stringify"，本类型存在的唯一目的就是让 C# 侧
/// 复现同一条路径的输出字节。
/// </para>
/// <para>
/// 与 JS 的一处**刻意偏差**：数字保留源拼写，而不是经由 <c>double</c> 往返。
/// JS 的 <c>JSON.parse</c> 会把所有数字变成 double，超过 2^53 的整数会被静默截断
/// （<c>12345678901234567890</c> → <c>12345678901234567000</c>）。本仓不复制这个损失——
/// 差异登记见 <c>N012</c>。
/// </para>
/// </remarks>
public abstract class JsonValue
{
    /// <summary>按 <c>JSON.parse</c> 的严格度解析一行 JSON 文本。</summary>
    /// <param name="text">JSON 文本（前导/尾随空白允许，注释与尾随逗号不允许）。</param>
    /// <returns>解析得到的值树。</returns>
    /// <exception cref="JsonParseException">文本不是合法 JSON。</exception>
    public static JsonValue Parse(string text) => JsonParser.Parse(text);

    /// <summary>
    /// 按 <c>JSON.stringify</c> 的规则序列化为紧凑 JSON（无空格、保留属性顺序）。
    /// </summary>
    /// <returns>紧凑 JSON 文本。</returns>
    public string ToCompactJson()
    {
        var builder = new System.Text.StringBuilder();
        JsJsonWriter.Write(this, builder);
        return builder.ToString();
    }

    /// <inheritdoc />
    public override string ToString() => ToCompactJson();
}
