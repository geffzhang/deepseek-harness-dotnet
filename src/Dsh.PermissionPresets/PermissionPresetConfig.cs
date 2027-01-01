namespace Dsh.PermissionPresets;

using Dsh.Schema;
using Dsh.Session;

/// <summary>
/// 权限预设服务的配置（上游 <c>PermissionPresetService.Config</c> ＋ <c>Config</c> 接口）。
/// </summary>
/// <param name="Presets">预设表：名 → 旋钮组合。默认 <c>workspace-write</c>（workspace-write＋ask）与
/// <c>danger-full-access</c>（danger-full-access＋never）。</param>
/// <param name="DefaultPreset">新会话默认预设的读取委托（上游 volatile 字段）；
/// 缺席或返回 <see langword="null"/> 时用与组合默认匹配的预设。</param>
/// <remarks>
/// <b><c>custom</c> 与 <c>auto</c> 是保留名</b>：前者是派生状态、后者归 Auto 审查集成；
/// 服务构造时拒绝它们出现在预设表里。
/// </remarks>
public sealed record PermissionPresetConfig(
    IReadOnlyDictionary<string, PermissionPresetSpec> Presets,
    Func<string?>? DefaultPreset = null)
{
    /// <summary>默认预设表（上游 schema 的 <c>default(...)</c>，顺序即声明顺序）。</summary>
    public static IReadOnlyDictionary<string, PermissionPresetSpec> DefaultPresets { get; } =
        new Dictionary<string, PermissionPresetSpec>(StringComparer.Ordinal)
        {
            ["workspace-write"] = new(
                SandboxMode.WorkspaceWrite,
                ApprovalPolicy.Ask,
                "workspace-write",
                "Write inside the workspace and permitted temporary directories; wider retries require approval."),
            ["danger-full-access"] = new(
                SandboxMode.DangerFullAccess,
                ApprovalPolicy.Never,
                "danger-full-access",
                "Full file access without approval prompts."),
        };

    /// <summary>一份"什么都没写"的配置：默认预设表 ＋ 推断默认。</summary>
    public static PermissionPresetConfig Empty { get; } = new(DefaultPresets, null);
}

/// <summary>
/// <see cref="PermissionPresetConfig"/> 的校验与解析（上游 <c>static Config = z.object(...)</c>）。
/// </summary>
/// <remarks>
/// <b>schema 与 <see cref="Parse"/> 各管一件事，不是双闸门。</b> 前者管"能不能加载"
/// （内核在 <c>Fiber.ResolveConfig</c> 里跑它、失败抛 <c>ValidationException</c>），
/// 后者管"加载之后是什么形状"。
/// </remarks>
public sealed class PermissionPresetConfigSchema : IConfigSchema
{
    /// <summary>唯一实例（无状态）。</summary>
    public static readonly PermissionPresetConfigSchema Instance = new();

    /// <inheritdoc />
    public ConfigValidationResult Validate(object? value)
    {
        if (value is null)
        {
            return ConfigValidationResult.Ok(null);
        }

        if (value is not IDictionary<string, object?> raw)
        {
            return ConfigValidationResult.Invalid(new ConfigIssue("expected a config object"));
        }

        var normalized = new Dictionary<string, object?>(StringComparer.Ordinal);

        if (raw.TryGetValue("presets", out var presetsValue) && presetsValue is not null)
        {
            if (presetsValue is not IDictionary<string, object?> presets)
            {
                return ConfigValidationResult.Invalid(new ConfigIssue("presets must be an object", ["presets"]));
            }

            var normalizedPresets = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var (name, specValue) in presets)
            {
                if (specValue is not IDictionary<string, object?> spec)
                {
                    return ConfigValidationResult.Invalid(
                        new ConfigIssue("preset must be an object", ["presets", name]));
                }

                if (!spec.TryGetValue("sandbox", out var sandboxWire)
                    || sandboxWire is not string sandboxText
                    || !SandboxModes.TryParse(sandboxText, out _))
                {
                    return ConfigValidationResult.Invalid(
                        new ConfigIssue("preset sandbox must be one of read-only, workspace-write, danger-full-access",
                            ["presets", name, "sandbox"]));
                }

                if (!spec.TryGetValue("approval", out var approvalWire)
                    || approvalWire is not string approvalText
                    || !ApprovalPolicies.TryParse(approvalText, out _))
                {
                    return ConfigValidationResult.Invalid(
                        new ConfigIssue("preset approval must be one of ask or never",
                            ["presets", name, "approval"]));
                }

                var normalizedSpec = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["sandbox"] = sandboxText,
                    ["approval"] = approvalText,
                };
                if (spec.TryGetValue("name", out var displayName) && displayName is not null)
                {
                    if (displayName is not string)
                    {
                        return ConfigValidationResult.Invalid(
                            new ConfigIssue("preset name must be a string", ["presets", name, "name"]));
                    }

                    normalizedSpec["name"] = displayName;
                }

                if (spec.TryGetValue("description", out var description) && description is not null)
                {
                    if (description is not string)
                    {
                        return ConfigValidationResult.Invalid(
                            new ConfigIssue("preset description must be a string", ["presets", name, "description"]));
                    }

                    normalizedSpec["description"] = description;
                }

                normalizedPresets[name] = normalizedSpec;
            }

            normalized["presets"] = normalizedPresets;
        }

        if (raw.TryGetValue("defaultPreset", out var defaultPreset) && defaultPreset is not null)
        {
            if (defaultPreset is not string defaultPresetText)
            {
                return ConfigValidationResult.Invalid(
                    new ConfigIssue("defaultPreset must be a string", ["defaultPreset"]));
            }

            normalized["defaultPreset"] = defaultPresetText;
        }

        return ConfigValidationResult.Ok(normalized);
    }

    /// <summary>把配置翻成 <see cref="PermissionPresetConfig"/>。</summary>
    /// <param name="raw">原始或已规范化的配置。</param>
    /// <returns>配置记录。</returns>
    /// <exception cref="InvalidOperationException">校验失败。</exception>
    public static PermissionPresetConfig Parse(object? raw)
    {
        var result = Instance.Validate(raw);
        if (result.Issues is { Count: > 0 } issues)
        {
            throw new InvalidOperationException($"invalid config: {issues[0].Message}");
        }

        if (result.Value is not IDictionary<string, object?> data)
        {
            return PermissionPresetConfig.Empty;
        }

        var presets = PermissionPresetConfig.DefaultPresets;
        if (data.TryGetValue("presets", out var presetsValue) && presetsValue is IDictionary<string, object?> configured)
        {
            var built = new Dictionary<string, PermissionPresetSpec>(StringComparer.Ordinal);
            foreach (var (name, specValue) in configured)
            {
                var spec = (IDictionary<string, object?>)specValue!;
                _ = SandboxModes.TryParse((string)spec["sandbox"]!, out var sandbox);
                _ = ApprovalPolicies.TryParse((string)spec["approval"]!, out var approval);
                built[name] = new PermissionPresetSpec(
                    sandbox,
                    approval,
                    spec.TryGetValue("name", out var displayName) ? (string?)displayName : null,
                    spec.TryGetValue("description", out var description) ? (string?)description : null);
            }

            presets = built;
        }

        Func<string?>? defaultPreset = data.TryGetValue("defaultPreset", out var configuredDefault)
            ? () => (string)configuredDefault!
            : null;
        return new PermissionPresetConfig(presets, defaultPreset);
    }
}
