namespace Dsh.Acp;

using System.Text.Json.Nodes;

/// <summary>把 ACP wire 上的 <c>mcpServers</c> 数组读成已分派的声明对象。</summary>
/// <remarks>只做形状分派与有序条目读取；绝对路径、URL、env/header 合法性由 <see cref="AcpMcp"/> 校验。</remarks>
public static class AcpMcpWire
{
    /// <summary>读取一条声明数组；缺席等同空数组。</summary>
    public static IReadOnlyList<AcpMcpServer> Parse(JsonArray? servers)
    {
        if (servers is null) return [];
        var result = new List<AcpMcpServer>(servers.Count);
        foreach (var node in servers)
        {
            if (node is not JsonObject server
                || server["name"] is not JsonValue nameValue
                || nameValue.GetValueKind() != System.Text.Json.JsonValueKind.String)
            {
                throw new AcpMcpConfigException("mcpServers requires a string name");
            }

            var name = nameValue.GetValue<string>();
            var type = String(server["type"]);
            var entries = Entries(server["env"] as JsonArray);
            if (type is null)
            {
                if (server["command"] is not JsonValue command
                    || command.GetValueKind() != System.Text.Json.JsonValueKind.String)
                {
                    throw new AcpMcpConfigException("mcpServers[].command requires a string");
                }
                result.Add(new AcpMcpStdioServer(
                    name, command.GetValue<string>(), Args(server["args"]), entries));
            }
            else if (type == "http")
            {
                if (server["url"] is not JsonValue url
                    || url.GetValueKind() != System.Text.Json.JsonValueKind.String)
                {
                    throw new AcpMcpConfigException("mcpServers[].url requires a string");
                }
                result.Add(new AcpMcpHttpServer(name, url.GetValue<string>(), Entries(server["headers"] as JsonArray)));
            }
            else
            {
                result.Add(new AcpMcpUnsupportedServer(name, type));
            }
        }
        return result;
    }

    private static object? Args(JsonNode? node)
    {
        if (node is not JsonArray array) return node;
        var args = new List<string>(array.Count);
        foreach (var item in array)
        {
            if (String(item) is not { } value)
            {
                throw new AcpMcpConfigException("mcpServers[].args must be an array of strings");
            }
            args.Add(value);
        }
        return args;
    }

    private static IReadOnlyList<AcpMcpEntry> Entries(JsonArray? array)
    {
        if (array is null) return [];
        var entries = new List<AcpMcpEntry>(array.Count);
        foreach (var node in array)
        {
            if (node is not JsonObject item
                || String(item["name"]) is not { } name
                || String(item["value"]) is not { } value)
            {
                throw new AcpMcpConfigException("mcpServers entries require string name and value");
            }
            entries.Add(new AcpMcpEntry(name, value));
        }
        return entries;
    }

    private static string? String(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}
