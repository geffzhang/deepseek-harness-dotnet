namespace Dsh.PermissionPresets;

using System.Text.Json.Nodes;

using Dsh.Infra;
using Dsh.Schema;
using Dsh.Session;
using Dsh.Session.Projection;

/// <summary>
/// <c>permissions</c> 会话投影单元（上游 <c>ctx.sessionProjections.register({ key: 'permissions', … })</c>）：
/// 把三个整值旋钮事件（<c>permission/preset</c>、<c>sandbox/mode</c>、<c>approval/policy</c>）与
/// 种子边界折成"当前选择"，客户端视图只暴露 <see cref="PermissionSelection.CurrentValue"/>。
/// </summary>
/// <remarks>
/// <para>
/// <b>状态是<b>旋钮折叠</b>而不是推导出的预设名。</b> 视图值要按组合默认值与预设表实时推导，
/// 而那是服务的事；单元只回答"这个会话日志里最后写过什么"（上游 <c>KnobState</c> ＋ <c>seeded</c>）。
/// </para>
/// <para>
/// <b>不关心的事件必须返回同一个引用。</b> 这是 <see cref="ProjectionUnit"/> 的契约；
/// 无关事件不重建 JSON 对象。
/// </para>
/// </remarks>
public sealed class PermissionsProjectionUnit : ProjectionUnit
{
    private static readonly IConfigSchema StateSchemaInstance = new StateSchemaValidator();
    private readonly Func<JsonNode?, string> _derive;

    /// <summary>建一个投影单元。</summary>
    /// <param name="derive">从折叠状态（JSON）推导有效当前值。</param>
    public PermissionsProjectionUnit(Func<JsonNode?, string> derive)
    {
        ArgumentNullException.ThrowIfNull(derive);
        _derive = derive;
        Wire = new ProjectionWire(new SelectionSchema(), state => new JsonObject
        {
            ["currentValue"] = derive(state),
        });
    }

    /// <inheritdoc />
    public override string Key => PermissionPresetPayloads.ProjectionKey;

    /// <inheritdoc />
    public override int StateVersion => 2;

    /// <inheritdoc />
    public override IConfigSchema StateSchema => StateSchemaInstance;

    /// <inheritdoc />
    public override ProjectionWire Wire { get; }

    /// <summary>空日志：每个旋钮都在组合默认（<see langword="null"/>），尚未播种。</summary>
    public override JsonNode? Init(SessionHeader header, SessionLogOffset inheritedEventCount) =>
        EmptyState();

    /// <summary>一次事件的状态转移（上游 <c>applyPermissionEvent</c>）。</summary>
    public override JsonNode? Apply(JsonNode? state, SessionEvent sessionEvent)
    {
        ArgumentNullException.ThrowIfNull(sessionEvent);
        PermissionKnobEvent? knob = null;
        if (PermissionPresetPayloads.TryReadPreset(sessionEvent, out var preset))
        {
            knob = new PermissionKnobEvent(PermissionPresetPayloads.PresetEventType, Preset: preset);
        }
        else
        {
            knob = sessionEvent switch
            {
                SandboxModeEvent mode => new PermissionKnobEvent(
                    "sandbox/mode", Mode: SandboxModes.ToWire(mode.Mode)),
                ApprovalPolicyEvent policy => new PermissionKnobEvent(
                    "approval/policy", Policy: ApprovalPolicies.ToWire(policy.Policy)),
                SessionEndSeedEvent => new PermissionKnobEvent("session/end-seed"),
                _ => null,
            };
        }

        if (knob is null)
        {
            return state;
        }

        var next = PermissionPresetRules.Apply(DeriveState(state), knob);
        return new JsonObject
        {
            ["preset"] = next.Preset,
            ["sandbox"] = next.Sandbox,
            ["approval"] = next.Approval,
            ["seeded"] = next.Seeded,
        };
    }

    /// <summary>把折叠状态 JSON 读成旋钮状态（`derive` 与外部 <c>current</c> 共用的同一份读法）。</summary>
    /// <param name="state">折叠状态；<see langword="null"/> 视作空状态。</param>
    /// <returns>旋钮状态。</returns>
    internal static PermissionKnobState DeriveState(JsonNode? state)
    {
        if (state is not JsonObject obj)
        {
            return new PermissionKnobState();
        }

        return new PermissionKnobState(
            Text(obj, "preset"),
            Text(obj, "sandbox"),
            Text(obj, "approval"),
            obj["seeded"] is JsonValue seeded && seeded.TryGetValue<bool>(out var flag) && flag);
    }

    private static string? Text(JsonObject obj, string key) =>
        obj[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static JsonObject EmptyState() => new()
    {
        ["preset"] = null,
        ["sandbox"] = null,
        ["approval"] = null,
        ["seeded"] = false,
    };

    /// <summary>上游 <c>permissionStateSchema</c>：严格对象，三个可空词表值 ＋ 布尔。</summary>
    private sealed class StateSchemaValidator : IConfigSchema
    {
        public ConfigValidationResult Validate(object? value)
        {
            if (value is not JsonObject obj || obj.Count != 4
                || !obj.ContainsKey("preset") || !obj.ContainsKey("sandbox")
                || !obj.ContainsKey("approval") || !obj.ContainsKey("seeded"))
            {
                return ConfigValidationResult.Invalid(new ConfigIssue("permissions state must be the four-key object"));
            }

            if (!IsOptionalString(obj["preset"])
                || !IsOptionalMode(obj["sandbox"])
                || !IsOptionalPolicy(obj["approval"])
                || obj["seeded"] is not JsonValue seeded || !seeded.TryGetValue<bool>(out _))
            {
                return ConfigValidationResult.Invalid(new ConfigIssue("permissions state has an invalid knob value"));
            }

            return ConfigValidationResult.Ok(value);
        }

        private static bool IsOptionalString(JsonNode? node) =>
            node is null || (node is JsonValue value && value.TryGetValue<string>(out _));

        private static bool IsOptionalMode(JsonNode? node) =>
            node is null || (node is JsonValue value && value.TryGetValue<string>(out var wire)
                && SandboxModes.TryParse(wire, out _));

        private static bool IsOptionalPolicy(JsonNode? node) =>
            node is null || (node is JsonValue value && value.TryGetValue<string>(out var wire)
                && ApprovalPolicies.TryParse(wire, out _));
    }

    /// <summary>视图 schema：<c>{ currentValue: string }</c>（<c>min(1)</c>）。</summary>
    private sealed class SelectionSchema : IConfigSchema
    {
        public ConfigValidationResult Validate(object? value)
        {
            if (value is JsonObject obj && obj.Count == 1
                && obj["currentValue"] is JsonValue current && current.TryGetValue<string>(out var text)
                && text.Length > 0)
            {
                return ConfigValidationResult.Ok(value);
            }

            return ConfigValidationResult.Invalid(new ConfigIssue("permissions view requires a non-empty currentValue"));
        }
    }
}
