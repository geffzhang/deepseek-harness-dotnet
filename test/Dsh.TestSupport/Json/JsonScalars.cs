namespace Dsh.TestSupport.Json;

/// <summary>JSON 字符串（保存**解码后**的值；序列化时按 <c>JSON.stringify</c> 的规则重新转义）。</summary>
/// <param name="value">解码后的字符串值。</param>
public sealed class JsonString(string value) : JsonValue
{
    /// <summary>解码后的字符串值。</summary>
    public string Value { get; } = value;

    /// <summary>从字符串创建。</summary>
    /// <param name="value">字符串值。</param>
    /// <returns>JSON 字符串节点。</returns>
    public static JsonString Of(string value) => new(value);
}

/// <summary>
/// JSON 数字（保存**源拼写**）。
/// </summary>
/// <param name="rawText">原始数字 token，例如 <c>0</c>、<c>1.5</c>、<c>1e3</c>。</param>
/// <remarks>
/// 只有被归一化改写的地方会被替换成 <see cref="Zero"/>（字面量 <c>0</c>）；
/// 其余数字原样输出，避免 JS 的 double 往返损失（<c>N012</c>）。
/// </remarks>
public sealed class JsonNumber(string rawText) : JsonValue
{
    /// <summary>原始数字 token。</summary>
    public string RawText { get; } = rawText;

    /// <summary>归一化用的零值。</summary>
    public static JsonNumber Zero { get; } = new("0");

    /// <summary>尝试按 64 位整数读取（仅用于序号之类的结构化字段）。</summary>
    /// <param name="value">读出的值。</param>
    /// <returns>能按整数读取为 <see langword="true"/>。</returns>
    public bool TryGetInt64(out long value) =>
        long.TryParse(RawText, System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out value);

    /// <summary>从整数创建。</summary>
    /// <param name="value">整数值。</param>
    /// <returns>JSON 数字节点。</returns>
    public static JsonNumber FromInt64(long value) =>
        new(value.ToString(System.Globalization.CultureInfo.InvariantCulture));
}

/// <summary>JSON 布尔。</summary>
/// <param name="value">布尔值。</param>
public sealed class JsonBoolean(bool value) : JsonValue
{
    /// <summary>布尔值。</summary>
    public bool Value { get; } = value;

    /// <summary><c>true</c> 单例。</summary>
    public static JsonBoolean True { get; } = new(true);

    /// <summary><c>false</c> 单例。</summary>
    public static JsonBoolean False { get; } = new(false);
}

/// <summary>JSON <c>null</c>。</summary>
public sealed class JsonNull : JsonValue
{
    private JsonNull()
    {
    }

    /// <summary>单例。</summary>
    public static JsonNull Instance { get; } = new();
}
