namespace Dsh.Desktop.Host;

using System.Text;
using System.Text.Json.Nodes;

/// <summary>一个已命名的子代理 preset（N037 设置 UI／preset 操作面）。</summary>
/// <remarks>
/// <b>Preset 不是第二份 provider 配置。</b> 它只声明「用哪一个已配置的 provider、可选的 model 覆盖、
/// 给人看的名称与说明」，provider 的真实启动参数仍由 <see cref="DesktopSubagentProviderSettings"/>
/// 管理的 <c>desktop-subagent-providers</c> 条目给出；这样 preset 的增删与切换不会复制凭据或命令。
/// </remarks>
public sealed record SubagentPreset(
    string Id,
    string Name,
    string ProviderName,
    string? Model,
    string Description)
{
    /// <summary>构造并校验一个 preset。</summary>
    public static SubagentPreset Create(
        string id,
        string name,
        string providerName,
        string? model = null,
        string description = "")
    {
        if (string.IsNullOrWhiteSpace(id) || id.Any(char.IsWhiteSpace))
        {
            throw new InvalidOperationException($"{DesktopSubagentPresetSettings.ConfigEntryName}: preset id must be nonempty without whitespace");
        }
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new InvalidOperationException($"{DesktopSubagentPresetSettings.ConfigEntryName}: preset name must be nonempty");
        }
        if (string.IsNullOrWhiteSpace(providerName))
        {
            throw new InvalidOperationException($"{DesktopSubagentPresetSettings.ConfigEntryName}: preset providerName must be nonempty");
        }
        if (model is not null && string.IsNullOrWhiteSpace(model))
        {
            throw new InvalidOperationException($"{DesktopSubagentPresetSettings.ConfigEntryName}: preset model must be nonempty when present");
        }
        return new SubagentPreset(id, name.Trim(), providerName.Trim(), model?.Trim(), description ?? string.Empty);
    }
}

/// <summary>桌面配置中全部 preset 与当前选中项。</summary>
public sealed record DesktopSubagentPresetDocument(
    IReadOnlyList<SubagentPreset> Presets,
    string? ActivePresetId)
{
    /// <summary>当前选中的 preset；没有选中项时为 <see langword="null"/>。</summary>
    public SubagentPreset? ActivePreset =>
        ActivePresetId is null ? null : Presets.FirstOrDefault(preset => preset.Id == ActivePresetId);
}

/// <summary>设置 UI 面向的只读＋preset 操作契约（不暴露 <c>Context</c>）。</summary>
public interface IDesktopSubagentSettings
{
    /// <summary>当前配置文件里的 preset 列表与选中项。</summary>
    DesktopSubagentPresetDocument Snapshot();

    /// <summary>当前已注册（或配置文件已声明）的外部 provider 名称。</summary>
    IReadOnlyList<string> ProviderNames();

    /// <summary>按 id 新增或更新一个 preset，并立即写盘／热切换。</summary>
    void SavePreset(SubagentPreset preset);

    /// <summary>按 id 删除一个 preset；若删的是选中项则清空选中态。</summary>
    void DeletePreset(string id);

    /// <summary>选中一个已存在的 preset，并立即写盘／热切换。</summary>
    void SelectPreset(string id);
}

/// <summary>
/// 桌面 <c>config.json</c> 中 preset 条目的持久化与校验（上游 Host-owned Subagent 设置面）。
/// </summary>
/// <remarks>
/// <para>
/// <b>条目形状：</b>
/// <c>{"id":"subagent-presets","name":"desktop-subagent-presets","config":{"activePreset":"...","presets":[...]}}</c>。
/// </para>
/// <para>
/// <b>先校验后写盘：</b> 所有改动在内存中完成全量校验，最后以同目录临时文件原子替换；
/// 失败时不触碰原配置文件。写入只替换 <c>desktop-subagent-presets</c> 条目，其余 cordis 条目原样保留。
/// </para>
/// </remarks>
public static class DesktopSubagentPresetSettings
{
    /// <summary>承载 preset 列表的 cordis 条目名。</summary>
    public const string ConfigEntryName = "desktop-subagent-presets";

    /// <summary>读取并校验 preset 条目；没有该条目时返回空文档。</summary>
    public static DesktopSubagentPresetDocument Read(string configPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(configPath);
        if (!File.Exists(configPath)) return new DesktopSubagentPresetDocument([], null);

        JsonNode? parsed;
        try
        {
            parsed = JsonNode.Parse(File.ReadAllText(configPath));
        }
        catch (System.Text.Json.JsonException error)
        {
            throw new InvalidOperationException($"{ConfigEntryName}: config file is not valid JSON", error);
        }
        if (parsed is not JsonArray entries)
        {
            throw new InvalidOperationException($"{ConfigEntryName}: config file must be a top-level array of entries");
        }

        var sections = new List<JsonObject>();
        foreach (var entry in entries)
        {
            if (entry is JsonObject item
                && item["name"] is JsonValue name
                && name.TryGetValue<string>(out var text)
                && string.Equals(text, ConfigEntryName, StringComparison.Ordinal))
            {
                sections.Add(item);
            }
        }
        if (sections.Count == 0) return new DesktopSubagentPresetDocument([], null);
        if (sections.Count > 1)
        {
            throw new InvalidOperationException($"{ConfigEntryName}: duplicate configuration entry");
        }
        if (sections[0]["config"] is not JsonObject section)
        {
            throw new InvalidOperationException($"{ConfigEntryName}: expected config to be an object");
        }
        if (!section.ContainsKey("presets")) return new DesktopSubagentPresetDocument([], null);
        if (section["presets"] is not JsonArray nodes)
        {
            throw new InvalidOperationException($"{ConfigEntryName}: expected presets to be an array");
        }

        var presets = new List<SubagentPreset>(nodes.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in nodes)
        {
            if (node is not JsonObject fields)
            {
                throw new InvalidOperationException($"{ConfigEntryName}: expected each preset to be an object");
            }
            var preset = SubagentPreset.Create(
                RequiredString(fields, "id"),
                RequiredString(fields, "name"),
                RequiredString(fields, "providerName"),
                OptionalString(fields, "model"),
                OptionalFreeString(fields, "description"));
            if (!seen.Add(preset.Id))
            {
                throw new InvalidOperationException($"{ConfigEntryName}: duplicate preset id \"{preset.Id}\"");
            }
            presets.Add(preset);
        }

        var active = OptionalString(section, "activePreset");
        if (active is not null && !seen.Contains(active))
        {
            throw new InvalidOperationException($"{ConfigEntryName}: activePreset \"{active}\" is not declared in presets");
        }
        return new DesktopSubagentPresetDocument(presets, active);
    }

    /// <summary>按 id 新增或更新一个 preset（纯函数，不做 IO）。</summary>
    public static DesktopSubagentPresetDocument Upsert(
        this DesktopSubagentPresetDocument document,
        SubagentPreset preset)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(preset);
        // 复用 Create 的字段纪律，防止绕过构造函数直接 new 出非法 record。
        var validated = SubagentPreset.Create(preset.Id, preset.Name, preset.ProviderName, preset.Model, preset.Description);
        var list = document.Presets.Where(item => item.Id != validated.Id).Append(validated).ToArray();
        // 第一次保存 preset 时自动选中它，避免 UI 里"存了却没生效"的错觉。
        var active = document.ActivePresetId ?? validated.Id;
        return new DesktopSubagentPresetDocument(list, active);
    }

    /// <summary>按 id 删除一个 preset（纯函数，删中选中项则清空选中态）。</summary>
    public static DesktopSubagentPresetDocument Delete(
        this DesktopSubagentPresetDocument document,
        string id)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new InvalidOperationException($"{ConfigEntryName}: preset id must be nonempty");
        }
        var list = document.Presets.Where(item => item.Id != id).ToArray();
        var active = document.ActivePresetId == id ? null : document.ActivePresetId;
        return new DesktopSubagentPresetDocument(list, active);
    }

    /// <summary>选中一个已存在的 preset（纯函数，不做 IO）。</summary>
    public static DesktopSubagentPresetDocument Select(
        this DesktopSubagentPresetDocument document,
        string id)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new InvalidOperationException($"{ConfigEntryName}: preset id must be nonempty");
        }
        if (!document.Presets.Any(item => item.Id == id))
        {
            throw new InvalidOperationException($"{ConfigEntryName}: unknown preset id \"{id}\"");
        }
        return new DesktopSubagentPresetDocument(document.Presets, id);
    }

    /// <summary>校验全部 preset 引用的 provider 都已配置，并原子写回配置文件。</summary>
    /// <param name="configPath">桌面配置文件路径。</param>
    /// <param name="document">待写入的 preset 文档。</param>
    /// <param name="configuredProviders">已声明的外部 provider 名称（由 <see cref="DesktopSubagentProviderSettings.Read"/> 得到）。</param>
    public static void Write(
        string configPath,
        DesktopSubagentPresetDocument document,
        IReadOnlyList<string> configuredProviders)
    {
        ArgumentException.ThrowIfNullOrEmpty(configPath);
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(configuredProviders);

        var known = new HashSet<string>(configuredProviders, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var preset in document.Presets)
        {
            var validated = SubagentPreset.Create(preset.Id, preset.Name, preset.ProviderName, preset.Model, preset.Description);
            if (!seen.Add(validated.Id))
            {
                throw new InvalidOperationException($"{ConfigEntryName}: duplicate preset id \"{validated.Id}\"");
            }
            if (!known.Contains(validated.ProviderName))
            {
                throw new InvalidOperationException($"{ConfigEntryName}: preset \"{validated.Id}\" references unconfigured provider \"{validated.ProviderName}\"");
            }
        }
        if (document.ActivePresetId is not null && !seen.Contains(document.ActivePresetId))
        {
            throw new InvalidOperationException($"{ConfigEntryName}: activePreset \"{document.ActivePresetId}\" is not declared in presets");
        }

        JsonArray root;
        if (File.Exists(configPath))
        {
            try
            {
                root = JsonNode.Parse(File.ReadAllText(configPath)) as JsonArray
                    ?? throw new InvalidOperationException($"{ConfigEntryName}: config file must be a top-level array of entries");
            }
            catch (System.Text.Json.JsonException error)
            {
                throw new InvalidOperationException($"{ConfigEntryName}: config file is not valid JSON", error);
            }
        }
        else
        {
            root = [];
        }

        for (var index = root.Count - 1; index >= 0; index--)
        {
            if (root[index] is JsonObject item
                && item["name"] is JsonValue name
                && name.TryGetValue<string>(out var text)
                && string.Equals(text, ConfigEntryName, StringComparison.Ordinal))
            {
                root.RemoveAt(index);
            }
        }

        var presets = new JsonArray();
        foreach (var preset in document.Presets)
        {
            var item = new JsonObject
            {
                ["id"] = preset.Id,
                ["name"] = preset.Name,
                ["providerName"] = preset.ProviderName,
                ["description"] = preset.Description,
            };
            if (preset.Model is not null) item["model"] = preset.Model;
            JsonNode node = item;
            presets.Add(node);
        }
        var config = new JsonObject { ["presets"] = presets };
        if (document.ActivePresetId is not null) config["activePreset"] = document.ActivePresetId;
        JsonNode entry = new JsonObject
        {
            ["id"] = "subagent-presets",
            ["name"] = ConfigEntryName,
            ["config"] = config,
        };
        root.Add(entry);

        var directory = Path.GetDirectoryName(Path.GetFullPath(configPath))
            ?? throw new InvalidOperationException($"{ConfigEntryName}: cannot resolve config directory");
        Directory.CreateDirectory(directory);
        var temp = Path.Combine(directory, $".{Path.GetFileName(configPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temp, root.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }) + "\n", new UTF8Encoding(false));
            File.Move(temp, configPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    private static string RequiredString(JsonObject obj, string key) =>
        OptionalString(obj, key) ?? throw new InvalidOperationException($"{ConfigEntryName}: expected nonempty '{key}'");

    private static string? OptionalString(JsonObject obj, string key)
    {
        if (!obj.ContainsKey(key)) return null;
        if (obj[key] is not JsonValue value || !value.TryGetValue<string>(out var text))
        {
            throw new InvalidOperationException($"{ConfigEntryName}: expected '{key}' to be a string");
        }
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new InvalidOperationException($"{ConfigEntryName}: expected nonempty '{key}'");
        }
        return text.Trim();
    }

    private static string OptionalFreeString(JsonObject obj, string key)
    {
        if (!obj.ContainsKey(key)) return string.Empty;
        if (obj[key] is not JsonValue value || !value.TryGetValue<string>(out var text))
        {
            throw new InvalidOperationException($"{ConfigEntryName}: expected '{key}' to be a string");
        }
        return text;
    }
}
