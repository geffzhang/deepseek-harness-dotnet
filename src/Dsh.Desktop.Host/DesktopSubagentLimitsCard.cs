namespace Dsh.Desktop.Host;

using System.Globalization;
using System.Text.Json.Nodes;

/// <summary>共享表单外壳状态（对齐上游 <c>SettingsFormShell</c>）。</summary>
public sealed record SettingsFormShell(
    bool Available,
    bool Writable,
    bool Dirty,
    bool Invalid,
    bool Saving,
    bool Failed);

/// <summary>单个分段表单字段状态（对齐上游 <c>SettingsFieldState</c>）。</summary>
public sealed record SettingsFieldState(string Text, bool Overridden, bool Invalid);

/// <summary>上游 Host <c>subagent</c> 设置段的委派上限。</summary>
public sealed record SubagentLimitsSettings(int MaxDepth, int MaxActiveSubagents)
{
    public const int DefaultMaxDepth = 3;
    public const int DefaultMaxActiveSubagents = 8;
    public const string ConfigEntryName = "desktop-subagent-limits";

    public static SubagentLimitsSettings Defaults =>
        new(DefaultMaxDepth, DefaultMaxActiveSubagents);
}

/// <summary>limits 卡片快照（对齐上游 <c>SubagentLimitsCardState</c>）。</summary>
public sealed record SubagentLimitsCardState(
    SettingsFormShell Shell,
    SettingsFieldState MaxDepth,
    SettingsFieldState MaxActiveSubagents);

/// <summary>
/// 分段编辑委派上限的卡片控制器（对齐上游 `SubagentLimitsCardController`）。
/// </summary>
/// <remarks>
/// <b>两段独立可重置：</b> <c>maxDepth ≥ 0</c>、<c>maxActiveSubagents ≥ 1</c>，
/// 只接受安全整数并拒绝 <c>-0</c>；空草稿表示清除覆盖（回到组合默认），非法草稿阻止保存。
/// 写入采用 <c>desktop-subagent-limits</c> cordis 条目，先校验后原子替换。
/// </remarks>
public sealed class DesktopSubagentLimitsCard
{
    private const string MaxDepthField = "maxDepth";
    private const string MaxActiveField = "maxActiveSubagents";

    private readonly string _configPath;
    private readonly object _gate = new();
    private readonly Dictionary<string, (string Text, bool Clear)> _staged = new(StringComparer.Ordinal);
    private string? _baselineHash;
    private bool _saving;
    private bool _failed;

    public DesktopSubagentLimitsCard(string configPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(configPath);
        _configPath = configPath;
        Accepted = Read(configPath);
    }

    /// <summary>当前已接受的上限值。</summary>
    public SubagentLimitsSettings Accepted { get; private set; }

    /// <summary>读取配置中的上限；缺少条目时给组合默认。</summary>
    public static SubagentLimitsSettings Read(string configPath)
    {
        var config = DesktopConfigEntries.ConfigOf(DesktopConfigEntries.ReadRoot(configPath),
            SubagentLimitsSettings.ConfigEntryName);
        if (config is null) return SubagentLimitsSettings.Defaults;
        var depth = SubagentLimitsSettings.DefaultMaxDepth;
        var active = SubagentLimitsSettings.DefaultMaxActiveSubagents;
        if (config.ContainsKey("maxDepth"))
        {
            if (!TryParseLimit(config["maxDepth"], 0, out depth))
                throw new InvalidOperationException("desktop-subagent-limits: expected maxDepth to be a non-negative safe integer");
        }
        if (config.ContainsKey("maxActiveSubagents"))
        {
            if (!TryParseLimit(config["maxActiveSubagents"], 1, out active))
                throw new InvalidOperationException("desktop-subagent-limits: expected maxActiveSubagents to be a positive safe integer");
        }
        return new SubagentLimitsSettings(depth, active);
    }

    /// <summary>原子写入上限配置。</summary>
    public static void Write(string configPath, SubagentLimitsSettings value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.MaxDepth < 0 || value.MaxActiveSubagents < 1)
        {
            throw new InvalidOperationException("desktop-subagent-limits: invalid limits");
        }
        DesktopConfigEntries.WriteEntry(configPath, SubagentLimitsSettings.ConfigEntryName,
            new JsonObject
            {
                ["id"] = "subagent-limits",
                ["name"] = SubagentLimitsSettings.ConfigEntryName,
                ["config"] = new JsonObject
                {
                    ["maxDepth"] = value.MaxDepth,
                    ["maxActiveSubagents"] = value.MaxActiveSubagents,
                },
            });
    }

    /// <summary>分段编辑字段草稿。</summary>
    public void Edit(string field, string text)
    {
        if (field != MaxDepthField && field != MaxActiveField)
            throw new InvalidOperationException($"desktop-subagent-limits: unknown field \"{field}\"");
        lock (_gate)
        {
            RememberBaseline();
            _staged[field] = (text ?? string.Empty, false);
            _failed = false;
        }
    }

    /// <summary>把字段草稿重置为组合默认值（保存时清除覆盖）。</summary>
    public void ResetField(string field)
    {
        var text = field switch
        {
            MaxDepthField => SubagentLimitsSettings.DefaultMaxDepth.ToString(CultureInfo.InvariantCulture),
            MaxActiveField => SubagentLimitsSettings.DefaultMaxActiveSubagents.ToString(CultureInfo.InvariantCulture),
            _ => throw new InvalidOperationException($"desktop-subagent-limits: unknown field \"{field}\""),
        };
        lock (_gate)
        {
            RememberBaseline();
            _staged[field] = (text, true);
            _failed = false;
        }
    }

    /// <summary>保存全部合法草稿；非法草稿或基线已被外部改写时拒绝保存。</summary>
    public void Save()
    {
        lock (_gate)
        {
            var plan = Planned();
            if (plan is null || plan.Count == 0 || _saving || Conflict()) return;
            try
            {
                _saving = true;
                var depth = plan.TryGetValue(MaxDepthField, out var d) ? d : Accepted.MaxDepth;
                var active = plan.TryGetValue(MaxActiveField, out var a) ? a : Accepted.MaxActiveSubagents;
                Write(_configPath, new SubagentLimitsSettings(depth, active));
                Accepted = Read(_configPath);
                _staged.Clear();
                _baselineHash = null;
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

    /// <summary>放弃全部草稿（保存进行中时不放弃）。</summary>
    public void Discard()
    {
        lock (_gate)
        {
            if (_saving) return;
            _staged.Clear();
            _baselineHash = null;
            _failed = false;
        }
    }

    /// <summary>当前卡片快照。</summary>
    public SubagentLimitsCardState State()
    {
        lock (_gate)
        {
            var plan = Planned();
            var depth = Field(MaxDepthField, plan);
            var active = Field(MaxActiveField, plan);
            return new SubagentLimitsCardState(
                new SettingsFormShell(
                    Available: true,
                    Writable: true,
                    Dirty: plan is { Count: > 0 },
                    Invalid: depth.Invalid || active.Invalid,
                    Saving: _saving,
                    Failed: _failed),
                depth,
                active);
        }
    }

    private SettingsFieldState Field(string field, Dictionary<string, int>? plan)
    {
        var accepted = field == MaxDepthField ? Accepted.MaxDepth : Accepted.MaxActiveSubagents;
        var minimum = field == MaxDepthField ? 0 : 1;
        if (!_staged.TryGetValue(field, out var staged))
            return new SettingsFieldState(accepted.ToString(CultureInfo.InvariantCulture), false, false);
        if (staged.Clear || staged.Text.Trim().Length == 0)
            return new SettingsFieldState(staged.Text, false, false);
        var valid = TryParseDraft(staged.Text, minimum, out _);
        return new SettingsFieldState(staged.Text, valid, !valid);
    }

    private Dictionary<string, int>? Planned()
    {
        var plan = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (field, staged) in _staged)
        {
            // 显式重置字段代表清除覆盖，保存时写回组合默认值；空草稿则不覆盖任何字段。
            if (staged.Clear)
            {
                plan[field] = field == MaxDepthField
                    ? SubagentLimitsSettings.DefaultMaxDepth
                    : SubagentLimitsSettings.DefaultMaxActiveSubagents;
                continue;
            }
            if (staged.Text.Trim().Length == 0) continue;
            var minimum = field == MaxDepthField ? 0 : 1;
            if (!TryParseDraft(staged.Text, minimum, out var value)) return null;
            plan[field] = value;
        }
        return plan;
    }

    private void RememberBaseline()
    {
        _baselineHash ??= File.Exists(_configPath)
            ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(_configPath)))
            : string.Empty;
    }

    private bool Conflict()
    {
        if (_baselineHash is null) return false;
        var current = File.Exists(_configPath)
            ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(_configPath)))
            : string.Empty;
        return current != _baselineHash;
    }

    private static bool TryParseDraft(string text, int minimum, out int value) =>
        TryParseValue(text.Trim(), minimum, out value);

    private static bool TryParseLimit(JsonNode? node, int minimum, out int value)
    {
        value = 0;
        return node is JsonValue json && json.TryGetValue<int>(out var number)
            && TryParseValue(number.ToString(CultureInfo.InvariantCulture), minimum, out value);
    }

    private static bool TryParseValue(string text, int minimum, out int value)
    {
        value = 0;
        // JS Number.isSafeInteger 拒绝 -0、小数、超安全整数与 NaN/Infinity；
        // C# 侧进一步限定到 int 范围内，与上游 maxDepth/maxActiveSubagents 的运行时上限一致。
        if (text.Length == 0 || text == "-0" || text == "+0")
            return false;
        if (!int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value))
            return false;
        return value >= minimum && value <= int.MaxValue;
    }
}
