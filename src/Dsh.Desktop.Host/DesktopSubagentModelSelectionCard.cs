namespace Dsh.Desktop.Host;

using System.Text.Json.Nodes;

/// <summary>一条精确的 provider/model 授权路由（对齐上游 <c>AllowedSubagentModel</c>）。</summary>
public sealed record AllowedSubagentModel(string Provider, string Model)
{
    public string Key => DesktopSubagentModelSelectionCard.KeyOf(Provider, Model);
}

/// <summary>模型目录中的一个条目。</summary>
public sealed record ModelCatalogEntry(string Id, string Name);

/// <summary>按 provider 分组的模型目录。</summary>
public sealed record ModelProviderGroup(string Id, string Name, IReadOnlyList<ModelCatalogEntry> Models);

/// <summary>目录与已存路由合并后的候选行（对齐上游 <c>SubagentModelCandidate</c>）。</summary>
public sealed record SubagentModelCandidate(
    string Provider,
    string Model,
    string ProviderName,
    string ModelName,
    bool Available,
    bool Selected)
{
    public string Key => DesktopSubagentModelSelectionCard.KeyOf(Provider, Model);
}

/// <summary>Host 拥有的子代理模型选择设置。</summary>
public sealed record SubagentModelSelectionSettings(
    bool Enabled,
    IReadOnlyList<AllowedSubagentModel> AllowedModels)
{
    public static SubagentModelSelectionSettings Defaults => new(false, []);
}

/// <summary>模型选择卡片快照（对齐上游 <c>SubagentModelSelectionCardState</c>）。</summary>
public sealed record SubagentModelSelectionCardState(
    SettingsFormShell Shell,
    bool Enabled,
    IReadOnlyList<SubagentModelCandidate> Candidates,
    string CatalogStatus,
    bool CatalogPartial,
    bool Conflicted);

/// <summary>
/// 分段编辑子代理模型白名单的卡片控制器（对齐上游 `SubagentModelSelectionCardController`）。
/// </summary>
/// <remarks>
/// <b>活目录与存储路由合并：</b> 目录中已消失的已存路由仍以 <c>Available=false</c> 留在候选行里，
/// 让用户能取消勾选移除它；开启但零条授权路由视为非法草稿，阻止保存。
/// 写入落在 <c>desktop-subagent</c> 条目的 <c>modelSelection</c> 字段，与
/// <see cref="DesktopSubagent"/> 的委派路由读取同一真相；外部改写配置时按基线哈希标记 <c>Conflicted</c>。
/// </remarks>
public sealed class DesktopSubagentModelSelectionCard
{
    private readonly string _configPath;
    private readonly object _gate = new();
    private bool? _draftEnabled;
    private Dictionary<string, AllowedSubagentModel>? _draftRoutes;
    private string? _baselineHash;
    private IReadOnlyList<ModelProviderGroup> _catalogGroups = [];
    private string _catalogStatus = "idle";
    private bool _catalogPartial;
    private bool _conflicted;
    private bool _saving;
    private bool _failed;

    public DesktopSubagentModelSelectionCard(string configPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(configPath);
        _configPath = configPath;
        Accepted = Read(configPath);
        RefreshCatalog();
    }

    /// <summary>当前已接受的模型选择设置。</summary>
    public SubagentModelSelectionSettings Accepted { get; private set; }

    /// <summary>provider\0model 形式的不透明键，仅用于查找，绝不解析。</summary>
    public static string KeyOf(string provider, string model) => provider + "\0" + model;

    /// <summary>把活目录与已存路由合并为候选行；已消失的已存路由仍保留以便移除。</summary>
    public static IReadOnlyList<SubagentModelCandidate> Candidates(
        IReadOnlyList<ModelProviderGroup> groups,
        IReadOnlyList<AllowedSubagentModel> stored,
        IReadOnlySet<string> selected)
    {
        var storedByKey = new Dictionary<string, AllowedSubagentModel>(StringComparer.Ordinal);
        foreach (var route in stored) storedByKey[route.Key] = route;
        var candidates = new List<SubagentModelCandidate>();
        foreach (var group in groups)
        {
            foreach (var model in group.Models)
            {
                var route = new AllowedSubagentModel(group.Id, model.Id);
                storedByKey.Remove(route.Key);
                candidates.Add(new SubagentModelCandidate(
                    route.Provider, route.Model, group.Name, model.Name,
                    Available: true, Selected: selected.Contains(route.Key)));
            }
        }
        foreach (var route in storedByKey.Values)
        {
            candidates.Add(new SubagentModelCandidate(
                route.Provider, route.Model, route.Provider, route.Model,
                Available: false, Selected: selected.Contains(route.Key)));
        }
        return candidates;
    }

    /// <summary>从 <c>desktop-subagent</c> 条目的 <c>modelSelection</c> 读取设置。</summary>
    public static SubagentModelSelectionSettings Read(string configPath)
    {
        var config = DesktopConfigEntries.ConfigOf(DesktopConfigEntries.ReadRoot(configPath), DesktopSubagent.Name);
        if (config is null || !config.ContainsKey("modelSelection")) return SubagentModelSelectionSettings.Defaults;
        if (config["modelSelection"] is not JsonObject section)
            throw new InvalidOperationException("desktop-subagent: expected modelSelection to be an object");
        var enabled = false;
        if (section.ContainsKey("enabled") &&
            (section["enabled"] is not JsonValue flag || !flag.TryGetValue(out enabled)))
            throw new InvalidOperationException("desktop-subagent: expected modelSelection.enabled to be a boolean");
        if (!enabled) return SubagentModelSelectionSettings.Defaults;
        if (section["allowedModels"] is not JsonArray { Count: > 0 } entries)
            throw new InvalidOperationException("desktop-subagent: enabled model selection requires allowedModels");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var routes = new List<AllowedSubagentModel>(entries.Count);
        foreach (var entry in entries)
        {
            if (entry is not JsonObject fields)
                throw new InvalidOperationException("desktop-subagent: expected an allowedModels route object");
            var route = new AllowedSubagentModel(Required(fields, "provider"), Required(fields, "model"));
            if (!seen.Add(route.Key))
                throw new InvalidOperationException("desktop-subagent: duplicate allowed model");
            routes.Add(route);
        }
        return new SubagentModelSelectionSettings(true, routes);
    }

    /// <summary>原子写入 <c>desktop-subagent</c> 条目的 <c>modelSelection</c>，保留 <c>provider</c> 等其它字段。</summary>
    public static void Write(string configPath, SubagentModelSelectionSettings value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Enabled && value.AllowedModels.Count == 0)
            throw new InvalidOperationException("desktop-subagent: enabled model selection requires allowedModels");
        var root = DesktopConfigEntries.ReadRoot(configPath);
        JsonObject? entry = null;
        foreach (var node in root)
        {
            if (string.Equals(DesktopConfigEntries.NameOf(node), DesktopSubagent.Name, StringComparison.Ordinal))
                entry = node as JsonObject
                    ?? throw new InvalidOperationException("desktop-subagent: expected entry to be an object");
        }
        entry ??= new JsonObject
        {
            ["id"] = "delegation",
            ["name"] = DesktopSubagent.Name,
            ["config"] = new JsonObject { ["provider"] = "spawn" },
        };
        if (entry["config"] is not JsonObject config)
            throw new InvalidOperationException("desktop-subagent: expected config to be an object");
        var models = new JsonArray();
        foreach (var route in value.AllowedModels)
        {
            JsonNode row = new JsonObject { ["provider"] = route.Provider, ["model"] = route.Model };
            models.Add(row);
        }
        config["modelSelection"] = new JsonObject
        {
            ["enabled"] = value.Enabled,
            ["allowedModels"] = models,
        };
        DesktopConfigEntries.WriteEntry(configPath, DesktopSubagent.Name, entry);
    }

    /// <summary>由已配置的外部 provider 派生模型目录（无显式 model 时该 provider 不提供候选）。</summary>
    public IReadOnlyList<ModelProviderGroup> Catalog()
    {
        var groups = new List<ModelProviderGroup>();
        foreach (var provider in DesktopSubagentProviderSettings.Read(_configPath))
        {
            var model = provider switch
            {
                ConfiguredSdkProvider sdk => sdk.Config.Model,
                ConfiguredCodexProvider codex => codex.Config.Model,
                ConfiguredClaudeCodeProvider claude => claude.Config.Model,
                _ => null,
            };
            var models = model is null
                ? []
                : new[] { new ModelCatalogEntry(model, model) };
            groups.Add(new ModelProviderGroup(provider.ProviderName, provider.ProviderName, models));
        }
        return groups;
    }

    /// <summary>重新加载活目录；外部配置变更且草稿仍与已接受值不同时标记冲突。</summary>
    public void RefreshCatalog()
    {
        lock (_gate)
        {
            try
            {
                _catalogGroups = Catalog();
                _catalogPartial = false;
                _catalogStatus = "ready";
            }
            catch (Exception)
            {
                _catalogGroups = [];
                _catalogPartial = false;
                _catalogStatus = "error";
            }
            CheckConflictLocked();
        }
    }

    /// <summary>重试目录加载。</summary>
    public void RetryCatalog() => RefreshCatalog();

    /// <summary>切换启用开关；启用时目录保持就绪。</summary>
    public void ToggleEnabled()
    {
        lock (_gate)
        {
            RememberBaselineLocked();
            _draftEnabled = !( _draftEnabled ?? Accepted.Enabled);
            _failed = false;
            if (_catalogStatus == "idle") RefreshCatalog();
        }
    }

    /// <summary>按不透明键勾选／取消一条候选路由（含已消失的已存路由）。</summary>
    public void ToggleModel(string key)
    {
        lock (_gate)
        {
            if (!(_draftEnabled ?? Accepted.Enabled) || _saving) return;
            var candidate = CandidatesLocked().FirstOrDefault(item => item.Key == key);
            if (candidate is null) return;
            RememberBaselineLocked();
            var routes = BeginDraftLocked();
            if (!routes.Remove(key))
                routes[key] = new AllowedSubagentModel(candidate.Provider, candidate.Model);
            _failed = false;
        }
    }

    /// <summary>保存启用开关与精确路由；冲突、非法或基线变化时拒绝。</summary>
    public void Save()
    {
        lock (_gate)
        {
            var desiredEnabled = _draftEnabled ?? Accepted.Enabled;
            var desired = DesiredRoutesLocked();
            if (_saving || ConflictLocked()) return;
            if (Accepted.Enabled == desiredEnabled && SameRoutes(Accepted.AllowedModels, desired)) return;
            if (desiredEnabled && desired.Count == 0) return;
            try
            {
                _saving = true;
                Write(_configPath, new SubagentModelSelectionSettings(desiredEnabled, desired));
                Accepted = Read(_configPath);
                ClearDraftLocked();
                _failed = false;
            }
            catch (Exception)
            {
                _failed = true;
            }
            finally
            {
                _saving = false;
            }
        }
    }

    /// <summary>放弃草稿（保存进行中时不放弃）。</summary>
    public void Discard()
    {
        lock (_gate)
        {
            if (_saving) return;
            ClearDraftLocked();
        }
    }

    /// <summary>当前卡片快照。</summary>
    public SubagentModelSelectionCardState State()
    {
        lock (_gate)
        {
            CheckConflictLocked();
            var desiredEnabled = _draftEnabled ?? Accepted.Enabled;
            var desired = DesiredRoutesLocked();
            var dirty = Accepted.Enabled != desiredEnabled || !SameRoutes(Accepted.AllowedModels, desired);
            return new SubagentModelSelectionCardState(
                new SettingsFormShell(
                    Available: true,
                    Writable: true,
                    Dirty: dirty,
                    Invalid: desiredEnabled && desired.Count == 0,
                    Saving: _saving,
                    Failed: _failed),
                desiredEnabled,
                CandidatesLocked(),
                _catalogStatus,
                _catalogPartial,
                _conflicted);
        }
    }

    private Dictionary<string, AllowedSubagentModel> BeginDraftLocked()
    {
        if (_draftRoutes is not null) return _draftRoutes;
        _draftEnabled ??= Accepted.Enabled;
        _draftRoutes = new Dictionary<string, AllowedSubagentModel>(StringComparer.Ordinal);
        foreach (var route in Accepted.AllowedModels) _draftRoutes[route.Key] = route;
        return _draftRoutes;
    }

    private void ClearDraftLocked()
    {
        _draftEnabled = null;
        _draftRoutes = null;
        _baselineHash = null;
        _failed = false;
        _conflicted = false;
    }

    private void RememberBaselineLocked() =>
        _baselineHash ??= File.Exists(_configPath)
            ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(_configPath)))
            : string.Empty;

    private bool ConflictLocked()
    {
        if (_baselineHash is null) return false;
        var current = File.Exists(_configPath)
            ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(_configPath)))
            : string.Empty;
        return current != _baselineHash;
    }

    private void CheckConflictLocked()
    {
        if (_draftEnabled is null && _draftRoutes is null || _conflicted || !ConflictLocked()) return;
        var desiredEnabled = _draftEnabled ?? Accepted.Enabled;
        if (Accepted.Enabled == desiredEnabled && SameRoutes(Accepted.AllowedModels, DesiredRoutesLocked()))
            ClearDraftLocked();
        else
            _conflicted = true;
    }

    private IReadOnlyList<AllowedSubagentModel> DesiredRoutesLocked() =>
        _draftRoutes is null ? Accepted.AllowedModels : _draftRoutes.Values.ToArray();

    private IReadOnlyList<SubagentModelCandidate> CandidatesLocked()
    {
        var retained = new Dictionary<string, AllowedSubagentModel>(StringComparer.Ordinal);
        foreach (var route in Accepted.AllowedModels) retained[route.Key] = route;
        foreach (var (key, route) in _draftRoutes ?? []) retained[key] = route;
        var selected = new HashSet<string>((_draftRoutes is null
            ? Accepted.AllowedModels.Select(item => item.Key)
            : _draftRoutes.Keys), StringComparer.Ordinal);
        return Candidates(_catalogGroups, retained.Values.ToArray(), selected);
    }

    private static bool SameRoutes(IReadOnlyList<AllowedSubagentModel> left, IReadOnlyList<AllowedSubagentModel> right)
    {
        if (left.Count != right.Count) return false;
        var keys = new HashSet<string>(right.Select(item => item.Key), StringComparer.Ordinal);
        return left.All(item => keys.Contains(item.Key));
    }

    private static string Required(JsonObject obj, string key) =>
        obj[key] is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text)
            ? text
            : throw new InvalidOperationException($"desktop-subagent: expected nonempty '{key}'");
}
