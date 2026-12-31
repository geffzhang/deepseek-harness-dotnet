namespace Dsh.AgentLoop;

using Dsh.Session;
using Dsh.Tools;

/// <summary>
/// 可选的权限预设服务读口（上游 <c>parent.ctx.get('permissionPresets')?.current(parent.session)</c>）。
/// </summary>
/// <remarks>
/// <b>只有 <c>auto</c> 与 <c>danger-full-access</c> 两个身份会被子代理继承。</b>
/// 上游把读口做成可选服务：没有装载权限预设服务的组合不写 <c>permission/preset</c>，
/// 本仓同样不为它引入硬依赖，只定义这个窄口。
/// </remarks>
public interface IPermissionPresetCurrent
{
    /// <summary>读取该会话当前的权限预设 id；无法判定时返回 <see langword="null"/>。</summary>
    string? Current(Session session);
}

/// <summary>
/// 委派边界捕获的权限策略覆盖（上游 <c>child-agent.ts</c> 的 <c>DelegatedPolicyOverrides</c>）。
/// 它在首次创建子会话时、任何 <c>await</c> 之前同步捕获，并作为
/// <c>source: 'delegation'</c> 事件写进子会话自己的日志，排在种子与描述符之后。
/// </summary>
/// <param name="PermissionPreset">父当前的 Auto／Full access 身份；其余身份与缺席不继承。</param>
/// <param name="SandboxMode">父会话日志里显式的沙箱覆盖（不叠部署默认值）。</param>
/// <param name="PinApprovalNever">审批服务在场时把子会话策略钉成 <c>never</c>。</param>
public sealed record SubagentDelegatedPolicyOverrides(
    string? PermissionPreset,
    SandboxMode? SandboxMode,
    bool PinApprovalNever)
{
    /// <summary>可选权限预设服务的注册名（<c>ctx.get('permissionPresets')</c>）。</summary>
    public const string PermissionPresetsServiceName = "permissionPresets";

    /// <summary>父权限身份中唯一允许被继承的两个值（上游 <c>'auto' | 'danger-full-access'</c>）。</summary>
    internal static bool IsInheritablePreset(string? preset) =>
        preset is "auto" or "danger-full-access";

    /// <summary>
    /// 在委派时刻同步捕获父的权限状态（上游 <c>captureDelegatedPolicyOverrides</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>沙箱覆盖只在 <c>sandboxPolicy</c> 服务在场时读取</b>，且只读会话自己的覆盖值、
    /// 不叠部署默认——没有切换过的会话不写 <c>sandbox/mode</c>，于是子会话继续跟随部署默认。
    /// </para>
    /// <para>
    /// <b>审批策略只要 <c>approval</c> 服务在场就钉成 <c>never</c></b>，与父自己的策略无关：
    /// 子代理只能在其被派发时固定的权限范围内行动，需要升级的调用一律自动拒绝。
    /// </para>
    /// </remarks>
    public static SubagentDelegatedPolicyOverrides Capture(IAgent parent)
    {
        ArgumentNullException.ThrowIfNull(parent);
        var scope = parent.Ctx;
        var sandboxMode = scope.Get<object>("sandboxPolicy", strict: false) is null
            ? (SandboxMode?)null
            : LastSandboxMode(parent.Session);
        var pinApprovalNever = scope.Get<IToolApprovalSeam>(ToolRuntime.ApprovalServiceName, strict: false) is not null;
        var current = scope.Get<IPermissionPresetCurrent>(PermissionPresetsServiceName, strict: false)
            ?.Current(parent.Session);
        return new SubagentDelegatedPolicyOverrides(
            IsInheritablePreset(current) ? current : null,
            sandboxMode,
            pinApprovalNever);
    }

    /// <summary>
    /// 把捕获到的覆盖按上游顺序写进未发布的子会话：<c>sandbox/mode</c>（带 <c>source: delegation</c>）、
    /// <c>approval/policy: never</c>（带 <c>source: delegation</c>）、<c>permission/preset</c>。
    /// </summary>
    public void AppendTo(Session childSession)
    {
        ArgumentNullException.ThrowIfNull(childSession);
        if (SandboxMode is { } sandbox)
        {
            childSession.Append(new SandboxModeEvent(sandbox, IsDelegation: true));
        }

        if (PinApprovalNever)
        {
            childSession.Append(new ApprovalPolicyEvent(ApprovalPolicy.Never, IsDelegation: true));
        }

        if (PermissionPreset is { } preset)
        {
            childSession.Append(new UnknownSessionEvent(
                "permission/preset",
                new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["preset"] = preset,
                }));
        }
    }

    private static SandboxMode? LastSandboxMode(Session session)
    {
        for (var seq = session.Seq.Value - 1; seq >= 0; seq -= 1)
        {
            if (session.EventAt(new SessionSeq(seq)) is SandboxModeEvent mode)
            {
                return mode.Mode;
            }
        }

        return null;
    }
}
