namespace Dsh.Schema.Tests;

/// <summary>构造 schema 的语法糖（只为让测试读起来像上游的配置声明）。</summary>
internal static class Schema
{
    /// <summary>对象字段表。</summary>
    /// <param name="pairs">字段名与 schema。</param>
    /// <returns>字段表。</returns>
    public static IReadOnlyDictionary<string, SchemaNode> Fields(params (string Key, SchemaNode Node)[] pairs)
    {
        var dict = new Dictionary<string, SchemaNode>(StringComparer.Ordinal);
        foreach (var (key, node) in pairs)
        {
            dict[key] = node;
        }

        return dict;
    }

    /// <summary>对象。</summary>
    /// <param name="pairs">字段名与 schema。</param>
    /// <returns>节点。</returns>
    public static SchemaNode Object(params (string Key, SchemaNode Node)[] pairs) =>
        SchemaNode.Object(Fields(pairs));

    /// <summary>一个普通的配置对象（<c>IDictionary&lt;string, object?&gt;</c>，与 JSON 解析产物同形状）。</summary>
    /// <param name="pairs">键值。</param>
    /// <returns>可变字典。</returns>
    public static Dictionary<string, object?> Config(params (string Key, object? Value)[] pairs)
    {
        var dict = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in pairs)
        {
            dict[key] = value;
        }

        return dict;
    }
}
