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
        Assert.Null(await controller.ResolvePolicyAsync("write", sandboxPermissions: null, justification: null, Exec()));

        // 请求了升级但这次组合里没有可升级的后端 ⇒ 响亮失败（不是静默忽略）。
        _ = await Assert.ThrowsAsync<InvalidOperationException>(
            () => controller.ResolvePolicyAsync("write", "danger-full-access", "need it", Exec()));
    }


    private sealed class FakeApprover(ApprovalOutcome outcome) : IEscalationApprover
    {
        /// <summary>被问了几次（重复当前模式必须为 0）。</summary>
        public int Calls { get; private set; }

        /// <inheritdoc />
        public Task<ApprovalOutcome> AskAsync(EscalationAsk ask)
        {
            Calls++;
            return Task.FromResult(outcome);
        }
    }

    private static async Task<(Context Ctx, SandboxExecutionPolicy Policy, FakeApprover Approver)>
        MountEscalatableAsync(FileSystemFixture fixture, ApprovalOutcome outcome, SandboxMode mode)
    {
        var ctx = new Context();
        var policy = new SandboxExecutionPolicy(mode, fixture.Root);
        _ = new ConfiningBackend(ctx, fixture.Root);
        _ = ctx.Provide(FsSandboxController.SandboxPolicyServiceName, new FakePolicySeam(policy));
        var approver = new FakeApprover(outcome);
        _ = ctx.Provide(FsSandboxController.ApproverServiceName, approver);
        await Task.CompletedTask;
        return (ctx, policy, approver);
    }

    private sealed class RecordingApproval(ApprovalOutcome outcome) : IToolApprovalSeam
    {
        /// <summary>最后一次提问的五格（逐格判透传）。</summary>
        public object? Agent { get; private set; }
        public string? ToolName { get; private set; }
        public Dsh.Ai.ToolCallId? CallId { get; private set; }
        public string? Reason { get; private set; }
        public AbortSignal? Signal { get; private set; }

        public Task<ApprovalOutcome> RequestToolApprovalAsync(
            object agent,
            string toolName,
            Dsh.Ai.ToolCallId? callId,
            string? reason,
            AbortSignal? signal)
        {
            Agent = agent;
            ToolName = toolName;
            CallId = callId;
            Reason = reason;
            Signal = signal;
            return Task.FromResult(outcome);
        }
    }

    [Fact]
    public async Task T2338TheApprovalBridgePassesEveryFieldThrough()
    {
        var seam = new RecordingApproval(ApprovalOutcome.AllowedOnce);
        var bridge = new ToolApprovalEscalationApprover(seam);
        var id = new Dsh.Ai.ToolCallId("call-7");
        var signal = new AbortController().Signal;

        var outcome = await bridge.AskAsync(new EscalationAsk
        {
            Agent = "agent",
            ToolName = "write",
            CallId = id,
            Reason = "escalate sandbox to danger-full-access: need it",
            DisplayReason = new EscalationDisplayReason { En = "en", Zh = "zh" },
            Signal = signal,
        });

        Assert.Equal(ApprovalOutcome.AllowedOnce, outcome);
        Assert.Equal("agent", seam.Agent);
        Assert.Equal("write", seam.ToolName);
        Assert.Equal(id, seam.CallId);
        Assert.Equal("escalate sandbox to danger-full-access: need it", seam.Reason);
        Assert.Same(signal, seam.Signal);
    }

    [Fact]
    public async Task T2335AnApprovedEscalationOnlyOverridesTheMode()
    {
        using var fixture = FileSystemFixture.Create("tool-fs");
        var (ctx, policy, approver) = await MountEscalatableAsync(
            fixture, ApprovalOutcome.AllowedOnce, Mode.WorkspaceWrite);
        var controller = new FsSandboxController(ctx);

        var resolved = await controller.ResolvePolicyAsync(
            "write", SandboxModes.ToWire(Mode.DangerFullAccess), "need it", Exec("agent"));

        Assert.NotNull(resolved);
        Assert.Equal(Mode.DangerFullAccess, resolved.Mode);
        // 只盖模式：工作区边界与会话身份不能被一次升级顺手改掉。
        Assert.Equal(policy.WorkspaceRoot, resolved.WorkspaceRoot);
        Assert.Equal(policy.SessionId, resolved.SessionId);
        Assert.Equal(1, approver.Calls);
    }

    [Fact]
    public async Task T2336ARejectedEscalationFailsBeforeAnyExecution()
    {
        using var fixture = FileSystemFixture.Create("tool-fs");
        var (ctx, _, _) = await MountEscalatableAsync(
            fixture, ApprovalOutcome.Rejected, Mode.WorkspaceWrite);
        var controller = new FsSandboxController(ctx);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => controller.ResolvePolicyAsync(
            "write", SandboxModes.ToWire(Mode.DangerFullAccess), "need it", Exec("agent")));
        Assert.Contains("rejected", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task T2337RepeatingTheCurrentModeDoesNotAskAnyone()
    {
        using var fixture = FileSystemFixture.Create("tool-fs");
        var (ctx, _, approver) = await MountEscalatableAsync(
            fixture, ApprovalOutcome.Rejected, Mode.WorkspaceWrite);
        var controller = new FsSandboxController(ctx);

        var resolved = await controller.ResolvePolicyAsync(
            "write", SandboxModes.ToWire(Mode.WorkspaceWrite), "stay as is", Exec("agent"));

        Assert.NotNull(resolved);
        Assert.Equal(Mode.WorkspaceWrite, resolved.Mode);
        // **不问人**：问一次"要不要保持现状"只会教模型乱试升级。
        Assert.Equal(0, approver.Calls);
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
        Assert.Equal(policy, await controller.ResolvePolicyAsync("write", null, null, Exec()));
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
