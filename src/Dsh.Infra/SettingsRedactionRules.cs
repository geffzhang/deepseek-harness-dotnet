namespace Dsh.Infra;

using System.Text.Json.Nodes;

/// <summary>脱敏器需要的 schema 结构视图（对应 schemastery 节点的关系面）。</summary>
public sealed record SettingsSchemaNode(
    string? Type = null,
    bool Secret = false,
    IReadOnlyDictionary<string, SettingsSchemaNode>? Properties = null,
    SettingsSchemaNode? Inner = null,
    IReadOnlyList<SettingsSchemaNode>? Branches = null);

/// <summary>一个 schema 声明的密钥位置。</summary>
public sealed record RedactedSecret(IReadOnlyList<string> Path, bool Set);

/// <summary>脱敏后的值与按路径去重后的密钥位置。</summary>
public sealed record RedactedSettings(JsonNode? Value, IReadOnlyList<RedactedSecret> Secrets);

/// <summary>按 schema 的 role('secret') 结构删除密钥并留下写-only 插槽记录。</summary>
public static class SettingsRedactionRules
{
    private static readonly object Removed = new();

    /// <summary>脱敏一份 JSON 数据；输入不会被修改。</summary>
    public static RedactedSettings Redact(SettingsSchemaNode schema, JsonNode? value)
    {
        ArgumentNullException.ThrowIfNull(schema);
        var secrets = new List<RedactedSecret>();
        var stripped = Walk(schema, value?.DeepClone(), [], secrets);
        var positions = new Dictionary<string, RedactedSecret>(StringComparer.Ordinal);
        foreach (var secret in secrets)
        {
            var key = PathKey(secret.Path);
            positions.TryGetValue(key, out var previous);
            positions[key] = previous is null || secret.Set ? secret : previous;
        }
        return new RedactedSettings(stripped == Removed ? null : (JsonNode?)stripped, [.. positions.Values]);
    }

    private static object? Walk(SettingsSchemaNode? node, JsonNode? value, string[] path, List<RedactedSecret> secrets)
    {
        if (node is null) return value;
        if (node.Secret)
        {
            secrets.Add(new RedactedSecret(path, value is not null));
            return Removed;
        }

        switch (node.Type)
        {
            case "object":
            {
                var properties = node.Properties ?? new Dictionary<string, SettingsSchemaNode>();
                if (value is not JsonObject source)
                {
                    var empty = new JsonObject();
                    foreach (var (key, child) in properties)
                    {
                        var result = Walk(child, null, [.. path, key], secrets);
                        if (result != Removed) empty[key] = (JsonNode?)result;
                    }
                    return empty.Count == 0 ? value : empty;
                }
                var rebuilt = new JsonObject();
                foreach (var (key, entry) in source)
                {
                    if (!properties.ContainsKey(key)) rebuilt[key] = entry?.DeepClone();
                }
                foreach (var (key, child) in properties)
                {
                    source.TryGetPropertyValue(key, out var found);
                    var result = Walk(child, found?.DeepClone(), [.. path, key], secrets);
                    if (result != Removed) rebuilt[key] = (JsonNode?)result;
                }
                return rebuilt;
            }
            case "dict":
            {
                if (value is not JsonObject source) return value;
                var rebuilt = new JsonObject();
                foreach (var (key, entry) in source)
                {
                    var result = Walk(node.Inner, entry?.DeepClone(), [.. path, key], secrets);
                    if (result != Removed) rebuilt[key] = (JsonNode?)result;
                }
                return rebuilt;
            }
            case "array":
            {
                if (value is not JsonArray source) return value;
                var rebuilt = new JsonArray();
                for (var index = 0; index < source.Count; index += 1)
                {
                    var result = Walk(node.Inner, source[index]?.DeepClone(), [.. path, index.ToString()], secrets);
                    rebuilt.Add(result == Removed ? null : (JsonNode?)result);
                }
                return rebuilt;
            }
            case "union":
            case "intersect":
            {
                object? current = value;
                foreach (var branch in node.Branches ?? [])
                {
                    current = Walk(branch, current as JsonNode, path, secrets);
                }
                return current;
            }
            case "transform":
                return Walk(node.Inner, value, path, secrets);
            default:
                return value;
        }
    }

    private static string PathKey(IReadOnlyList<string> path) =>
        string.Join('|', path.Select(part => $"{part.Length}:{part}"));
}
