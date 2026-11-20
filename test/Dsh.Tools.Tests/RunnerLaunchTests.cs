using Dsh.Tools;

namespace Dsh.Tools.Tests;

/// <summary>
/// <see cref="RunnerLaunch"/> 的判据（上游 <c>spawn-runner.spec.ts</c> 的
/// <c>keeps target state out of the bootstrap environment and consumes its selector</c>、
/// <c>removes ambient Node and tsx controls from the bootstrap environment only</c>、
/// <c>resolves the source runner entry and checks concrete paths without executing it</c> 三族）。
/// </summary>
/// <remarks>
/// <b>零运行时依赖。</b> 上游那三条里有 <c>process.execPath</c> 与 <c>resolve(...)</c>，本仓把
/// 「入口怎么算」留后（属 <c>C374</c> 编排层），这里判的是入口<strong>周围</strong>那些与运行时无关的
/// 部分：环境构造、选择器消费、目标 argv 切分、stdio 槽位、调用可用性。
/// </remarks>
public sealed class RunnerLaunchTests
{
    private static Dictionary<string, string?> Env(params (string Key, string? Value)[] entries)
    {
        var d = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (key, value) in entries) d[key] = value;
        return d;
    }

    private static Dictionary<string, string?> Base() => Env(("HOME", "/home"), ("PATH", "/bin"));

    // ── 选择器 ─────────────────────────────────────────────────────────

    [Fact]
    public void ConsumingTheSelectorAlsoRemovesIt()
    {
        var environment = Base();
        environment[RunnerLaunch.RunnerSelectionVariable] = "/tmp/request";

        Assert.Equal("/tmp/request", RunnerLaunch.ConsumeSelection(environment));
        Assert.False(environment.ContainsKey(RunnerLaunch.RunnerSelectionVariable));
    }

    [Fact]
    public void ConsumingWithoutASelectorReturnsNullAndChangesNothing()
    {
        var environment = Base();

        Assert.Null(RunnerLaunch.ConsumeSelection(environment));
        Assert.Equal(Base(), environment);
    }

    // ── 目标 argv ──────────────────────────────────────────────────────

    [Fact]
    public void TheTargetArgvIsEverythingAfterTheDelimiter()
    {
        Assert.Equal(["node", "a"], RunnerLaunch.ParseTargetArgv(["--", "node", "a"]));
    }

    [Fact]
    public void AMissingDelimiterIsRejected()
    {
        var failure = Assert.Throws<ArgumentException>(() => RunnerLaunch.ParseTargetArgv(["node"]));
        Assert.Contains("private -- delimiter", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ADelimiterWithAnEmptyTailIsRejected()
    {
        var failure = Assert.Throws<ArgumentException>(() => RunnerLaunch.ParseTargetArgv(["--"]));
        Assert.Contains("private -- delimiter", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnEmptyArgvIsRejected()
    {
        var failure = Assert.Throws<ArgumentException>(() => RunnerLaunch.ParseTargetArgv([]));
        Assert.Contains("private -- delimiter", failure.Message, StringComparison.Ordinal);
    }

    /// <summary>分隔符必须<strong>在第一位</strong>：后面再出现一个 <c>--</c> 是目标的参数。</summary>
    [Fact]
    public void TheDelimiterMustBeTheFirstEntryNotJustAnywhere()
    {
        Assert.Equal(["--", "x"], RunnerLaunch.ParseTargetArgv(["--", "--", "x"]));
        Assert.Throws<ArgumentException>(() => RunnerLaunch.ParseTargetArgv(["node", "--", "x"]));
    }

    // ── 环境 ───────────────────────────────────────────────────────────

    [Fact]
    public void TheBootstrapEnvironmentKeepsTargetStateOutAndMarksTheSelection()
    {
        var environment = RunnerLaunch.BuildEnvironment(
            Base(), "/tmp/request", entry: null, sourceTsconfigPath: "/repo/tsconfig.base.json");

        Assert.Equal("/tmp/request", environment[RunnerLaunch.RunnerSelectionVariable]);
        Assert.Equal("null", environment["SYSTEMD_LOG_TARGET"]);
        Assert.Equal("/home", environment["HOME"]);
        // 调用方给的显式条目不该出现在这里——那是目标的环境，走请求/IPC 传。
        Assert.False(environment.ContainsKey("EXPLICIT"));
    }

    [Theory]
    [InlineData("NODE_OPTIONS")]
    [InlineData("NODE_DEBUG")]
    [InlineData("TSX_DISABLE_CACHE")]
    [InlineData("node_options")]   // 小写也要剔——Windows 环境名不区分大小写
    [InlineData("tsx_disable_cache")]
    public void AmbientNodeAndTsxControlsAreRemoved(string name)
    {
        var environment = Env(("HOME", "/home"), (name, "value"));

        var built = RunnerLaunch.BuildEnvironment(
            environment, "/tmp/request", entry: null, sourceTsconfigPath: "/repo/tsconfig.base.json");

        Assert.False(built.ContainsKey(name));
        Assert.Equal("/home", built["HOME"]);
    }

    /// <summary>只删这两个前缀，别的 <c>NODE</c> 开头但没下划线的名字不该被误删。</summary>
    [Fact]
    public void OnlyTheUnderscoreSuffixedPrefixesAreRemoved()
    {
        var environment = Env(("NODE", "x"), ("TSX", "y"), ("NODEX_FOO", "z"));

        var built = RunnerLaunch.BuildEnvironment(
            environment, "/tmp/request", entry: null, sourceTsconfigPath: "/t.json");

        Assert.Equal("x", built["NODE"]);
        Assert.Equal("y", built["TSX"]);
        Assert.Equal("z", built["NODEX_FOO"]);
    }

    [Fact]
    public void ASourceEntryGetsTheTsconfigPathAndABuiltEntryDoesNot()
    {
        var source = RunnerLaunch.BuildEnvironment(
            Base(), "/tmp/request", "/repo/bin.ts", "/repo/tsconfig.base.json");
        var built = RunnerLaunch.BuildEnvironment(
            Base(), "/tmp/request", "/repo/runner.js", "/repo/tsconfig.base.json");

        Assert.Equal("/repo/tsconfig.base.json", source["TSX_TSCONFIG_PATH"]);
        Assert.False(built.ContainsKey("TSX_TSCONFIG_PATH"));
    }

    /// <summary>环境里的 <c>TSX_TSCONFIG_PATH</c> 先被剔除，再由源码形态补上；构建产物形态保持没有。</summary>
    [Fact]
    public void AnAmbientTsconfigPathIsReplacedNotInherited()
    {
        var environment = Env(("TSX_TSCONFIG_PATH", "/ambient/tsconfig.json"));

        var source = RunnerLaunch.BuildEnvironment(
            environment, "/r", "/repo/bin.ts", "/repo/tsconfig.base.json");
        var built = RunnerLaunch.BuildEnvironment(
            environment, "/r", "/repo/runner.js", "/repo/tsconfig.base.json");

        Assert.Equal("/repo/tsconfig.base.json", source["TSX_TSCONFIG_PATH"]);
        Assert.False(built.ContainsKey("TSX_TSCONFIG_PATH"));
    }

    [Fact]
    public void TheBaseEnvironmentIsNeverMutated()
    {
        var environment = Env(("NODE_OPTIONS", "--require x"), ("HOME", "/home"));

        _ = RunnerLaunch.BuildEnvironment(environment, "/r", null, "/t.json");

        Assert.Equal("--require x", environment["NODE_OPTIONS"]);
        Assert.Equal("/home", environment["HOME"]);
    }

    // ── stdio 槽位 ─────────────────────────────────────────────────────

    private static readonly RunnerStdioSpec PipeAll = new(StdioMode.Pipe, StdioMode.Pipe, StdioMode.Inherit);

    [Fact]
    public void ADirectLaunchCarriesTheTargetStreamsDirectly()
    {
        Assert.Equal(["pipe", "pipe", "inherit"], RunnerLaunch.BuildStdio(PipeAll, ipc: false, "pipe"));
    }

    [Fact]
    public void ADirectLaunchWithControlPadsToFd7ThenAddsOverlapped()
    {
        var spec = PipeAll with { Control = true };

        Assert.Equal(
            ["pipe", "pipe", "inherit", "ignore", "ignore", "ignore", "ignore", "overlapped"],
            RunnerLaunch.BuildStdio(spec, ipc: false, "pipe"));
    }

    [Fact]
    public void AnIpcLaunchIsolatesRunnerStreamsAndMovesTargetStreamsToFd4Through6()
    {
        // PipeAll 的 stderr 是 Inherit ⇒ 映射成描述符 2（不是 "pipe"）。
        Assert.Equal(
            ["ignore", "ignore", "ignore", "ipc", "pipe", "pipe", 2],
            RunnerLaunch.BuildStdio(PipeAll, ipc: true, "pipe"));
    }

    [Fact]
    public void AnIpcLaunchMapsInheritedStdoutAndStderrToDescriptorsOneAndTwo()
    {
        var spec = new RunnerStdioSpec(StdioMode.Ignore, StdioMode.Inherit, StdioMode.Inherit);

        Assert.Equal(
            ["ignore", "ignore", "ignore", "ipc", "pipe", 1, 2],
            RunnerLaunch.BuildStdio(spec, ipc: true, "pipe"));
    }

    [Fact]
    public void AnIpcLaunchWithControlAppendsOverlapped()
    {
        var spec = PipeAll with { Control = true };

        Assert.Equal(
            ["ignore", "ignore", "ignore", "ipc", "pipe", "pipe", 2, "overlapped"],
            RunnerLaunch.BuildStdio(spec, ipc: true, "pipe"));
    }

    /// <summary>stdin 载体可以是现成的描述符号（Windows 的 ignore 会传一个 null-device fd）。</summary>
    [Fact]
    public void AnIpcLaunchAcceptsANumericStdinCarrier()
    {
        var spec = new RunnerStdioSpec(StdioMode.Ignore, StdioMode.Inherit, StdioMode.Pipe);

        Assert.Equal(
            ["ignore", "ignore", "ignore", "ipc", 17, 1, "pipe"],
            RunnerLaunch.BuildStdio(spec, ipc: true, 17));
    }

    // ── 可用性 ─────────────────────────────────────────────────────────

    private sealed class Probe : IRunnerPathProbe
    {
        public HashSet<string> Executable { get; } = [];
        public HashSet<string> Readable { get; } = [];
        public bool Throw { get; set; }

        public bool IsExecutable(string path)
        {
            if (Throw) throw new IOException("probe failed");
            if (!Executable.Contains(path)) throw new IOException("not executable");
            return true;
        }

        public bool IsReadable(string path)
        {
            if (Throw) throw new IOException("probe failed");
            if (!Readable.Contains(path)) throw new IOException("not readable");
            return true;
        }
    }

    [Fact]
    public void AnAbsoluteExecutableAndEntryAreBothChecked()
    {
        var probe = new Probe();
        probe.Executable.Add("/usr/bin/node");
        probe.Readable.Add("/repo/bin.js");

        Assert.True(RunnerLaunch.InvocationAvailable(
            new RunnerInvocation("/usr/bin/node", ["/repo/bin.js"]), probe));
    }

    /// <summary>任一具体路径不可访问 ⇒ 不可用，且不抛。</summary>
    [Fact]
    public void AMissingConcretePathMakesTheInvocationUnavailableWithoutThrowing()
    {
        var probe = new Probe();
        probe.Executable.Add("/usr/bin/node");
        // 入口不可读。

        Assert.False(RunnerLaunch.InvocationAvailable(
            new RunnerInvocation("/usr/bin/node", ["/repo/missing.js"]), probe));
    }

    /// <summary>相对名不做路径检查（交给 PATH 解析）——<c>node runner.js</c> 该是可用。</summary>
    [Fact]
    public void RelativeNamesAreNotPathChecked()
    {
        var probe = new Probe();

        Assert.True(RunnerLaunch.InvocationAvailable(
            new RunnerInvocation("node", ["runner.js"]), probe));
    }

    /// <summary>探针抛异常 ⇒ 不可用，不冒给调用方。</summary>
    [Fact]
    public void AThrowingProbeMakesTheInvocationUnavailable()
    {
        var probe = new Probe { Throw = true };

        Assert.False(RunnerLaunch.InvocationAvailable(
            new RunnerInvocation("/usr/bin/node", []), probe));
    }

    /// <summary>打包形态：只有一段，入口与可执行文件是同一个 ⇒ 只查一次。</summary>
    [Fact]
    public void APackagedFormChecksTheExecutableOnlyOnce()
    {
        var probe = new Probe();
        probe.Executable.Add("/opt/app");

        Assert.True(RunnerLaunch.InvocationAvailable(
            new RunnerInvocation("/opt/app", []), probe));
    }

    // ── IsAbsolute ─────────────────────────────────────────────────────

    [Theory]
    [InlineData("/usr/bin/node", true)]
    [InlineData("/", true)]
    [InlineData("C:\\Windows\\node.exe", true)]
    [InlineData("C:/Windows/node.exe", true)]
    [InlineData("node", false)]
    [InlineData("./node", false)]
    [InlineData("bin/node", false)]
    [InlineData("", false)]
    [InlineData("C:", false)]
    public void AbsolutePathsAreRecognisedOnBothPlatforms(string path, bool expected)
    {
        Assert.Equal(expected, RunnerLaunch.IsAbsolute(path));
    }
}
