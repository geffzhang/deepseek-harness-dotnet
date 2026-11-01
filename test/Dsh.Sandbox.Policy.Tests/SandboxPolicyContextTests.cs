namespace Dsh.Sandbox.Policy.Tests;

using Dsh.Session;

/// <summary>
/// <c>sandbox:policy</c> 这条运行时上下文的正文：三段逐字契约、跨宿主临时目录的字节稳定、
/// 切换后立刻反映，以及"从日志重建"。
/// 上游 <c>describe('sandbox:policy request context')</c>（3 个 <c>it</c> ＋ 一条 <c>it.each</c> 三模式）。
/// </summary>
public sealed class SandboxPolicyContextTests
{
    [Theory]
    [InlineData(SandboxMode.ReadOnly)]
    [InlineData(SandboxMode.WorkspaceWrite)]
    [InlineData(SandboxMode.DangerFullAccess)]
    public async Task RendersTheExactPolicyWithoutACapabilityInventory(SandboxMode mode)
    {
        var ctx = await Harness.PromptMountedAsync(mode, Harness.Fallback);
        var session = Harness.NewSession($"sess-{mode}", "/projects/../projects/current");

        Assert.Equal(Expected(mode, "/projects/../projects/current"), Harness.PolicyContext(ctx, session));
    }

    [Fact]
    public async Task KeepsTheRenderedPromptByteStableAcrossHostTempDirectoryChanges()
    {
        var ctx = await Harness.PromptMountedAsync(SandboxMode.WorkspaceWrite, null);
        var session = Harness.NewSession("sess-tmpdir-stability", "/projects/current");
        var prompt = Harness.Prompt(ctx);

        var firstTmp = Environment.GetEnvironmentVariable("TMPDIR");
        var firstTemp = Environment.GetEnvironmentVariable("TEMP");
        try
        {
            Environment.SetEnvironmentVariable("TMPDIR", "/tmp/first-host-temp");
            Environment.SetEnvironmentVariable("TEMP", "/tmp/first-host-temp");
            var first = prompt.Assemble(new Dsh.SystemPrompt.AssembleContext { Agent = new Subject(session) });
            var firstPrompt = Dsh.SystemPrompt.PromptRender.RenderPrompt(first);
            var firstContext = Dsh.SystemPrompt.PromptRender.RenderContextSnapshot(first);

            Environment.SetEnvironmentVariable("TMPDIR", "/tmp/second-host-temp");
            Environment.SetEnvironmentVariable("TEMP", "/tmp/second-host-temp");
            var second = prompt.Assemble(new Dsh.SystemPrompt.AssembleContext { Agent = new Subject(session) });

            Assert.Equal(firstPrompt, Dsh.SystemPrompt.PromptRender.RenderPrompt(second));
            Assert.Equal(firstContext, Dsh.SystemPrompt.PromptRender.RenderContextSnapshot(second));

            // 正对照：这条判据只有在"宿主临时目录确实换过"时才有内容。若那段文本里
            // 出现 host-temp，两次装配就会不等；反过来，"两次都相等"也可能只是因为它压根没读它。
            Assert.DoesNotContain("host-temp", firstContext, StringComparison.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable("TMPDIR", firstTmp);
            Environment.SetEnvironmentVariable("TEMP", firstTemp);
        }
    }

    [Fact]
    public async Task ReflectsTheLatestDurableSwitchOnTheNextAssemblyAndStaysByteStableOtherwise()
    {
        var ctx = await Harness.PromptMountedAsync(null, null);
        var active = Harness.NewSession("sess-switch", "/projects/current");

        var first = Harness.PolicyContext(ctx, active);
        Assert.Equal(Expected(SandboxMode.ReadOnly, "/projects/current"), first);

        // 同一份日志、同一份装配：再装配一次必须逐字节相同（提供者不能自带抖动）。
        Assert.Equal(first, Harness.PolicyContext(ctx, active));

        SandboxPolicyService.SetSandboxMode(active, SandboxMode.DangerFullAccess);
        var danger = Harness.PolicyContext(ctx, active);
        Assert.Equal(Expected(SandboxMode.DangerFullAccess, "/projects/current"), danger);
        Assert.Equal(danger, Harness.PolicyContext(ctx, active));

        SandboxPolicyService.SetSandboxMode(active, SandboxMode.WorkspaceWrite);
        Assert.Equal(Expected(SandboxMode.WorkspaceWrite, "/projects/current"), Harness.PolicyContext(ctx, active));
    }

    [Fact]
    public async Task ReconstructsResumedPolicyFromTheSessionLogAndOmitsDiagnosticsWithoutAnAgent()
    {
        var active = Harness.NewSession("sess-resume", "/projects/current");
        SandboxPolicyService.SetSandboxMode(active, SandboxMode.WorkspaceWrite);

        // 恢复：种子借来的是**同一串**已提交事件，头原样带过来。
        var resumed = Session.Create(active.Id, active.SnapshotEvents(), active.Header);
        var ctx = await Harness.PromptMountedAsync(SandboxMode.ReadOnly, null);

        // 重放出来的覆盖值压过部署默认值：这就是"重启之后模式还在"的全部机制。
        Assert.Contains(
            "workspace-write",
            Harness.PolicyContext(ctx, resumed) ?? string.Empty,
            StringComparison.Ordinal);

        // 没有装配主体时那条上下文仍然在，但正文是空串（不是"这条上下文消失"）。
        Assert.Equal(string.Empty, Harness.PolicyContextWithoutSubject(ctx));
    }

    /// <summary>上游 <c>expected[mode]</c> 那张表，逐字照抄（含句末句号与冒号后的空格）。</summary>
    /// <param name="mode">模式。</param>
    /// <param name="workspaceRoot">会话 cwd；只进 <c>workspace-write</c> 那一段。</param>
    /// <returns>期望的正文。</returns>
    /// <remarks>
    /// <c>workspace-write</c> 那一段里根是 <c>JSON.stringify(root)</c> 的形式。这里直接写
    /// <c>"…"</c>：被引用的路径不含需要转义的字符，所以那一格的期望值与拼接结果相同。
    /// 转义规则本身由 <see cref="EscapesArgumentsLikeJsonStringify"/> 单独钉。
    /// </remarks>
    private static string Expected(SandboxMode mode, string workspaceRoot) => mode switch
    {
        SandboxMode.ReadOnly =>
            "Current DSH file policy: read-only. Any available operation enforced by the DSH file sandbox "
            + "cannot modify files in the standing mode. Do not refuse a required modification from this "
            + "policy alone: try an available tool normally and follow any denial and escalation guidance "
            + "it returns.",

        SandboxMode.WorkspaceWrite =>
            "Current DSH file policy: workspace-write. Any available operation enforced by the DSH file "
            + $"sandbox may modify files under the session workspace: \"{workspaceRoot}\". "
            + "Some platform temporary areas may also be writable.",

        SandboxMode.DangerFullAccess =>
            "Current DSH file policy: danger-full-access. The DSH file sandbox does not restrict file "
            + "modifications by available operations.",

        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, null),
    };

    /// <summary>
    /// 工作区根在正文里的引号形式必须与 <c>JSON.stringify</c> 一致（本仓手写了它，所以要有判据）。
    /// </summary>
    /// <remarks>
    /// <b>这条是自有判据，上游没有。</b> 上游直接用 <c>JSON.stringify</c>，没有可错的转义代码；
    /// 本仓为 AOT 手写了那 20 行（`C294`），于是必须判它——否则"某个反斜杠没转义"会让一段
    /// 模型可见的正文静默变成另一种东西。
    /// </remarks>
    [Fact]
    public async Task EscapesArgumentsLikeJsonStringify()
    {
        var ctx = await Harness.PromptMountedAsync(SandboxMode.WorkspaceWrite, null);

        // 反斜杠、引号、制表、换行、控制字符、非 ASCII、合法代理对与孤立代理项各一格。
        var root = "/tmp/\u005cq\"uote\tline\n\u0001/\u4e2d\u6587/\ud83d\ude00/\ud800";
        var session = Harness.NewSession("sess-escape", root);

        var text = Harness.PolicyContext(ctx, session) ?? string.Empty;

        Assert.Contains(
            "workspace: \"/tmp/\\\\q\\\"uote\\tline\\n\\u0001/\u4e2d\u6587/\ud83d\ude00/\\ud800\".",
            text,
            StringComparison.Ordinal);
    }
}
