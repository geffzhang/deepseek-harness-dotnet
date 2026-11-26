namespace Dsh.Tools.Fs.Tests;

using Dsh.Tools;

using Dsh.Cordis;
using Dsh.Fs;
using Dsh.Fs.Local;
using Dsh.Infra;
using Dsh.Sandbox;
using Dsh.Session;
using Dsh.TestSupport.Fixtures;

using Mode = Dsh.Session.SandboxMode;

/// <summary>
/// `write`／`edit` 共用的沙箱升级面（上游 <c>tool-fs/src/sandbox.ts</c>）。
/// </summary>
/// <remarks>
/// <b>升级分支没有正向判据（`C394`）</b>：它要 <c>IEscalationApprover</c> 的服务实例，而那个
/// 服务在本仓还没有提供者。这里钉的是**其余三件**：宣告面由后端能力决定、策略按主体解析、
/// 以及拒绝标记的映射。
/// </remarks>
public sealed class FsSandboxControllerTests
{
    private sealed class FakePolicySeam(SandboxExecutionPolicy policy) : ISandboxPolicySeam
    {
        public SandboxExecutionPolicy Resolve(object? agent) => policy;
    }

    private static ToolExecution Exec(object? agent = null) => new(
        new Dsh.Ai.ToolCallId("call-1"), new Dsh.Ai.ToolCallId("call-1"), "write", null,
        new AbortController().Signal, agent);

    private static async Task<Context> MountLocalAsync(FileSystemFixture fixture)
    {
        var ctx = new Context();
        await ctx.Plugin(
            LocalFileSystem.Plugin,
            new LocalFileSystemConfig(fixture.Root)).AwaitAsync();
        return ctx;
    }

    [Fact]
    public async Task T2328ABareBackendAdvertisesNoEscalationAndResolvesNoPolicy()
    {
        using var fixture = FileSystemFixture.Create("tool-fs");
        var ctx = await MountLocalAsync(fixture);

        var controller = new FsSandboxController(ctx);

        // ⚠️ 空集就是"不宣告"：工具的参数表里不会出现那两个字段，校验器在 execute 之前就拒掉。
        Assert.Empty(controller.EscalationModes);
        Assert.Null(controller.ResolvePolicy("write", sandboxPermissions: null, justification: null, Exec()));

        // 请求了升级但这次组合里没有可升级的后端 ⇒ 响亮失败（不是静默忽略）。
        _ = Assert.Throws<InvalidOperationException>(
            () => controller.ResolvePolicy("write", "danger-full-access", "need it", Exec()));
    }

    [Fact]
    public async Task T2329AConfiningBackendAdvertisesTheThreeTargetsAndStampsTheStandingPolicy()
    {
        using var fixture = FileSystemFixture.Create("tool-fs");
        var ctx = new Context();
        var policy = new SandboxExecutionPolicy(Mode.WorkspaceWrite, fixture.Root);

        // 一个"声称围栏"的后端（它的构造会把自身提供成 fs）＋ 一个策略接缝。
        _ = new ConfiningBackend(ctx, fixture.Root);
        _ = ctx.Provide("sandboxPolicy", new FakePolicySeam(policy));

        var controller = new FsSandboxController(ctx);

        Assert.Equal(EscalationRules.Targets, controller.EscalationModes);
        Assert.Equal(policy, controller.ResolvePolicy("write", null, null, Exec()));
    }

    [Fact]
    public async Task T2330AConfiningBackendWithoutAPolicyServiceFailsLoudly()
    {
        using var fixture = FileSystemFixture.Create("tool-fs");
        var ctx = new Context();
        // 围栏的后端、但没有策略接缝——控制器自己那道检查必须拦下（"围栏着却算不出模式"）。
        _ = new ConfiningBackend(ctx, fixture.Root);

        var error = Assert.Throws<InvalidOperationException>(() => new FsSandboxController(ctx));
        Assert.Contains("sandboxPolicy is missing", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void T2331ADenialIsRewrittenToTheSharedMarkerKeepingItsCode()
    {
        var controller = new FsSandboxController(new Context());
        var denial = new FsError("cannot write: denied", FsErrorCodes.SandboxDenied);
        var policy = new SandboxExecutionPolicy(Mode.WorkspaceWrite, "/ws");

        var mapped = Assert.IsType<FsError>(controller.MapError(denial, policy));

        // ⚠️ 码保留（重试与观察者按它分支）、文案换成与 bash 逐字相同的标记 + 升级提示。
        Assert.Equal("FS_SANDBOX_DENIED", mapped.Code);
        Assert.Contains(EscalationRules.DenialMarker(Mode.WorkspaceWrite), mapped.Message, StringComparison.Ordinal);
        Assert.Contains(EscalationRules.HintMarker("operation"), mapped.Message, StringComparison.Ordinal);
        Assert.Same(denial, mapped.InnerException);
    }

    [Fact]
    public void T2332AnyOtherErrorPassesThroughAsTheSameObject()
    {
        var controller = new FsSandboxController(new Context());
        var missing = new FsError("cannot write: not found", FsErrorCodes.NotFound);

        Assert.Same(missing, controller.MapError(missing, policy: null));
    }

    /// <summary>一个"声称围栏"的后端替身（沙箱模式非空，但没有策略服务）。</summary>
    private sealed class ConfiningBackend(Context ctx, string root) : LocalFileSystem(ctx, new LocalFileSystemConfig(root))
    {
        public override Mode? SandboxMode => Mode.ReadOnly;
    }
}
