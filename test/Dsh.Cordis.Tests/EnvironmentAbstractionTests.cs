namespace Dsh.Cordis.Tests;

using Dsh.Infra;
using Dsh.Infra.Fakes;

/// <summary>
/// 环境抽象的假实现（判据⑥）。
/// </summary>
/// <remarks>
/// <para>
/// 判据的原话是"假实现能覆盖时钟/文件/进程，测试<b>不碰真实环境</b>"。
/// 前三个词好办，最后一个才是难点：只要有一个调用点偷偷用了 <see cref="DateTimeOffset.UtcNow"/>
/// 或 <see cref="File"/>, 测试在 CI 上就会随机器而变，而且没人会往这里想。
/// </para>
/// <para>
/// 所以最后一组用例直接<b>去真实文件系统上验"那个文件不存在"</b>——不是断言"我们没用真实文件系统"
/// （那没法断言），而是断言"在我们写过的那个路径上，真实文件系统里确实什么都没有"。
/// 这是能从外部观测到的最强证据。
/// </para>
/// </remarks>
public sealed class EnvironmentAbstractionTests
{
    [Fact]
    public void FakeClock_WhenAdvanced_ShouldMoveBothWallClockAndMonotonic()
    {
        var clock = new FakeClock();

        var before = clock.UtcNow;
        var monotonicBefore = clock.MonotonicNow;
        clock.Advance(TimeSpan.FromSeconds(90));

        Assert.Equal(before.AddSeconds(90), clock.UtcNow);
        Assert.Equal(monotonicBefore + TimeSpan.FromSeconds(90), clock.MonotonicNow);
    }

    [Fact]
    public async Task FakeClock_WhenDelayRequested_ShouldRecordItWithoutWaiting()
    {
        var clock = new FakeClock();

        var started = DateTimeOffset.UtcNow;
        await clock.DelayAsync(TimeSpan.FromHours(1));
        var elapsed = DateTimeOffset.UtcNow - started;

        // 断言的是"它请求等 1 小时"，不是"它真的等了 1 小时"。
        // 后者只能断言"至少等了 X"，那不是行为，是机器快慢。
        Assert.Equal(new[] { TimeSpan.FromHours(1) }, clock.Delays);
        Assert.True(elapsed < TimeSpan.FromSeconds(5), $"delay should not actually block, took {elapsed}");
    }

    [Fact]
    public void FakeClock_WhenMovedBackwards_ShouldThrow()
    {
        var clock = new FakeClock();

        // 允许倒退会让"单调时钟"这个词失去意义。
        Assert.Throws<ArgumentOutOfRangeException>(() => clock.Advance(TimeSpan.FromSeconds(-1)));
    }

    [Fact]
    public async Task InMemoryFileSystem_WhenWritingText_ShouldRoundTripAndRecordTheWrite()
    {
        var files = new InMemoryFileSystem();

        await files.WriteAllTextAsync("/session/log.jsonl", "line1\nline2\n");

        Assert.True(files.FileExists("/session/log.jsonl"));
        Assert.Equal("line1\nline2\n", await files.ReadAllTextAsync("/session/log.jsonl"));
        Assert.Equal(new[] { "/session/log.jsonl" }, files.Writes);
    }

    [Fact]
    public async Task InMemoryFileSystem_WhenAppending_ShouldExtendExistingContent()
    {
        var files = new InMemoryFileSystem().WithFile("/log", "a");

        await files.AppendAllTextAsync("/log", "b");

        Assert.Equal("ab", await files.ReadAllTextAsync("/log"));
    }

    [Fact]
    public void InMemoryFileSystem_WhenSeparatorsDiffer_ShouldTreatPathsAsTheSameFile()
    {
        var files = new InMemoryFileSystem().WithFile(@"C:\session\log.jsonl", "x");

        // 分隔符统一折叠：路径最终要写进 JSONL，那里的分隔符必须是确定的。
        Assert.True(files.FileExists("C:/session/log.jsonl"));
    }

    [Fact]
    public void InMemoryFileSystem_WhenCaseDiffers_ShouldTreatPathsAsDifferentFiles()
    {
        var files = new InMemoryFileSystem().WithFile("/Session/Log", "x");

        // 与 Linux 一致（严格的那一侧）。大小写敏感的 bug 只在部署后才出现，最难查。
        Assert.False(files.FileExists("/session/log"));
    }

    [Fact]
    public void InMemoryFileSystem_WhenEnumerating_ShouldSortByOrdinal()
    {
        var files = new InMemoryFileSystem()
            .WithFile("/dir/b.jsonl", string.Empty)
            .WithFile("/dir/a.jsonl", string.Empty)
            .WithFile("/dir/nested/c.jsonl", string.Empty);

        var flat = files.EnumerateFiles("/dir", "*.jsonl", recursive: false);
        var deep = files.EnumerateFiles("/dir", "*.jsonl", recursive: true);

        // 不排序的枚举会把"文件系统返回顺序"变成本仓的行为，而那个顺序跨平台不一致。
        Assert.Equal(new[] { "/dir/a.jsonl", "/dir/b.jsonl" }, flat);
        Assert.Equal(new[] { "/dir/a.jsonl", "/dir/b.jsonl", "/dir/nested/c.jsonl" }, deep);
    }

    [Fact]
    public async Task InMemoryFileSystem_WhenReadingMissingFile_ShouldThrowFileNotFound()
    {
        var files = new InMemoryFileSystem();

        await Assert.ThrowsAsync<FileNotFoundException>(() => files.ReadAllTextAsync("/nope"));
    }

    [Fact]
    public async Task ScriptedProcessRunner_WhenScripted_ShouldReturnInOrderAndRecordRequests()
    {
        var runner = new ScriptedProcessRunner()
            .When("git", "first", exitCode: 0)
            .When("git", "second", exitCode: 1, standardError: "boom");

        var first = await runner.RunAsync(new ProcessRequest("git", ["status"]));
        var second = await runner.RunAsync(new ProcessRequest("git", ["fetch"]));

        Assert.Equal("first", first.StandardOutput);
        Assert.Equal(0, first.ExitCode);

        // 非零退出码不是异常：它的 stdout/stderr 是要被读的证据。
        Assert.Equal(1, second.ExitCode);
        Assert.Equal("boom", second.StandardError);

        Assert.Equal(new[] { "status", "fetch" }, runner.Requests.Select(request => request.Arguments[0]));
    }

    [Fact]
    public async Task ScriptedProcessRunner_WhenNotScripted_ShouldThrowProcessStartException()
    {
        var runner = new ScriptedProcessRunner();

        // 静默返回 exit 0 / 空输出会让"忘了编排"看起来像"命令成功且没输出"，
        // 那种测试永远是绿的。
        var error = await Assert.ThrowsAsync<ProcessStartException>(
            () => runner.RunAsync(ProcessRequest.Of("node")));

        Assert.Equal("node", error.FileName);
    }

    [Fact]
    public async Task FakeEnvironment_WhenUsedForIo_ShouldNeverTouchTheRealFileSystem()
    {
        var environment = new FakeEnvironment().WithVariable("DSH_HOME", "/virtual");

        var virtualPath = Path.Combine(
            Path.GetTempPath(),
            "dsh-b0-environment-test",
            Guid.NewGuid().ToString("N"),
            "session.jsonl");

        await environment.Files.WriteAllTextAsync(virtualPath, "not on disk");
        var readBack = await environment.Files.ReadAllTextAsync(virtualPath);

        Assert.Equal("not on disk", readBack);
        Assert.Equal("/virtual", environment.GetVariable("DSH_HOME"));

        // 最强证据：真实文件系统上确实什么都没有。
        Assert.False(System.IO.File.Exists(virtualPath));
        Assert.False(System.IO.Directory.Exists(Path.GetDirectoryName(virtualPath)));
    }

    [Fact]
    public async Task FakeEnvironment_WhenPassedThroughContext_ShouldBeResolvableAsAService()
    {
        var environment = new FakeEnvironment();
        var ctx = new Context();
        ctx.ProvideEnvironment(environment);
        await Task.Yield();

        var resolved = ctx.GetEnvironment();

        // 环境必须是"按名可依赖的服务"：这样插件能声明它、测试能换掉它，
        // 而不是每个需要时间的组件各自静态引用系统时钟。
        Assert.Same(environment, resolved);
    }
}
