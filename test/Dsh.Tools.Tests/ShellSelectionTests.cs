namespace Dsh.Tools.Tests;

/// <summary>
/// shell 选择与可执行校验判据（上游 <c>api/terminal-controller/tests/controller.spec.ts</c>
/// 的 <c>shell resolution</c> 段里与 <c>resolveShell</c> 有关的 5 条 it，展开后 9 个用例全落）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 上游的 <c>discoverShells</c> 零判据覆盖</b>（`grep -c discoverShells controller.spec.ts` = 0）。
/// 本仓照落其逻辑，但**不为它新增判据、不声明其行为已验证**——与 `pathFromMeta` 同口径（§476）。
/// </para>
/// <para>
/// <b>⚠️ 本片的判据边界在"注入面"上。</b> 上游把 <c>SubprocessRuntime</c> 整个塞进来；
/// 本仓只接两个函数（取环境、解析可执行），于是"是否调用过环境查询"这类断言
/// 直接落在计数上，比 mock 对象的 <c>not.toHaveBeenCalled()</c> 更直白。
/// </para>
/// </remarks>
public sealed class ShellSelectionTests
{
    /// <summary>记录调用次数的注入面。</summary>
    private sealed class Probe
    {
        public int EnvironmentCalls { get; private set; }

        public int ResolveCalls { get; private set; }

        /// <summary>环境查询结果。</summary>
        public TerminalEnvironment Environment { get; set; } = new("posix", "/bin/sh");

        /// <summary>解析成功时返回的绝对路径。</summary>
        public string ResolvedPath { get; set; } = "/resolved/shell";

        /// <summary>非空时环境查询抛出它。</summary>
        public Exception? EnvironmentFailure { get; set; }

        /// <summary>非空时解析抛出它。</summary>
        public Exception? ResolveFailure { get; set; }

        /// <summary>最后一次交给解析器的原始路径。</summary>
        public string? LastRequested { get; private set; }

        public Task<TerminalEnvironment> ReadEnvironmentAsync(CancellationToken signal)
        {
            EnvironmentCalls += 1;
            return EnvironmentFailure is null
                ? Task.FromResult(Environment)
                : Task.FromException<TerminalEnvironment>(EnvironmentFailure);
        }

        public Task<string> ResolveAsync(string path, CancellationToken signal)
        {
            ResolveCalls += 1;
            LastRequested = path;
            return ResolveFailure is null
                ? Task.FromResult(ResolvedPath)
                : Task.FromException<string>(ResolveFailure);
        }

        public Task<TerminalShell> ResolveShellAsync(TerminalShell? configured = null) =>
            ShellSelection.ResolveAsync(ReadEnvironmentAsync, ResolveAsync, configured);
    }

    private static Probe NewProbe() => new();

    [Theory]
    [InlineData("posix", "/bin/sh", "sh", "-i")]
    [InlineData("windows", "cmd.exe", "cmd.exe", "")]
    public async Task UsesTheConservativeFallbackOnlyWhenTheProviderOmitsItsDefaultShell(
        string platform, string declared, string expectedName, string expectedArg)
    {
        var probe = NewProbe();
        probe.Environment = new TerminalEnvironment(platform); // 没有 DefaultShell

        var shell = await probe.ResolveShellAsync();

        // 返回的是**解析后**的路径（上游同语义：`{ ...shell, path }` 用解析结果覆盖）。
        Assert.Equal("/resolved/shell", shell.Path);
        Assert.Equal(expectedName, shell.Name);
        Assert.Equal(
            expectedArg.Length == 0 ? [] : new[] { expectedArg },
            shell.Args);
        // 兜底值也要经过解析器，而不是直接当成绝对路径用。
        Assert.Equal(declared, probe.LastRequested);
        Assert.Equal(1, probe.ResolveCalls);
    }

    [Theory]
    [InlineData("posix", "/usr/local/bin/fish", "fish", new[] { "-i" })]
    [InlineData("windows", "C:\\Windows\\CMD.EXE", "CMD.EXE", new string[0])]
    [InlineData("windows", "C:\\PowerShell\\powershell.exe", "powershell.exe", new[] { "-NoLogo" })]
    [InlineData("posix", "/usr/local/bin/pwsh", "pwsh", new[] { "-NoLogo" })]
    public async Task ResolvesOnlyTheDeclaredDefaultWithItsInteractiveArguments(
        string platform, string defaultShell, string expectedName, string[] expectedArgs)
    {
        var probe = NewProbe();
        probe.Environment = new TerminalEnvironment(platform, defaultShell);
        probe.ResolvedPath = "/resolved/shell";

        var shell = await probe.ResolveShellAsync();

        Assert.Equal("/resolved/shell", shell.Path);
        Assert.Equal(expectedName, shell.Name);
        Assert.Equal(expectedArgs, shell.Args);
        // 环境只查一次；解析拿到的是**声明的原始字符串**（不是展示名）。
        Assert.Equal(1, probe.EnvironmentCalls);
        Assert.Equal(defaultShell, probe.LastRequested);
    }

    [Fact]
    public async Task UsesAnExplicitProfileWithoutQueryingTheEnvironmentAndPreservesItsNameAndArguments()
    {
        var probe = NewProbe();
        probe.ResolvedPath = "/resolved/custom";
        var configured = new TerminalShell("custom", ["--project"], "Project shell");

        var shell = await probe.ResolveShellAsync(configured);

        Assert.Equal("/resolved/custom", shell.Path);
        Assert.Equal("Project shell", shell.Name);
        Assert.Equal(["--project"], shell.Args);
        // 显式配置时**不查环境**：否则环境不可用会让一份完整配置也启动失败。
        Assert.Equal(0, probe.EnvironmentCalls);
        Assert.Equal(1, probe.ResolveCalls);
        Assert.Equal("custom", probe.LastRequested);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReportsDefaultResolutionFailureWithoutAttemptingFallback(bool notFound)
    {
        var probe = NewProbe();
        Exception failure = notFound
            ? new SubprocessExecutableNotFoundException("missing default")
            : new InvalidOperationException("transport unavailable");
        probe.ResolveFailure = failure;

        // 原样抛出（不是包一层新异常）：调用方靠异常身份分辨"没找到"与"传输坏了"。
        var thrown = await Assert.ThrowsAnyAsync<Exception>(() => probe.ResolveShellAsync());
        Assert.Same(failure, thrown);
        Assert.Equal(1, probe.ResolveCalls);
    }

    [Fact]
    public async Task ReportsAnUnavailableConfiguredShellWithoutConsultingTheProviderDefault()
    {
        var probe = NewProbe();
        var failure = new SubprocessExecutableNotFoundException("missing configured shell");
        probe.ResolveFailure = failure;

        var thrown = await Assert.ThrowsAnyAsync<Exception>(
            () => probe.ResolveShellAsync(new TerminalShell("/missing", [], "missing")));

        Assert.Same(failure, thrown);
        Assert.Equal(1, probe.ResolveCalls);
        // 声明了却解析不到时**不回落地环境默认**：静默回落会让人以为配置生效了。
        Assert.Equal(0, probe.EnvironmentCalls);
    }

    [Fact]
    public async Task PropagatesEnvironmentCancellationBeforeVerifyingAnExecutable()
    {
        var probe = NewProbe();
        var cancelled = new OperationCanceledException("request disconnected");
        probe.EnvironmentFailure = cancelled;

        var thrown = await Assert.ThrowsAnyAsync<Exception>(() => probe.ResolveShellAsync());

        Assert.Same(cancelled, thrown);
        // 环境都没取到就不该去解析可执行文件。
        Assert.Equal(0, probe.ResolveCalls);
    }
}
