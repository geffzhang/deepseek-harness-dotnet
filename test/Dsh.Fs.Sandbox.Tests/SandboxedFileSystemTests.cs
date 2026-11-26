namespace Dsh.Fs.Sandbox.Tests;

using Dsh.Cordis;
using Dsh.Fs.Local;
using Dsh.Sandbox;
using Dsh.Session;
using Dsh.TestSupport.Fixtures;

using Mode = Dsh.Session.SandboxMode;

/// <summary>
/// 沙箱后端的围栏判据（上游 <c>fs-sandbox/tests/fs-sandbox.spec.ts</c> 里属于"逐次策略"的那些）。
/// </summary>
/// <remarks>
/// <para>
/// <b>用假的策略解析器，不用真的 <c>SandboxPolicyService</c>。</b> 这正是 §665 定义 L4 窄接口的用处：
/// 判据只关心"围栏读哪两格"，不该被一个需要投影注册表与会话的服务拖进来。
/// </para>
/// <para>
/// <b>"根之外"必须挑在平台临时目录之外。</b> <c>writableRoots</c> 把 <c>tmpdir()</c> 与 <c>/tmp</c>
/// 也算作可写根，所以拿临时目录当"外面"会让否定判据永远绿——那是夹具错，不是实现对。
/// </para>
/// </remarks>
public sealed class SandboxedFileSystemTests
{
    /// <summary>一份可编程的策略解析器。</summary>
    private sealed class FakePolicy(Mode defaultMode, SandboxExecutionPolicy resolved) : ISandboxPolicyResolver
    {
        public Mode DefaultMode { get; } = defaultMode;

        public SandboxExecutionPolicy Resolve() => resolved;
    }

    /// <summary>起一个挂在临时目录上的沙箱后端。</summary>
    private static async Task<FileSystem> MountAsync(FileSystemFixture fixture, ISandboxPolicyResolver policy)
    {
        var ctx = new Context();
        _ = ctx.Provide(SandboxedFileSystem.PolicyServiceName, policy);
        await ctx.Plugin(
            SandboxedFileSystem.Plugin,
            new LocalFileSystemConfig(fixture.Root)).AwaitAsync();

        return ctx.Get<FileSystem>(FileSystem.ServiceName)
            ?? throw new InvalidOperationException("the sandboxed backend is not registered as fs");
    }

    /// <summary>一个确定在临时目录之外的绝对路径（否定判据用）。</summary>
    private static string OutsidePath()
    {
        var root = Path.GetPathRoot(Path.GetTempPath())!;
        return Path.Combine(root, "dsh-outside-" + Guid.NewGuid().ToString("N"), "a.txt");
    }

    [Fact]
    public async Task T2315ReportsTheDeploymentDefaultModeAndStillReads()
    {
        using var fixture = FileSystemFixture.Create("fs-sbx");
        _ = fixture.WriteText("a.txt", "readable");
        var fs = await MountAsync(
            fixture,
            new FakePolicy(Mode.ReadOnly, new SandboxExecutionPolicy(Mode.ReadOnly, fixture.Root)));

        // ⚠️ 必须报"有约束"而不是 null：报 null 的话工具层不会提供升级字段，
        //    "被拒之后能不能申请放宽"这条路就不存在了。
        Assert.Equal(Mode.ReadOnly, fs.SandboxMode);

        // 读一律放行：三个模式都允许读。
        Assert.Equal("readable", await fs.ReadTextAsync(await fs.ResolveAsync("a.txt")));
    }

    [Fact]
    public async Task T2316ReadOnlyDeniesBothMutationsAndLeavesTheFileUntouched()
    {
        using var fixture = FileSystemFixture.Create("fs-sbx");
        _ = fixture.WriteText("a.txt", "original");
        var fs = await MountAsync(
            fixture,
            new FakePolicy(Mode.ReadOnly, new SandboxExecutionPolicy(Mode.ReadOnly, fixture.Root)));
        var target = await fs.ResolveAsync("a.txt");

        var write = await Assert.ThrowsAsync<FsError>(() => fs.WriteTextAsync(target, "changed"));
        Assert.Equal("FS_SANDBOX_DENIED", write.Code);
        Assert.Contains("read-only mode", write.Message, StringComparison.Ordinal);

        var edit = await Assert.ThrowsAsync<FsError>(
            () => fs.EditTextAsync(target, new FsEditRequest("original", "changed", false)));
        Assert.Equal("FS_SANDBOX_DENIED", edit.Code);

        // 正对照：文件真的没被改。
        Assert.Equal("original", File.ReadAllText(fixture.PathOf("a.txt")));
    }

    [Fact]
    public async Task T2317WorkspaceWriteAllowsAMutationUnderTheWorkspaceRoot()
    {
        using var fixture = FileSystemFixture.Create("fs-sbx");
        var fs = await MountAsync(
            fixture,
            new FakePolicy(Mode.WorkspaceWrite, new SandboxExecutionPolicy(Mode.WorkspaceWrite, fixture.Root)));

        var outcome = await fs.WriteTextAsync(await fs.ResolveAsync("new.txt"), "written");

        Assert.Equal(FsWriteOperation.Create, outcome.Operation);
        Assert.Equal("written", File.ReadAllText(fixture.PathOf("new.txt")));
    }

    [Fact]
    public async Task T2318WorkspaceWriteDeniesAPathOutsideEveryWritableRoot()
    {
        using var fixture = FileSystemFixture.Create("fs-sbx");
        var fs = await MountAsync(
            fixture,
            new FakePolicy(Mode.WorkspaceWrite, new SandboxExecutionPolicy(Mode.WorkspaceWrite, fixture.Root)));

        // ⚠️ 目标在临时目录与工作区**之外**：拿临时目录当"外面"会让这条永远绿（夹具错）。
        var outside = OutsidePath();
        var target = await fs.ResolveAsync(outside);

        var denied = await Assert.ThrowsAsync<FsError>(() => fs.WriteTextAsync(target, "nope"));
        Assert.Equal("FS_SANDBOX_DENIED", denied.Code);
        Assert.Contains("workspace-write mode", denied.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(outside));
    }

    [Fact]
    public async Task T2319DangerFullAccessDelegatesUnfenced()
    {
        using var fixture = FileSystemFixture.Create("fs-sbx");
        var fs = await MountAsync(
            fixture,
            new FakePolicy(Mode.DangerFullAccess, new SandboxExecutionPolicy(Mode.DangerFullAccess, fixture.Root)));

        // 同一个"外面"的路径，在 danger-full-access 下必须放行。
        var outside = OutsidePath();
        try
        {
            _ = await fs.WriteTextAsync(await fs.ResolveAsync(outside), "allowed");
            Assert.Equal("allowed", File.ReadAllText(outside));
        }
        finally
        {
            var directory = Path.GetDirectoryName(outside);
            if (directory is not null && Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task T2320APerCallPolicyOverridesTheDeploymentDefault()
    {
        using var fixture = FileSystemFixture.Create("fs-sbx");
        _ = fixture.WriteText("a.txt", "original");

        // 部署默认是 read-only，但这一次调用自带 full-access ⇒ 放行。
        var fs = await MountAsync(
            fixture,
            new FakePolicy(Mode.ReadOnly, new SandboxExecutionPolicy(Mode.ReadOnly, fixture.Root)));
        var target = await fs.ResolveAsync("a.txt");

        _ = await fs.WriteTextAsync(
            target,
            "escalated",
            expected: null,
            signal: null,
            sandboxPolicy: new SandboxExecutionPolicy(Mode.DangerFullAccess, fixture.Root));
        Assert.Equal("escalated", File.ReadAllText(fixture.PathOf("a.txt")));

        // 反过来也成立：部署默认放行，但这一次调用自带 read-only ⇒ 拒绝。
        using var other = FileSystemFixture.Create("fs-sbx");
        _ = other.WriteText("a.txt", "original");
        var fs2 = await MountAsync(
            other,
            new FakePolicy(Mode.DangerFullAccess, new SandboxExecutionPolicy(Mode.DangerFullAccess, other.Root)));
        var target2 = await fs2.ResolveAsync("a.txt");

        var denied = await Assert.ThrowsAsync<FsError>(
            () => fs2.WriteTextAsync(
                target2,
                "nope",
                expected: null,
                signal: null,
                sandboxPolicy: new SandboxExecutionPolicy(Mode.ReadOnly, other.Root)));
        Assert.Equal("FS_SANDBOX_DENIED", denied.Code);
    }
}
