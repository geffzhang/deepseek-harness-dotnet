namespace Dsh.PermissionPresets;

using Dsh.Session;

/// <summary>
/// 一个可用预设（或派生出的 <c>custom</c> 当前值）的客户端呈现
/// （上游 <c>types.ts</c> 的 <c>PresetOption</c>）。
/// </summary>
/// <param name="Value">稳定选项值：已配置预设键、活着的 <c>auto</c>，或派生的 <c>custom</c>。</param>
/// <param name="Name">展示标签。</param>
/// <param name="Description">一句面向用户的说明；未配置时缺席。</param>
public sealed record PresetOption(string Value, string Name, string? Description = null);

/// <summary>
/// 进程级权限目录。它随活贡献变化，且刻意与会话历史分开。
/// </summary>
/// <param name="Options">当前全部可选预设（按贡献顺序）。</param>
/// <param name="DefaultOptions">可作未来会话默认值的已配置预设。</param>
/// <param name="DefaultPreset">Config 字段缺席时的有效默认值。</param>
public sealed record PermissionCatalog(
    IReadOnlyList<PresetOption> Options,
    IReadOnlyList<PresetOption> DefaultOptions,
    string DefaultPreset);

/// <summary>
/// <c>permissions</c> 会话投影的完整负载：只含当前耐久选择。
/// </summary>
/// <param name="CurrentValue">有效当前值：已配置预设键、<c>auto</c>，或 <c>custom</c>。</param>
public sealed record PermissionSelection(string CurrentValue);

/// <summary>新会话起步时钉下的权限设置。</summary>
/// <param name="DefaultPreset">钉进新会话的预设。</param>
public sealed record PermissionSettings(string DefaultPreset);

/// <summary>
/// 一个预设的沙箱／审批组合与可选客户端呈现（上游 <c>PresetSpec</c> ＋ <c>Config</c> 的表项）。
/// </summary>
/// <param name="Sandbox">预设写入的 <c>sandbox/mode</c> 值。</param>
/// <param name="Approval">预设写入的 <c>approval/policy</c> 值。</param>
/// <param name="Name">客户端展示标签；缺席时回退到表键。</param>
/// <param name="Description">一句面向用户的说明；缺席时不呈现。</param>
public sealed record PermissionPresetSpec(
    SandboxMode Sandbox,
    ApprovalPolicy Approval,
    string? Name = null,
    string? Description = null);

/// <summary>
/// 展开一条 <c>permission/preset</c> 事件的载荷，并还原投影单元里折叠出的旋钮状态。
/// </summary>
public static class PermissionPresetPayloads
{
    /// <summary><c>permission/preset</c> 事件类型名。</summary>
    public const string PresetEventType = "permission/preset";

    /// <summary><c>permissions</c> 投影单元的键。</summary>
    public const string ProjectionKey = "permissions";

    /// <summary>
    /// 从 <c>permission/preset</c> 事件载荷里读预设名（上游 <c>event.data.preset</c>）。
    /// </summary>
    /// <param name="sessionEvent">一条已提交事件。</param>
    /// <param name="preset">读到的预设名。</param>
    /// <returns>这条事件是不是带合法载荷的 <c>permission/preset</c>。</returns>
    /// <exception cref="InvalidOperationException">是 <c>permission/preset</c> 但载荷不是 <c>{ preset: string }</c>。</exception>
    public static bool TryReadPreset(SessionEvent sessionEvent, out string? preset)
    {
        ArgumentNullException.ThrowIfNull(sessionEvent);
        preset = null;
        if (sessionEvent is not UnknownSessionEvent { EventType: PresetEventType } selected)
        {
            return false;
        }

        if (Dsh.Ai.JsonNodes.To(selected.Data) is not System.Text.Json.Nodes.JsonObject data
            || data["preset"] is not System.Text.Json.Nodes.JsonValue value
            || !value.TryGetValue<string>(out var name))
        {
            throw new InvalidOperationException(
                $"invalid {PresetEventType} at seq {selected.Seq.Value}: data.preset must be a string");
        }

        preset = name;
        return true;
    }
}
