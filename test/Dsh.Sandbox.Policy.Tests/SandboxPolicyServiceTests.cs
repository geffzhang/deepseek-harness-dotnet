namespace Dsh.Sandbox.Policy.Tests;

using Dsh.Cordis;
using Dsh.Session;

/// <summary>
/// 策略服务本体：部署默认值（模式 ＋ 根）、逐会话解析的三级优先级，以及加载期的两条拒绝。
/// 上游 <c>describe('SandboxPolicyService')</c>（10 个 <c>it</c>）。
/// </summary>
public sealed class SandboxPolicyServiceTests
{
    [Fact]
    public async Task DefaultsToReadOnlyUnderTheProcessDirectory()
    {
        var policy = Harness.Policy(await Harness.MountedAsync());

        Assert.Equal(SandboxMode.ReadOnly, policy.DefaultMode);

        // 上游断言 `workspaceRoot === resolve(process.cwd())`。本仓**故意**不归一化（见
        // ResolveWorkspaceRoot 的 remarks），所以两侧都过一遍 GetFullPath 再比——判的是
        // "同一个目录"，而不是"两段归一化后的文本相同"。把断言写成直接相等会在
        // `Environment.CurrentDirectory` 带混合分隔符时红，而那不是这个判据要说的事。
        Assert.Equal(
            Path.GetFullPath(Environment.CurrentDirectory),
            Path.GetFullPath(policy.WorkspaceRoot));
    }

    [Fact]
    public async Task PreservesAnAbsoluteExecutionWorldRootWithoutHostNormalization()
    {
        var policy = Harness.Policy(await Harness.MountedAsync(SandboxMode.WorkspaceWrite, "/ws/../ws/./sub"));

        Assert.Equal(SandboxMode.WorkspaceWrite, policy.DefaultMode);

        // 逐字相等，不是"指向同一个目录"：`..` 与 `.` 必须原样留着，归一化属于执行侧的主机。
        Assert.Equal("/ws/../ws/./sub", policy.WorkspaceRoot);
    }

    [Fact]
    public async Task RejectsARelativeDeploymentWorkspaceRootAtLoad()
    {
        var ctx = new Context();
        await ctx.Plugin(SessionProjectionRegistryPlugin()).AwaitAsync();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => ctx.Plugin(SandboxPolicyService.Plugin, Harness.ConfigOf(null, "relative/workspace")).AwaitAsync());

        Assert.Equal("sandbox-policy: workspace root must be an absolute execution-world path", error.Message);

        // 加载失败之后服务**不能**留在表里：留着的话，一次坏配置会换来一个半装的策略家。
        Assert.Null(ctx.Get<SandboxPolicyService>(SandboxPolicyService.ServiceName, strict: false));
    }

    [Fact]
    public async Task ResolvesTheDeploymentPolicyForAnAgentlessCall()
    {
        var policy = Harness.Policy(await Harness.MountedAsync(SandboxMode.WorkspaceWrite, Harness.Fallback));

        // 无代理调用不带 sessionId 那一格（上游 `toEqual({ mode, workspaceRoot })`）。
        Assert.Equal(new SandboxExecutionPolicy(SandboxMode.WorkspaceWrite, Harness.Fallback), policy.Resolve());
    }

    [Fact]
    public async Task ResolvesEachSessionModeAndCwdTogetherWithoutChangingTheFallback()
    {
        var policy = Harness.Policy(await Harness.MountedAsync(SandboxMode.WorkspaceWrite, Harness.Fallback));
        var first = Harness.NewSession("sess-first", "/projects/first");
        var second = Harness.NewSession("sess-second", "/projects/second");
        SandboxPolicyService.SetSandboxMode(second, SandboxMode.ReadOnly);

        Assert.Equal(
            new SandboxExecutionPolicy(SandboxMode.WorkspaceWrite, "/projects/first", new SessionId("sess-first")),
            policy.Resolve(new SandboxPolicyRequest(first)));

        Assert.Equal(
            new SandboxExecutionPolicy(SandboxMode.ReadOnly, "/projects/second", new SessionId("sess-second")),
            policy.Resolve(new SandboxPolicyRequest(second)));

        // 覆盖值必须能"不叠默认值"地单独问：第一个会话从没被切换过，第二个被切成了非默认值。
        Assert.Null(policy.OverrideOf(first));
        Assert.Equal(SandboxMode.ReadOnly, policy.OverrideOf(second));

        // 两个会话的切换都不能渗进部署后备值。
        Assert.Equal(new SandboxExecutionPolicy(SandboxMode.WorkspaceWrite, Harness.Fallback), policy.Resolve());
    }

    [Fact]
    public async Task PreservesALexicallyUnresolvableSessionCwdForItsEnforcingProvider()
    {
        var policy = Harness.Policy(await Harness.MountedAsync(SandboxMode.WorkspaceWrite, Harness.Fallback));

        // 上游这条在 Windows 上 `it.skipIf`：它要真的 `symlinkSync` 造一个"语义上指向别处"的
        // 目录，才能演示"归一化会把它改写掉"。但被判的那件事（cwd **原样**交给执行侧）不依赖
        // 文件系统——解析器从不触碰磁盘。这里用一个同样"词典上看不出来"的路径，判据因此
        // 在三个平台上都跑（上游那一条在 Windows 上是**跳过**，不是绿）。
        var cwd = "/tmp/dsh-policy/lexical/link/..";

        Assert.Equal(
            new SandboxExecutionPolicy(SandboxMode.WorkspaceWrite, cwd, new SessionId("sess-symlink-parent")),
            policy.Resolve(new SandboxPolicyRequest(Harness.NewSession("sess-symlink-parent", cwd))));
    }

    [Fact]
    public async Task LetsAnApprovedModeOutrankTheSessionModeWhileRetainingItsRoot()
    {
        var policy = Harness.Policy(await Harness.MountedAsync(null, Harness.Fallback));
        var active = Harness.NewSession("sess-approved", "/projects/approved");
        SandboxPolicyService.SetSandboxMode(active, SandboxMode.ReadOnly);

        Assert.Equal(
            new SandboxExecutionPolicy(
                SandboxMode.DangerFullAccess,
                "/projects/approved",
                new SessionId("sess-approved")),
            policy.Resolve(new SandboxPolicyRequest(active, SandboxMode.DangerFullAccess)));

        // 批准覆盖只改模式、不改根：它保留会话 cwd 作为边界。
        Assert.Equal("/projects/approved", policy.Resolve(new SandboxPolicyRequest(active, SandboxMode.DangerFullAccess)).WorkspaceRoot);
    }

    [Fact]
    public async Task UsesTheConfiguredRootWhenASessionHasNoCwd()
    {
        var policy = Harness.Policy(await Harness.MountedAsync(null, Harness.Fallback));

        Assert.Equal(
            Harness.Fallback,
            policy.Resolve(new SandboxPolicyRequest(Harness.NewSession("sess-no-cwd"))).WorkspaceRoot);
    }

    [Fact]
    public async Task RejectsAModeOutsideTheClosedVocabularyAtLoad()
    {
        var ctx = new Context();
        await ctx.Plugin(SessionProjectionRegistryPlugin()).AwaitAsync();

        var error = await Assert.ThrowsAsync<Dsh.Cordis.ValidationException>(
            () => ctx.Plugin(
                SandboxPolicyService.Plugin,
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["mode"] = "yolo" }).AwaitAsync());

        // 内核的文案是 `invalid config:` 后面接换行再逐条列问题（ConfigValidation 的格式），
        // 所以只判前缀不带那个空格——带上就变成判"只有一条问题时长什么样"。
        Assert.StartsWith("invalid config:", error.Message, StringComparison.Ordinal);
        Assert.Null(ctx.Get<SandboxPolicyService>(SandboxPolicyService.ServiceName, strict: false));
    }

    [Fact]
    public async Task DisposesTheServiceAndContextContributionFromAChildFiber()
    {
        var ctx = new Context();
        _ = new Dsh.SystemPrompt.SystemPrompt(ctx, new Dsh.SystemPrompt.SystemPromptConfig());
        await ctx.Plugin(SessionProjectionRegistryPlugin()).AwaitAsync();

        var fiber = await ctx.Plugin(SandboxPolicyService.Plugin, Harness.ConfigOf(null, null)).AwaitAsync();
        var session = Harness.NewSession("sess-hmr");

        Assert.NotNull(ctx.Get<SandboxPolicyService>(SandboxPolicyService.ServiceName, strict: false));
        Assert.Contains("read-only", Harness.PolicyContext(ctx, session), StringComparison.Ordinal);

        await fiber.DisposeAsync();

        // 两件事都要撤：服务本身，以及那条已经贡献出去的运行时上下文。
        Assert.Null(ctx.Get<SandboxPolicyService>(SandboxPolicyService.ServiceName, strict: false));
        Assert.Null(Harness.PolicyContext(ctx, session));
    }

    private static Plugin SessionProjectionRegistryPlugin() => Dsh.Session.Projection.SessionProjectionRegistry.Plugin;
}
