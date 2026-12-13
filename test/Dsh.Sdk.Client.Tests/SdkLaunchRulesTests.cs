namespace Dsh.Sdk.Client.Tests;

/// <summary>
/// 上游 `packages/sdk/client/tests/launch.spec.ts` 的启动解析判据。
/// </summary>
/// <remarks>
/// <para>
/// 全部用内存 manifest reader + 路径存在性探针，不碰真文件系统/真进程。上游按 file URL 定位包，
/// 本仓按目录（形状差）；版本校验、bin 两形、built/source 双分支、缺失 fail-loud、路径绝对化、
/// 惰性 environment 逐条对齐。
/// </para>
/// </remarks>
[Collection("SdkLaunchEnvironment")]
public sealed class SdkLaunchRulesTests
{
    private const string ClientManifest = """{"version":"1.0.0","bin":"client.js"}""";

    private sealed class MemoryReader : ISdkManifestReader
    {
        private readonly Dictionary<string, string> _byDirectory;

        public MemoryReader(Dictionary<string, string> byDirectory) => _byDirectory = byDirectory;

        public string Read(string packageDirectory) =>
            _byDirectory.TryGetValue(packageDirectory, out var json)
                ? json
                : throw new FileNotFoundException("no manifest", packageDirectory);
    }

    private static SdkNodeLaunch SourceLaunch(string dshDir, string loader = "file:///tsx-loader.mjs")
    {
        var dshManifest = """{"version":"1.0.0","bin":"lib/bin.js"}""";
        var reader = new MemoryReader(new() { [dshDir] = dshManifest });
        var sourceFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            Path.GetFullPath(Path.Combine(dshDir, "src", "bin.ts")),
            Path.GetFullPath(Path.Combine(dshDir, "src", "sdk-source.cordis.patch.yml")),
            Path.GetFullPath(Path.Combine(dshDir, "tsconfig.json")),
        };
        return SdkLaunchRules.ResolveNodeLaunch(
            reader, dshDir, ClientManifest, loader, path => sourceFiles.Contains(path));
    }

    [Fact]
    public void DefaultsResolveBuiltEntryWhenPresent()
    {
        var dshDir = Path.GetFullPath("/pkg/dsh");
        var bin = Path.GetFullPath(Path.Combine(dshDir, "lib", "bin.js"));
        var reader = new MemoryReader(new() { [dshDir] = """{"version":"1.0.0","bin":{"dsh":"lib/bin.js"}}""" });

        var launch = SdkLaunchRules.ResolveNodeLaunch(reader, dshDir, ClientManifest, fileExists: _ => true);

        Assert.Equal([bin], launch.NodeArgs);
        Assert.Empty(launch.Patches);
        Assert.Empty(launch.Environment);
    }

    [Fact]
    public void SourceFallbackUsesAbsoluteTsxLoaderAndPatch()
    {
        var dshDir = Path.GetFullPath("/pkg/dsh");
        var launch = SourceLaunch(dshDir);

        Assert.Equal(
            ["--import", "file:///tsx-loader.mjs", Path.GetFullPath(Path.Combine(dshDir, "src", "bin.ts"))],
            launch.NodeArgs);
        Assert.Equal([Path.GetFullPath(Path.Combine(dshDir, "src", "sdk-source.cordis.patch.yml"))], launch.Patches);
        Assert.Equal(
            Path.GetFullPath(Path.Combine(dshDir, "tsconfig.json")),
            launch.Environment["TSX_TSCONFIG_PATH"]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void SourceFallbackFailsLoudWhenAnyRequiredFileMissing(int presentCount)
    {
        var dshDir = Path.GetFullPath("/pkg/dsh");
        var reader = new MemoryReader(new() { [dshDir] = """{"version":"1.0.0","bin":"lib/bin.js"}""" });
        var required = new[]
        {
            Path.GetFullPath(Path.Combine(dshDir, "src", "bin.ts")),
            Path.GetFullPath(Path.Combine(dshDir, "src", "sdk-source.cordis.patch.yml")),
            Path.GetFullPath(Path.Combine(dshDir, "tsconfig.json")),
        };
        var present = new HashSet<string>(required.Take(presentCount), StringComparer.OrdinalIgnoreCase);

        var error = Assert.Throws<InvalidOperationException>(() =>
            SdkLaunchRules.ResolveNodeLaunch(
                reader, dshDir, ClientManifest, "file:///tsx-loader.mjs", path => present.Contains(path)));

        Assert.Contains("is missing its built executable", error.Message, StringComparison.Ordinal);
        Assert.Contains("complete source launch files", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("2")]
    [InlineData("2.0.0")]
    public void VersionMismatchFailsLoud(string dshVersion)
    {
        var dshDir = Path.GetFullPath("/pkg/dsh");
        var error = Assert.Throws<InvalidOperationException>(() =>
            SdkLaunchRules.ResolveDshBin(
                $$"""{"version":"{{dshVersion}}","bin":"bin.js"}""", ClientManifest, dshDir));

        Assert.Contains("requires the same dsh version, got " + dshVersion, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("null")]  // 无 bin
    [InlineData("{}")]    // bin 是对象但无 dsh 键（npm bin 对象形态的反向）
    [InlineData("\"\"")]  // 空字符串 bin
    public void ManifestWithoutUsableBinFailsLoud(string binJson)
    {
        var dshDir = Path.GetFullPath("/pkg/dsh");
        var error = Assert.Throws<InvalidOperationException>(() =>
            SdkLaunchRules.ResolveDshBin(
                $$"""{"version":"1.0.0","bin":{{binJson}}}""", ClientManifest, dshDir));

        Assert.Contains("declares no dsh executable", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ResolvesCallerRelativeInputsAndPreservesPatchOrder()
    {
        var caller = Path.GetFullPath("/tmp/sdk-caller");
        var nodeLaunch = new SdkNodeLaunch(
            [Path.GetFullPath(Path.Combine(caller, "bin", "dsh"))],
            [Path.GetFullPath(Path.Combine(caller, "builtin.yml"))],
            new Dictionary<string, string>());
        var options = new SdkLaunchOptions(
            Profile: "custom-sdk",
            Patches: ["./first.yml", "../second.yml"],
            DshHome: "./home",
            ProcessCwd: "./worker",
            Environment: new Dictionary<string, string?> { ["PATH"] = "/bin", ["DSH_HOME"] = "/stale" },
            InitializeTimeoutMs: 123,
            RequestTimeoutMs: 456,
            ShutdownTimeoutMs: 789,
            DisposeEofGraceMs: 12,
            DisposeGraceMs: 34);

        var launch = SdkLaunchRules.ResolveLaunch(options, caller, "/usr/bin/node", nodeLaunch);

        Assert.Equal("/usr/bin/node", launch.Command);
        Assert.Equal(
            new[]
            {
                Path.GetFullPath(Path.Combine(caller, "bin", "dsh")),
                "--profile", "custom-sdk",
                "--patch", Path.GetFullPath(Path.Combine(caller, "builtin.yml")),
                "--patch", Path.GetFullPath(Path.Combine(caller, "first.yml")),
                "--patch", Path.GetFullPath(Path.Combine(caller, "..", "second.yml")),
            },
            launch.Args);
        Assert.Equal(Path.GetFullPath(Path.Combine(caller, "worker")), launch.WorkingDirectory);
        Assert.Equal("dsh profile \"custom-sdk\"", launch.Description);
        Assert.Equal(123, launch.InitializeTimeoutMs);
        Assert.Equal(456, launch.RequestTimeoutMs);
        Assert.Equal(789, launch.ShutdownTimeoutMs);
        Assert.Equal(12, launch.DisposeEofGraceMs);
        Assert.Equal(34, launch.DisposeGraceMs);
        var env = launch.Environment();
        Assert.Equal("/bin", env["PATH"]);
        Assert.Equal(Path.GetFullPath(Path.Combine(caller, "home")), env["DSH_HOME"]);
    }

    [Fact]
    public void EnvironmentIsMaterializedLazilyAtCallTime()
    {
        var caller = Path.GetFullPath("/tmp/caller");
        var nodeLaunch = new SdkNodeLaunch(["/bin/dsh"], [], new Dictionary<string, string>());
        var explicitEnv = new Dictionary<string, string?> { ["MARKER"] = "before" };
        var launch = SdkLaunchRules.ResolveLaunch(
            new SdkLaunchOptions(DshBin: "/bin/dsh", Environment: explicitEnv),
            caller, "/usr/bin/node", nodeLaunch);

        // 构造后改显式环境字典：下游读到的必须是改后的值（上游 launch.spec.ts:132）。
        explicitEnv["MARKER"] = "after";
        Assert.Equal("after", launch.Environment()["MARKER"]);

        // 入口自带环境覆盖显式环境（TSX_TSCONFIG_PATH 之类的兼容键）。
        var withNodeEnv = SdkLaunchRules.ResolveLaunch(
            new SdkLaunchOptions(Environment: new Dictionary<string, string?> { ["K"] = "explicit" }),
            caller, "/usr/bin/node",
            new SdkNodeLaunch(["/bin/dsh"], [], new Dictionary<string, string> { ["K"] = "entry" }));
        Assert.Equal("entry", withNodeEnv.Environment()["K"]);
    }

    [Fact]
    public void DefaultsCarryTheInitializeTimeoutAndDescription()
    {
        var caller = Path.GetFullPath("/tmp/caller");
        var nodeLaunch = new SdkNodeLaunch(["/bin/dsh"], [], new Dictionary<string, string>());
        var launch = SdkLaunchRules.ResolveLaunch(new SdkLaunchOptions(), caller, "/usr/bin/node", nodeLaunch);

        Assert.Equal(SdkLaunchRules.DefaultInitializeTimeoutMs, launch.InitializeTimeoutMs);
        Assert.Equal(10_000, launch.InitializeTimeoutMs);
        Assert.Equal("dsh profile \"sdk\"", launch.Description);
        Assert.Null(launch.RequestTimeoutMs);
    }
}
