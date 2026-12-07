namespace Dsh.Infra;

using System.Collections;
using System.Text.Json.Nodes;

/// <summary>配置 schema 的最小投影模型。</summary>
public sealed record ConfigSchemaNode(
    bool Volatile = false,
    string Type = "object",
    IReadOnlyDictionary<string, ConfigSchemaNode>? Dict = null);

/// <summary>解析配置里的 volatile 引用。</summary>
public sealed record VolatileConfig(object? Value);

/// <summary>settings 的 volatile 路径、表单投影与普通值提取。</summary>
public static class SettingsFormRules
{
    /// <summary>字段路径是否位于已声明的 volatile 节点之下。</summary>
    public static bool IsVolatilePath(ConfigSchemaNode schema, IReadOnlyList<string> path)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(path);
        if (schema.Volatile) return true;
        if (path.Count == 0 || schema.Dict is null) return false;
        var key = path[0];
        return schema.Dict.TryGetValue(key, out var child) && IsVolatilePath(child, path.Skip(1).ToArray());
    }

    /// <summary>只投影 schema 声明的字段；unevaluated `!!js` 表达式整体保留。</summary>
    public static JsonNode? ProjectForm(ConfigSchemaNode schema, JsonNode? value)
    {
        ArgumentNullException.ThrowIfNull(schema);
        if (schema.Type != "object" || value is not JsonObject source || IsExpression(source))
            return value?.DeepClone();

        var result = new JsonObject();
        if (schema.Dict is null) return result;
        foreach (var (key, child) in schema.Dict)
        {
            if (!source.TryGetPropertyValue(key, out var field) || field is null) continue;
            result[key] = ProjectForm(child, field);
        }
        return result;
    }

    /// <summary>去掉 volatile 引用并拆出普通 JSON 形状的值。</summary>
    public static object? PlainConfig(object? value) => value switch
    {
        VolatileConfig wrapper => PlainConfig(wrapper.Value),
        JsonObject obj => PlainObject(obj),
        JsonArray array => PlainArray(array),
        IDictionary<string, object?> map => map.ToDictionary(
            entry => entry.Key, entry => PlainConfig(entry.Value), StringComparer.Ordinal),
        IList list => list.Cast<object?>().Select(PlainConfig).ToArray(),
        _ => value,
    };

    private static object PlainObject(JsonObject obj) => obj.ToDictionary(
        entry => entry.Key, entry => PlainConfig(entry.Value), StringComparer.Ordinal);

    private static object PlainArray(JsonArray array) =>
        array.Select(PlainConfig).ToArray();

    private static bool IsExpression(JsonObject obj) =>
        obj.Count == 1
        && obj.TryGetPropertyValue("__jsExpr", out var expression)
        && expression is JsonValue { } node
        && node.GetValueKind() == System.Text.Json.JsonValueKind.String;
}
