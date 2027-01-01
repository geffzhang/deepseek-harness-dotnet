namespace Dsh.PermissionPresets;

using Dsh.AgentLoop;
using Dsh.Commands;
using Dsh.Cordis;
using Dsh.Session;

/// <summary>
/// <c>/permission</c> 命令的注册（上游 <c>PermissionPresetService</c> 构造函数里
/// <c>ctx.inject(['commands'], …)</c> 那一段，<c>packages/interaction/permission-presets/src/index.ts</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>裸调用报告当前预设与可选表，带参数切换；未知名字报错且不碰日志。</b>
/// 这三条文案是上游逐字（成功 <c>current preset {name} (available: {names})</c>／<c>preset {name}</c>，
/// 错误 <c>unknown preset "{name}" (available: {names})</c>）——错误文本刻意不自报家门
/// （不写 <c>unknown permission preset</c>），调用界面那一行自己的标题已经说过这是权限命令。
/// </para>
/// <para>
/// <b>切换走 <see cref="PermissionPresetService.Set(Session, string, IAgent)"/>。</b>
/// 上游把审批旋钮的 setter 交给活代理的 <c>approval.setPolicy(agent, policy)</c>：策略真的变了才
/// 追加事件并排一条「<c>(changed by the user)</c>」的注入通知。本仓同样只在切换路径解析活代理。
/// </para>
/// <para>
/// <b>与上游的装载形态差（同 <c>/goal</c>、<c>/compact</c>）。</b> 上游在构造函数里
/// <c>ctx.inject(['commands'], …)</c> 把命令挂到服务上；本仓 <see cref="CommandRegistry"/> 不是
/// ctx 服务（由宿主自己 new 出来再传进来），于是这里是一个静态注册函数，由宿主显式调用。
/// <c>definitionId</c>（<c>@deepseek-ai/dsh-permission-presets</c>）与 <c>input: { hint }</c> 在
/// 本仓 <see cref="CommandDefinition"/> 上没有对应格；<see cref="InputHint"/> 只是给人看的常量。
/// </para>
/// </remarks>
public static class PermissionPresetCommand
{
    /// <summary>命令名（不含前导斜杠）。</summary>
    public const string Name = "permission";

    /// <summary>发现 UI 里的一句话说明。</summary>
    public const string Description = "Switch the permission preset (sandbox mode + approval policy)";

    /// <summary>参数提示（上游 <c>input.hint</c>）。</summary>
    public const string InputHint = "<preset>";

    /// <summary>把 <c>/permission</c> 注册进命令注册表。</summary>
    /// <param name="registry">命令注册表。</param>
    /// <param name="context">决定落在哪层、清理挂在谁身上的上下文。</param>
    /// <param name="presets">权限预设服务。</param>
    /// <param name="agents">活代理注册表（命令调用带的是会话，切换时要解析回活代理）。</param>
    /// <returns>撤销注册的句柄。</returns>
    /// <exception cref="ArgumentNullException">任一参数为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <b><c>RecordInput</c> 保持默认的 <see langword="true"/></b>：<c>command/run</c> 的
    /// <c>args</c> 留着原文（例如 <c>" danger-full-access"</c>），与上游一致。
    /// </remarks>
    public static IEffectHandle Register(
        CommandRegistry registry,
        Context context,
        PermissionPresetService presets,
        AgentRegistry agents)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(presets);
        ArgumentNullException.ThrowIfNull(agents);

        return registry.Register(context, new CommandDefinition(
            Name,
            Description,
            invocation =>
            {
                var input = invocation.RawInput.Trim();
                var available = string.Join(", ", presets.Names);

                if (input.Length == 0)
                {
                    return Task.FromResult(new CommandResult(
                        true,
                        $"current preset {presets.Current(invocation.Session)} (available: {available})"));
                }

                // ⚠️ 未知名字在这里拒绝，**不进** Set：否则 Resolve 先抛，
                //    注册表会把异常原样抛出（并写一条 kind: error 的 command/done），
                //    而上游的这条拒绝是正常的结果（不写 permission/preset 等任何日志事件）。
                if (!presets.Names.Contains(input, StringComparer.Ordinal))
                {
                    return Task.FromResult(new CommandResult(
                        false,
                        $"unknown preset \"{input}\" (available: {available})"));
                }

                var agent = agents.Get(invocation.Session.Id)
                    ?? throw new InvalidOperationException(
                        $"no live agent for session \"{invocation.Session.Id.Value}\"; "
                        + "the /permission command must be invoked for a live agent's session");

                presets.Set(invocation.Session, input, agent);
                return Task.FromResult(new CommandResult(true, $"preset {input}"));
            },
            RecordInput: true));
    }
}
