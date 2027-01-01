namespace Dsh.Desktop.Host.Tests;

using Dsh.AgentLoop;
using Dsh.Approval;
using Dsh.Cordis;
using Dsh.Commands;
using Dsh.PermissionPresets;
using Dsh.Sandbox;
using Dsh.Sandbox.Policy;
using Dsh.Session;
using Dsh.TestSupport.Fixtures;

/// <summary>
/// 桌面宿主的**出货组合**（§1211）：上游 shipped composition 的
/// `approval`（缺省 `ask`）／`sandboxPolicy`（缺省 `workspace-write`）／`permissionPresets`
/// （默认预设表＋`workspace-write` 缺省）三服务与 `commands` 面（`/permission`）。
/// 上游对应 `apps/web/tests/shipped-composition.e2e.ts` 的装配断言（620–622／639 行）。
/// </remarks>
public sealed class DesktopShippedCompositionTests
{
    [Fact]
    public async Task T3319BootsWithTheShippedApprovalSandboxAndPresetDefaults()
    {
        using var fixture = FileSystemFixture.Create("dsh-desktop");
        var boot = await DesktopHost.StartAsync(fixture.Root, fixture.PathOf("config.json"));
        var ctx = boot.Context;

        // 审批：部署默认 `ask`（失败关闭——没人应答时 Unavailable，不沉默放行）。
        var approval = ctx.Get<ApprovalService>(ApprovalService.ServiceName)
            ?? throw new InvalidOperationException("approval is not mounted");
        Assert.Equal(ApprovalPolicy.Ask, approval.DefaultPolicy);

        // 沙箱：缺省 `workspace-write`，工作区根就是宿主工作区。
        var sandbox = ctx.Get<SandboxPolicyService>(SandboxPolicyService.ServiceName)
            ?? throw new InvalidOperationException("sandboxPolicy is not mounted");
        Assert.Equal(SandboxMode.WorkspaceWrite, sandbox.DefaultMode);
        Assert.Equal(fixture.Root, sandbox.WorkspaceRoot);

        // 预设：默认表按声明顺序，缺省预设 `workspace-write`；桌面没挂 Auto 审查集成，
        // 所以 `auto` 不在名单里。
        var presets = ctx.Get<PermissionPresetService>(PermissionPresetService.ServiceName)
            ?? throw new InvalidOperationException("permissionPresets is not mounted");
        Assert.Equal("workspace-write", presets.DefaultPreset);
        Assert.Equal(["workspace-write", "danger-full-access"], presets.Names);
        Assert.Equal(SandboxMode.WorkspaceWrite, presets.Resolve("workspace-write").Sandbox);
        Assert.Equal(ApprovalPolicy.Never, presets.Resolve("danger-full-access").Approval);
    }

    [Fact]
    public async Task T3320BootExposesTheCommandRegistryWithThePermissionCommand()
    {
        using var fixture = FileSystemFixture.Create("dsh-desktop");
        var boot = await DesktopHost.StartAsync(fixture.Root, fixture.PathOf("config.json"));

        var commands = boot.Commands
            ?? throw new InvalidOperationException("the desktop host booted without the command registry");
        var listed = commands.List();
        var permission = Assert.Single(listed, definition => definition.Name == "permission");
        Assert.Equal("Switch the permission preset (sandbox mode + approval policy)", permission.Description);
        // 本仓 CommandDefinition 无 input.hint 格（§1208）：InputHint 只是命令类上给人看的常量。
        Assert.Equal("<preset>", PermissionPresetCommand.InputHint);
        Assert.True(permission.RecordInput);
        // §1208 的 `/goal`／`/compact` 先例不在桌面装配里：桌面出货面只有 /permission 一条。
        Assert.Equal(["permission"], listed.Select(definition => definition.Name).ToArray());
    }

    [Fact]
    public async Task T3321PermissionCommandSwitchesALiveDesktopAgent()
    {
        using var fixture = FileSystemFixture.Create("dsh-desktop");
        var boot = await DesktopHost.StartAsync(fixture.Root, fixture.PathOf("config.json"));
        var ctx = boot.Context;
        var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)
            ?? throw new InvalidOperationException("the agent registry is not mounted");
        var agent = await agents.CreateAsync(ctx, new() { SessionId = new SessionId("shipped-command") });

        var commands = boot.Commands
            ?? throw new InvalidOperationException("the desktop host booted without the command registry");
        var execution = await commands.ExecuteAsync(
            agent.Agent, agent.Agent.Session, "/permission danger-full-access");

        Assert.NotNull(execution);
        Assert.True(execution!.Result.IsSuccess);
        Assert.Equal("preset danger-full-access", execution.Result.Text);

        var presets = ctx.Get<PermissionPresetService>(PermissionPresetService.ServiceName)!;
        Assert.Equal("danger-full-access", presets.Current(agent.Agent.Session));
        // 切换经代理把审批策略落到 never（§1208 的 Set(session, name, agent) 路径）。
        var approval = ctx.Get<ApprovalService>(ApprovalService.ServiceName)!;
        Assert.Equal(ApprovalPolicy.Never, approval.OverrideOf(agent.Agent.Session));
    }
}
