namespace Dsh.Infra;

/// <summary>权限旋钮的一次事件（只带本规则需要的字段）。</summary>
public sealed record PermissionKnobEvent(
    string Type,
    string? Preset = null,
    string? Mode = null,
    string? Policy = null);

/// <summary>权限旋钮的折叠状态。</summary>
public sealed record PermissionKnobState(
    string? Preset = null,
    string? Sandbox = null,
    string? Approval = null,
    bool Seeded = false);

/// <summary>一个可用预设的旋钮组合。</summary>
public sealed record PermissionPresetSpec(string Sandbox, string Approval);

/// <summary>权限预设的 session 折叠与当前预设推导。</summary>
public static class PermissionPresetRules
{
    /// <summary>没有可用预设匹配时的派生状态，不是错误。</summary>
    public const string Custom = "custom";
    /// <summary>实验性逐次审查预设的固定身份。</summary>
    public const string Auto = "auto";

    /// <summary>Auto 的固定旋钮组合。</summary>
    public static PermissionPresetSpec AutoSpec { get; } = new("danger-full-access", "ask");

    /// <summary>折叠一条事件；无关事件返回同一引用，供注册表做变更门。</summary>
    public static PermissionKnobState Apply(PermissionKnobState state, PermissionKnobEvent @event)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(@event);
        return @event.Type switch
        {
            "permission/preset" => state with { Preset = @event.Preset },
            "sandbox/mode" => state with { Sandbox = @event.Mode },
            "approval/policy" => state with { Approval = @event.Policy },
            "session/end-seed" => state with { Seeded = true },
            _ => state,
        };
    }

    /// <summary>
    /// 按有效旋钮推导当前预设：仍然匹配的上次选择优先，Auto 额外匹配 never，
    /// 否则取第一项匹配，都不匹配则 custom。
    /// </summary>
    /// <param name="state">折叠后的旋钮状态。</param>
    /// <param name="defaultSandbox">没有覆盖时的沙箱默认拼法。</param>
    /// <param name="defaultApproval">没有覆盖时的审批默认拼法。</param>
    /// <param name="presets">预设表（名 → 组合）。</param>
    /// <param name="autoAvailable">Auto 集成是否活着；不活时上一句写的 <c>auto</c> 不解析成任何组合
    /// （上游 <c>specOf('auto')</c> 只在 <c>autoAdmit !== undefined</c> 时给固定组合）。</param>
    public static string Derive(
        PermissionKnobState state,
        string defaultSandbox,
        string defaultApproval,
        IReadOnlyDictionary<string, PermissionPresetSpec> presets,
        bool autoAvailable = true)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(presets);
        var sandbox = state.Sandbox ?? defaultSandbox;
        var approval = state.Approval ?? defaultApproval;
        bool Matches(PermissionPresetSpec spec) => spec.Sandbox == sandbox && spec.Approval == approval;

        if (state.Preset is not null)
        {
            var spec = state.Preset == Auto
                ? (autoAvailable ? AutoSpec : null)
                : presets.TryGetValue(state.Preset, out var configured) ? configured : null;
            if (spec is not null && Matches(spec)) return state.Preset;
            if (state.Preset == Auto && spec?.Sandbox == sandbox && approval == "never") return Auto;
        }

        foreach (var (name, spec) in presets)
        {
            if (Matches(spec)) return name;
        }
        return Custom;
    }
}
