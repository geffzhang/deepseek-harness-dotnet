namespace Dsh.Infra;

using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>MCP 资源结果的模型侧纯渲染（上游 renderResourceResult）。</summary>
public static class McpResourceRendering
{
    private static readonly JsonSerializerOptions Compact = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    /// <summary>把资源结果渲染成一条带服务器归属的文本；blob 只留长度描述。</summary>
    public static string RenderResourceResult(string server, JsonNode? value)
    {
        ArgumentNullException.ThrowIfNull(server);
        var clone = value?.DeepClone();
        ReplaceBlobs(clone);
        var rendered = clone?.ToJsonString(Compact) ?? "null";
        return $"MCP server: {server}\n{rendered}";
    }

    private static void ReplaceBlobs(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var property in obj.ToArray())
                {
                    if (property.Key == "blob"
                        && property.Value is JsonValue blob
                        && blob.TryGetValue<string>(out var text))
                    {
                        obj[property.Key] =
                            $"[binary resource: {text.Length} base64 characters; available to programmatic callers]";
                        continue;
                    }
                    ReplaceBlobs(property.Value);
                }
                break;

            case JsonArray array:
                foreach (var item in array) ReplaceBlobs(item);
                break;
        }
    }
}
