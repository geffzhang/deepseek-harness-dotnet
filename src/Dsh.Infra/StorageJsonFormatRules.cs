namespace Dsh.Infra;

using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>storage-json 的单元状态。</summary>
public sealed record StorageUnitState(
    int Version,
    JsonNode? Global,
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, JsonNode?>> Tables);

/// <summary>storage-json 的单元身份。</summary>
public sealed record StorageUnitDescriptor(
    string Name,
    int Version,
    IReadOnlyList<string> Tables);

/// <summary>存储中不可接受的内容。</summary>
public sealed class StorageMediumException(string code, string message) : Exception(message)
{
    /// <summary>机器可读错误码。</summary>
    public string Code { get; } = code;
}

/// <summary>整单元与逐记录的 JSON 格式。</summary>
public static class StorageJsonFormatRules
{
    /// <summary>序列化整单元；键顺序按调用方给出的插入顺序。</summary>
    public static string Serialize(string name, StorageUnitState state)
    {
        var root = new JsonObject
        {
            ["unit"] = new JsonObject { ["name"] = name, ["version"] = state.Version },
            ["global"] = state.Global?.DeepClone(),
        };
        var tables = new JsonObject();
        foreach (var (table, records) in state.Tables)
        {
            var row = new JsonObject();
            foreach (var (key, value) in records) row[key] = value?.DeepClone();
            tables[table] = row;
        }
        root["tables"] = tables;
        return Pretty(root);
    }

    /// <summary>解析整单元；结构、身份和版本都必须正确。</summary>
    public static StorageUnitState Parse(string text, StorageUnitDescriptor descriptor)
    {
        JsonNode? document;
        try
        {
            document = JsonNode.Parse(text);
        }
        catch (JsonException)
        {
            throw Bad(descriptor, "file is not valid JSON");
        }
        if (document is not JsonObject root) throw Bad(descriptor, "file is not a JSON object");

        if (root["unit"] is not JsonObject unit
            || unit["name"] is not JsonValue { } name
            || name.GetValueKind() != JsonValueKind.String
            || name.GetValue<string>() != descriptor.Name
            || unit["version"] is not JsonValue { } version
            || version.GetValueKind() != JsonValueKind.Number
            || !version.TryGetValue<int>(out var stamped))
            throw Bad(descriptor, "missing or foreign unit header");

        if (stamped != descriptor.Version)
            throw new StorageMediumException("version-mismatch",
                $"unit '{descriptor.Name}': stored version {stamped} != expected {descriptor.Version}");

        if (root["tables"] is not JsonObject tables)
            throw Bad(descriptor, "tables is not an object");

        var result = new Dictionary<string, IReadOnlyDictionary<string, JsonNode?>>(StringComparer.Ordinal);
        foreach (var table in descriptor.Tables)
        {
            if (!tables.TryGetPropertyValue(table, out var value) || value is null)
            {
                result[table] = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
                continue;
            }
            if (value is not JsonObject records)
                throw Bad(descriptor, $"table '{table}' is not an object");
            result[table] = records.ToDictionary(
                entry => entry.Key, entry => entry.Value?.DeepClone(), StringComparer.Ordinal);
        }
        return new StorageUnitState(stamped, root["global"]?.DeepClone(), result);
    }

    /// <summary>序列化逐记录文档。</summary>
    public static string SerializeRecord(int version, JsonNode? value) =>
        Pretty(new JsonObject { ["version"] = version, ["record"] = value?.DeepClone() });

    /// <summary>解析逐记录文档；不可接受的版本返回 null。</summary>
    public static JsonNode? ParseRecord(string text, IReadOnlyList<int> versions)
    {
        JsonNode? document;
        try
        {
            document = JsonNode.Parse(text);
        }
        catch (JsonException)
        {
            return null;
        }
        if (document is not JsonObject root) return null;
        if (root["version"] is not JsonValue { } stamped
            || stamped.GetValueKind() != JsonValueKind.Number
            || !stamped.TryGetValue<int>(out var version)
            || !versions.Contains(version)) return null;
        return root["record"]?.DeepClone();
    }

    private static StorageMediumException Bad(StorageUnitDescriptor descriptor, string detail) =>
        new("malformed-medium", $"unit '{descriptor.Name}': {detail}");

    private static string Pretty(JsonNode node)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions
        {
            Indented = true,
            NewLine = "\n",
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }))
        {
            node.WriteTo(writer);
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan) + "\n";
    }
}
