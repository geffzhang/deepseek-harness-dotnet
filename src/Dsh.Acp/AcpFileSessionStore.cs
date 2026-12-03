namespace Dsh.Acp;

using System.Text.Json.Nodes;

/// <summary>用 JSONL 文件保存已关闭会话头，供新建桥实例加载。</summary>
/// <remarks>只保存桥级列表/恢复所需的头，不保存活跃状态或取消状态。</remarks>
public sealed class AcpFileSessionStore(string path)
{
    private readonly string _path = Path.GetFullPath(path);

    /// <summary>读取全部头；重复 id 由注册表按字典去重。</summary>
    public IReadOnlyList<AcpPersistedHeader> Load()
    {
        if (!File.Exists(_path)) return [];
        var headers = new List<AcpPersistedHeader>();
        foreach (var line in File.ReadLines(_path))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            if (JsonNode.Parse(line) is not JsonObject node) continue;
            var id = String(node["sessionId"]);
            if (id is null) continue;
            headers.Add(new AcpPersistedHeader(
                id,
                String(node["cwd"]),
                Int64(node["createdAt"]),
                String(node["origin"]),
                String(node["parentSession"])));
        }
        return headers;
    }

    /// <summary>追加一条头；多次关闭同一 id 由加载端去重。</summary>
    public void Save(AcpPersistedHeader header)
    {
        ArgumentNullException.ThrowIfNull(header);
        var node = new JsonObject
        {
            ["sessionId"] = header.SessionId,
            ["createdAt"] = header.CreatedAt,
        };
        if (header.Cwd is not null) node["cwd"] = header.Cwd;
        if (header.Origin is not null) node["origin"] = header.Origin;
        if (header.ParentSession is not null) node["parentSession"] = header.ParentSession;

        var directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        File.AppendAllText(_path, node.ToJsonString() + "\n");
    }

    private static string? String(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static long Int64(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<long>(out var number) ? number : 0;
}
