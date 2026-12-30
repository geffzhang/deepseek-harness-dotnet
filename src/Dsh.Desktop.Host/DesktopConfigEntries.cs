namespace Dsh.Desktop.Host;

using System.Text;
using System.Text.Json.Nodes;

/// <summary>桌面 <c>config.json</c> cordis 条目数组的原子写入原语（N037 设置面共用）。</summary>
/// <remarks>
/// <b>先解析全量、再原子替换：</b> 只替换同名条目，其余 cordis 条目按原顺序保留；
/// 同目录临时文件写完后 <c>File.Move(overwrite: true)</c>，失败时不留半截配置。
/// </remarks>
public static class DesktopConfigEntries
{
    /// <summary>读取顶层 cordis 条目数组；文件不存在时返回空数组。</summary>
    public static JsonArray ReadRoot(string configPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(configPath);
        if (!File.Exists(configPath)) return [];
        JsonNode? parsed;
        try
        {
            parsed = JsonNode.Parse(File.ReadAllText(configPath));
        }
        catch (System.Text.Json.JsonException error)
        {
            throw new InvalidOperationException("desktop config file is not valid JSON", error);
        }
        return parsed as JsonArray
            ?? throw new InvalidOperationException("desktop config file must be a top-level array of entries");
    }

    /// <summary>读取条目的 <c>name</c> 字段（非字符串返回 <see langword="null"/>）。</summary>
    public static string? NameOf(JsonNode? entry) =>
        entry is JsonObject obj
        && obj["name"] is JsonValue value
        && value.TryGetValue<string>(out var text) ? text : null;

    /// <summary>按名称查找条目配置对象；没有该条目返回 <see langword="null"/>。</summary>
    public static JsonObject? ConfigOf(JsonArray root, string entryName)
    {
        foreach (var entry in root)
        {
            if (string.Equals(NameOf(entry), entryName, StringComparison.Ordinal))
                return entry is JsonObject obj && obj["config"] is JsonObject config ? config : null;
        }
        return null;
    }

    /// <summary>原子写入一个 cordis 条目，移除所有同名旧条目并保持其余条目顺序。</summary>
    public static void WriteEntry(string configPath, string entryName, JsonObject entry)
    {
        ArgumentException.ThrowIfNullOrEmpty(configPath);
        ArgumentException.ThrowIfNullOrEmpty(entryName);
        ArgumentNullException.ThrowIfNull(entry);
        if (!string.Equals(NameOf(entry), entryName, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"desktop config entry name must be \"{entryName}\"");
        }
        var root = ReadRoot(configPath);
        for (var index = root.Count - 1; index >= 0; index--)
        {
            if (string.Equals(NameOf(root[index]), entryName, StringComparison.Ordinal))
                root.RemoveAt(index);
        }
        // 调用方常从另一份已解析的 config 树里取出条目；深拷贝避免"节点已有父节点"并防止污染调用方对象。
        JsonNode node = entry.DeepClone();
        root.Add(node);

        var directory = Path.GetDirectoryName(Path.GetFullPath(configPath))
            ?? throw new InvalidOperationException("cannot resolve desktop config directory");
        Directory.CreateDirectory(directory);
        var temp = Path.Combine(directory, $".{Path.GetFileName(configPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temp,
                root.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }) + "\n",
                new UTF8Encoding(false));
            File.Move(temp, configPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
