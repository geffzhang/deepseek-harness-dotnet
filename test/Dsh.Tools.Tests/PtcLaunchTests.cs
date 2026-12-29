namespace Dsh.Tools.Tests;

/// <summary>
/// PTC 启动配置校验与执行世界引导参数解析（上游
/// <c>ptc-runtime-node/tests/launch.spec.ts</c> 的 5 条判据，以及
/// <c>config.ts</c> 的 <c>validateConfig</c> 校验面）。
/// </summary>
public sealed class PtcLaunchTests
{
    private static readonly IProcessPathMapper Unmapped = new DelegateMapper(_ => null);
    private static readonly IProcessPathMapper NoMapping = new DelegateMapper(_ => throw new InvalidOperationException("must not map a remote worker"));

    [Fact]
    public void T2643UsesExplicitInstalledBootstrapWithoutMappingHostFile()
    {
        var config = new PtcLaunchConfig.NodeScript("/remote/node", "/remote/process.js");

        Assert.Equal(
            ["/remote/process.js", "2048"],
            PtcLaunch.BootstrapArgs(NoMapping, config, 2048));
    }

    [Fact]
    public void T2644FailsWhenExecutionWorldCannotReadSourceBootstrap()
    {
        var config = new PtcLaunchConfig.NodeScript("/remote/node");

        var error = Assert.Throws<InvalidOperationException>(() =>
            PtcLaunch.BootstrapArgs(Unmapped, config, 2048));

        Assert.Contains("unavailable in the subprocess execution world", error.Message);
    }

    [Fact]
    public void T2645UsesRemoteEmbeddedWorkerWhenCarrierRunsOrdinaryNode()
    {
        var launch = PtcLaunch.ResolveLaunch(new PtcLaunchConfig.Embedded("/remote/dsh-ssh-helper"), isPackaged: false, "/host/node");

        Assert.Equal(new PtcLaunchConfig.Embedded("/remote/dsh-ssh-helper"), launch);
        Assert.Equal(["2048"], PtcLaunch.BootstrapArgs(NoMapping, launch, 2048));
    }

    [Fact]
    public void T2646ResolvesLocalCarrierOnceWhilePreservingExplicitRemoteScriptChoice()
    {
        var packagedDefault = PtcLaunch.ResolveLaunch(null, isPackaged: true, "/host/pkg");
        Assert.Equal(new PtcLaunchConfig.Embedded("/host/pkg"), packagedDefault);

        var remote = PtcLaunch.ResolveLaunch(
            new PtcLaunchConfig.NodeScript("/remote/node", "/remote/process.js"),
            isPackaged: true,
            "/host/pkg");
        Assert.Equal(["/remote/process.js", "2048"], PtcLaunch.BootstrapArgs(NoMapping, remote, 2048));

        var plainDefault = PtcLaunch.ResolveLaunch(null, isPackaged: false, "/host/node");
        Assert.Equal(new PtcLaunchConfig.NodeScript("/host/node"), plainDefault);
    }

    [Fact]
    public void T2647RequiresScriptLaunchForPersistentProcessesAndSelectsTheirBootstrap()
    {
        var embedded = new PtcLaunchConfig.Embedded("/remote/helper");
        var error = Assert.Throws<InvalidOperationException>(() =>
            PtcLaunch.BootstrapArgs(NoMapping, embedded, 2048, persistent: true));
        Assert.Contains("requires a node-script launch", error.Message);

        var script = new PtcLaunchConfig.NodeScript("/remote/node", "/remote/persistent-process.js");
        Assert.Equal(
            ["/remote/persistent-process.js", "2048"],
            PtcLaunch.BootstrapArgs(NoMapping, script, 2048, persistent: true));
    }

    [Fact]
    public void T2862MapsPersistentProcessBootstrapWhenBootstrapPathOmitted()
    {
        var mappedPaths = new List<string>();
        var mapper = new DelegateMapper(host =>
        {
            mappedPaths.Add(host);
            return "/exec-world/" + host;
        });
        var launch = new PtcLaunchConfig.NodeScript("/remote/node", null);

        Assert.Equal(
            ["/exec-world/ptc-runtime-node/persistent-process.js", "2048"],
            PtcLaunch.BootstrapArgs(mapper, launch, 2048, persistent: true));
        Assert.Equal(
            ["/exec-world/ptc-runtime-node/process.js", "2048"],
            PtcLaunch.BootstrapArgs(mapper, launch, 2048));
        Assert.Equal(
            ["ptc-runtime-node/persistent-process.js", "ptc-runtime-node/process.js"],
            mappedPaths);
    }

    [Fact]
    public void T2648RejectsEmptyExecutableForBothLaunchKinds()
    {
        var node = Assert.Throws<ArgumentException>(() =>
            PtcLaunch.ResolveLaunch(new PtcLaunchConfig.NodeScript(""), isPackaged: false, "/host/node"));
        Assert.Contains("launch.executable must be non-empty", node.Message);

        var embedded = Assert.Throws<ArgumentException>(() =>
            PtcLaunch.ResolveLaunch(new PtcLaunchConfig.Embedded(""), isPackaged: true, "/host/pkg"));
        Assert.Contains("launch.executable must be non-empty", embedded.Message);
    }

    [Fact]
    public void T2649RejectsRelativeBootstrapPathButAcceptsAbsolute()
    {
        var error = Assert.Throws<ArgumentException>(() =>
            PtcLaunch.ResolveLaunch(new PtcLaunchConfig.NodeScript("/remote/node", "process.js"), isPackaged: false, "/host/node"));
        Assert.Contains("launch.bootstrapPath must be absolute", error.Message);

        var accepted = PtcLaunch.ResolveLaunch(
            new PtcLaunchConfig.NodeScript("/remote/node", "/remote/process.js"),
            isPackaged: false,
            "/host/node");
        Assert.Equal("/remote/process.js", Assert.IsType<PtcLaunchConfig.NodeScript>(accepted).BootstrapPath);
    }

    [Theory]
    [InlineData("C:process.js")]
    [InlineData("c:dir\\process.js")]
    [InlineData("C:")]
    public void T3007RejectsDriveRelativeBootstrapPaths(string path)
    {
        // 上游 launch.ts:26 用 node:path isAbsolute：win32 与 posix 都拒绝盘符相对路径。
        var error = Assert.Throws<ArgumentException>(() =>
            PtcLaunch.ResolveLaunch(new PtcLaunchConfig.NodeScript("/remote/node", path),
                isPackaged: false, "/host/node"));
        Assert.Contains("launch.bootstrapPath must be absolute", error.Message);
    }

    [Theory]
    [InlineData("/remote/process.js")]
    [InlineData("C:\\remote\\process.js")]
    [InlineData("C:/remote/process.js")]
    [InlineData("\\remote\\process.js")]
    [InlineData("\\\\server\\share\\process.js")]
    public void T3008AcceptsAbsoluteBootstrapPathsIncludingRootRelative(string path)
    {
        if (!OperatingSystem.IsWindows() && !path.StartsWith('/')) return;

        var accepted = PtcLaunch.ResolveLaunch(
            new PtcLaunchConfig.NodeScript("/remote/node", path),
            isPackaged: false,
            "/host/node");
        Assert.Equal(path, Assert.IsType<PtcLaunchConfig.NodeScript>(accepted).BootstrapPath);
    }

    [Fact]
    public void T3009ValidateConfigRejectsDriveRelativeLaunch()
    {
        var config = new PtcNodeConfig
        {
            Launch = new PtcLaunchConfig.NodeScript("/remote/node", "C:process.js"),
        };
        var error = Assert.Throws<ArgumentException>(() => PtcLaunch.ValidateConfig(config));
        Assert.Contains("launch.bootstrapPath must be absolute", error.Message);
    }

    [Fact]
    public void T2650RejectsNonPositiveAndNonFiniteNumericLimits()
    {
        foreach (var bad in new[] { 0d, -1d, double.NaN, double.PositiveInfinity })
        {
            Assert.Contains($"ptc-runtime-node: TimeoutMs must be positive and finite",
                Assert.Throws<ArgumentException>(() => PtcLaunch.ValidateConfig(new PtcNodeConfig { TimeoutMs = bad })).Message);
            Assert.Contains($"ptc-runtime-node: MaxTimeoutMs must be positive and finite",
                Assert.Throws<ArgumentException>(() => PtcLaunch.ValidateConfig(new PtcNodeConfig { MaxTimeoutMs = bad })).Message);
            Assert.Contains($"ptc-runtime-node: MaxOutputBytes must be positive and finite",
                Assert.Throws<ArgumentException>(() => PtcLaunch.ValidateConfig(new PtcNodeConfig { MaxOutputBytes = bad })).Message);
            Assert.Contains($"ptc-runtime-node: MaxOldGenerationSizeMb must be positive and finite",
                Assert.Throws<ArgumentException>(() => PtcLaunch.ValidateConfig(new PtcNodeConfig { MaxOldGenerationSizeMb = bad })).Message);
            Assert.Contains($"ptc-runtime-node: MaxMessageBytes must be positive and finite",
                Assert.Throws<ArgumentException>(() => PtcLaunch.ValidateConfig(new PtcNodeConfig { MaxMessageBytes = bad })).Message);
            Assert.Contains($"ptc-runtime-node: MaxPendingCalls must be positive and finite",
                Assert.Throws<ArgumentException>(() => PtcLaunch.ValidateConfig(new PtcNodeConfig { MaxPendingCalls = bad })).Message);
            Assert.Contains($"ptc-runtime-node: GraceMs must be positive and finite",
                Assert.Throws<ArgumentException>(() => PtcLaunch.ValidateConfig(new PtcNodeConfig { GraceMs = bad })).Message);
        }
    }

    [Fact]
    public void T2651RejectsTimerOverflowAndNonIntegerBudgetFields()
    {
        foreach (var key in new[] { "TimeoutMs", "MaxTimeoutMs", "GraceMs" })
        {
            var config = key switch
            {
                "TimeoutMs" => new PtcNodeConfig { TimeoutMs = PtcNodeConfig.MaxTimerDelayMs + 1 },
                "MaxTimeoutMs" => new PtcNodeConfig { MaxTimeoutMs = PtcNodeConfig.MaxTimerDelayMs + 1 },
                _ => new PtcNodeConfig { GraceMs = PtcNodeConfig.MaxTimerDelayMs + 1 },
            };
            Assert.Contains($"ptc-runtime-node: {key} exceeds the supported timer range",
                Assert.Throws<ArgumentException>(() => PtcLaunch.ValidateConfig(config)).Message);
        }

        Assert.Contains("maxOutputBytes must be an integer of at least 4",
            Assert.Throws<ArgumentException>(() => PtcLaunch.ValidateConfig(new PtcNodeConfig { MaxOutputBytes = 3 })).Message);
        Assert.Contains("maxOutputBytes must be an integer of at least 4",
            Assert.Throws<ArgumentException>(() => PtcLaunch.ValidateConfig(new PtcNodeConfig { MaxOutputBytes = 4.5 })).Message);
        Assert.Contains("maxMessageBytes must fit an unsigned 32-bit frame length",
            Assert.Throws<ArgumentException>(() => PtcLaunch.ValidateConfig(new PtcNodeConfig { MaxMessageBytes = 4294967296 })).Message);
        Assert.Contains("maxPendingCalls must be an integer",
            Assert.Throws<ArgumentException>(() => PtcLaunch.ValidateConfig(new PtcNodeConfig { MaxPendingCalls = 1.5 })).Message);
        Assert.Contains("maxOldGenerationSizeMb must be an integer",
            Assert.Throws<ArgumentException>(() => PtcLaunch.ValidateConfig(new PtcNodeConfig { MaxOldGenerationSizeMb = 512.25 })).Message);
    }

    [Fact]
    public void T2652AcceptsDefaultsAndBoundaryLimits()
    {
        var defaults = new PtcNodeConfig();
        Assert.Same(defaults, PtcLaunch.ValidateConfig(defaults));
        var boundary = new PtcNodeConfig
        {
            TimeoutMs = PtcNodeConfig.MaxTimerDelayMs,
            MaxTimeoutMs = PtcNodeConfig.MaxTimerDelayMs,
            GraceMs = PtcNodeConfig.MaxTimerDelayMs,
            MaxOutputBytes = 4,
            MaxMessageBytes = uint.MaxValue,
            MaxPendingCalls = 9_007_199_254_740_991d,
            MaxOldGenerationSizeMb = 9_007_199_254_740_991d,
            Launch = new PtcLaunchConfig.NodeScript("/remote/node", "/remote/process.js"),
        };
        Assert.Same(boundary, PtcLaunch.ValidateConfig(boundary));
    }

    private sealed class DelegateMapper(Func<string, string?> map) : IProcessPathMapper
    {
        public string? ProcessPathFromHostPath(string hostPath) => map(hostPath);
    }
}
