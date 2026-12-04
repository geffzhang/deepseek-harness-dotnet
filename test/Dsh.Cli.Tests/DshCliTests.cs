namespace Dsh.Cli.Tests;

using System.Diagnostics;

using Dsh.Boot.Cmdline;
using Dsh.LaunchEnvironment;
using Dsh.Boot.AppBoot;
using Dsh.Loader;

/// <summary>端到端夹具用的 bundle 包名（与 <c>RunDumpConfigTests</c> 同一形状）。</summary>
internal static class DshCliFixture
{
    public const string BundleName = "dsh-cli-e2e-bundle";
}

/// <summary>
/// <see cref="DshCli.RunAsync"/> 的行为测试（上游 <c>apps/cli/src/bin.ts</c> 的 <c>runCli</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 判据打的是"分发"，不是"执行"。</b> 通过 <see cref="DshCliSeams.DumpConfig"/> 截获
/// 转发出去的 <see cref="DumpConfigCall"/>，逐字段检查 argv 的每一段到了该去的地方。
/// 真把一棵 profile 树渲染出来是 <c>RunDumpConfigTests</c> 的事 —— 两层判据不互相替代。
/// </para>
/// <para>
/// <b>⚠️ <c>--install-anchor</c> 是本仓特有的旗标，上游没有。</b> 上游从模块级
/// <c>INSTALL_ANCHOR</c> 常量取；本仓按 <c>C193</c> 选②把它变成宿主传入的配置。
/// 这个旗标 <see cref="DshArgs"/> **不认识**，所以必须在解析之前摘掉 ——
/// 判据里专门有一条把「摘」和「解析」绑在一起（否则摘掉后顺序错了也会全绿）。
/// </para>
/// <para>
/// <b>⚠️ 两档 fail-loud 也是能力边界的判据。</b> 它们不是"还没来得及写"的占位，
/// 而是防止静默退化：给了 <c>--dump-config-schema</c> 却去启动 profile，
/// 用户会以为自己拿到了 schema。按 <c>N033</c>／<c>N034</c> 如实记账。
/// </para>
/// </remarks>
[Collection("CliConsole")]
public sealed class DshCliTests
{
    private const string Version = "9.8.7";
    private const string Anchor = "C:/dsh/package.json";
    private const string BundleName = DshCliFixture.BundleName;

    private static LaunchEnvironmentSnapshot Environment(params (string Name, string Value)[] values)
    {
        var map = values.ToDictionary(
            static pair => pair.Name,
            static pair => pair.Value,
            StringComparer.Ordinal);

        return LaunchEnvironmentSnapshot.Create(
            [new LaunchEnvironmentLayer(LaunchEnvironmentSource.Process, map)]);
    }

    private static DshCliOptions Options(params (string Name, string Value)[] values) =>
        new(Version, Environment(values));

    /// <summary>捕获退出码与 stderr（判据要钉**为什么**被拒，不只是"被拒了"）。</summary>
    private static async Task<(int Code, string Error)> ExitWithError(params string[] argv)
    {
        var stderr = new StringWriter();
        var previous = CmdlineInternals.Error;
        CmdlineInternals.Error = stderr;
        try
        {
            var code = await DshCli.RunAsync(argv, Options(), new DshCliSeams());
            return (code, stderr.ToString());
        }
        finally
        {
            CmdlineInternals.Error = previous;
        }
    }

    // ── ① 转发的每一段都逐字到达 ────────────────────────────────────────────

    [Fact]
    public async Task ForwardsTheDumpConfigInvocationVerbatim()
    {
        DumpConfigCall? observed = null;
        var options = new DshCliOptions(
            Version,
            Environment((InstallAnchorSource.VariableName, "C:/env/package.json")),
            Home: "/custom/home",
            BinName: "probe-dsh");

        var code = await DshCli.RunAsync(
            [
                "--install-anchor", Anchor,
                "--profile", "rescue",
                "--from-default-profile", "web",
                "--patch", "a.yml",
                "--patch", "b.yml",
                "--dump-config",
            ],
            options,
            new DshCliSeams { DumpConfig = call => observed = call });

        Assert.Equal(0, code);
        var call = Assert.IsType<DumpConfigCall>(observed);

        // ⚠️ 逐字段断言：DumpConfigCall 也带 IReadOnlyList，不能用 record 相等（§640）。
        Assert.Equal("rescue", call.Profile);
        Assert.Equal("web", call.FromDefaultProfile);
        Assert.False(call.DefaultOnly);
        Assert.Equal(["a.yml", "b.yml"], call.Patches);
        Assert.Equal(Anchor, call.InstallAnchor);
        Assert.Equal(Version, call.RuntimeVersion);
        Assert.Equal("/custom/home", call.Home);
        Assert.Equal("probe-dsh", call.BinName);
    }

    [Fact]
    public async Task ForwardsAOrdinaryDumpWithDefaultBinName()
    {
        DumpConfigCall? observed = null;

        var code = await DshCli.RunAsync(
            ["--profile", "web", "--dump-config"],
            Options((InstallAnchorSource.VariableName, Anchor)),
            new DshCliSeams { DumpConfig = call => observed = call });

        Assert.Equal(0, code);
        var call = Assert.IsType<DumpConfigCall>(observed);
        Assert.Equal("web", call.Profile);
        Assert.False(call.DefaultOnly);
        Assert.Empty(call.Patches);
        Assert.Equal(RunDumpConfig.BinName, call.BinName);
    }

    [Fact]
    public async Task ForwardsDefaultOnlyWithoutAnyPatchOverlay()
    {
        DumpConfigCall? observed = null;

        // ⚠️ `--dump-default-config` 与 `--patch` 互斥（上游明确拒绝），
        //    所以 defaultOnly 这一档必须单独造合法输入。
        var code = await DshCli.RunAsync(
            ["--profile", "web", "--dump-default-config"],
            Options((InstallAnchorSource.VariableName, Anchor)),
            new DshCliSeams { DumpConfig = call => observed = call });

        Assert.Equal(0, code);
        var call = Assert.IsType<DumpConfigCall>(observed);
        Assert.True(call.DefaultOnly);
        Assert.Empty(call.Patches);
    }

    // ── ② install-anchor 的提取 ─────────────────────────────────────────────

    [Fact]
    public async Task ExtractsInstallAnchorWithEqualsAndKeepsTheRestInOrder()
    {
        DumpConfigCall? observed = null;

        var code = await DshCli.RunAsync(
            [
                "--profile", "web",
                InstallAnchorSource.FlagName + "=" + Anchor,
                "--patch", "a.yml",
                "--dump-config",
            ],
            Options(),
            new DshCliSeams { DumpConfig = call => observed = call });

        Assert.Equal(0, code);
        var call = Assert.IsType<DumpConfigCall>(observed);
        Assert.Equal(Anchor, call.InstallAnchor);

        // ⚠️ 这一条专钉"摘掉之后其余 token 保持原序"：
        //    把 anchor 换成占位符再塞回原位会让 --patch 越过边界，patches 变空。
        Assert.Equal(["a.yml"], call.Patches);
        Assert.Equal("web", call.Profile);
    }

    [Fact]
    public async Task ExtractsInstallAnchorBeforeLauncherFlags()
    {
        DumpConfigCall? observed = null;

        var code = await DshCli.RunAsync(
            [InstallAnchorSource.FlagName, Anchor, "web", "--dump-config"],
            Options(),
            new DshCliSeams { DumpConfig = call => observed = call });

        Assert.Equal(0, code);
        Assert.Equal(Anchor, Assert.IsType<DumpConfigCall>(observed).InstallAnchor);
        Assert.Equal("web", Assert.IsType<DumpConfigCall>(observed).Profile);
    }

    [Theory]
    [InlineData("--install-anchor")]
    [InlineData("--install-anchor", "--profile")]
    public async Task RejectsMissingInstallAnchorValue(params string[] argv)
    {
        var code = await DshCli.RunAsync(argv, Options(), new DshCliSeams());
        Assert.Equal(DshArgs.ExitUsage, code);
    }

    [Theory]
    [InlineData("--install-anchor", "a", "--install-anchor", "b")]
    [InlineData("--install-anchor=a", "--install-anchor=b")]
    public async Task RejectsRepeatedInstallAnchor(params string[] argv)
    {
        // ⚠️ 不能只断言退出码：不认 `=` 形态的错法会让同一条 argv 走到
        //    "缺 profile" 那条拒绝路径，也返回 1 —— 判据会假绿。
        //    必须钉住**原因**：这句文案只由重复检测产生。
        var (code, error) = await ExitWithError(argv);
        Assert.Equal(DshArgs.ExitUsage, code);
        Assert.Contains("may be given only once", error, StringComparison.Ordinal);
    }

    // ── ③ 来源优先级：旗标 > 进程环境；都不给就响亮失败 ──────────────────────

    [Fact]
    public async Task ExplicitFlagWinsOverTheProcessEnvironment()
    {
        DumpConfigCall? observed = null;

        await DshCli.RunAsync(
            ["--profile", "web", "--dump-config", "--install-anchor", Anchor],
            Options((InstallAnchorSource.VariableName, "C:/env/package.json")),
            new DshCliSeams { DumpConfig = call => observed = call });

        Assert.Equal(Anchor, Assert.IsType<DumpConfigCall>(observed).InstallAnchor);
    }

    [Fact]
    public async Task EnvironmentSuppliesTheAnchorWhenTheFlagIsAbsent()
    {
        DumpConfigCall? observed = null;

        await DshCli.RunAsync(
            ["--profile", "web", "--dump-config"],
            Options((InstallAnchorSource.VariableName, Anchor)),
            new DshCliSeams { DumpConfig = call => observed = call });

        Assert.Equal(Anchor, Assert.IsType<DumpConfigCall>(observed).InstallAnchor);
    }

    [Fact]
    public async Task FailsLoudWhenNeitherFlagNorEnvironmentGivesAnAnchor()
    {
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => DshCli.RunAsync(
                ["--profile", "web", "--dump-config"],
                Options(),
                new DshCliSeams()));

        Assert.Equal(InstallAnchorSource.MissingMessage, failure.Message);
    }

    // ── ④ 帮助与版本：退出码从 DshArgs 原样透传 ──────────────────────────────

    [Theory]
    [InlineData("-h", DshArgs.ExitSuccess)]
    [InlineData("--help", DshArgs.ExitSuccess)]
    [InlineData("-V", DshArgs.ExitSuccess)]
    [InlineData("--version", DshArgs.ExitSuccess)]
    [InlineData("--bogus", DshArgs.ExitUsage)]
    public async Task PassesThroughTheExitCodeFromArgumentParsing(string flag, int expected)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var previousOut = CmdlineInternals.Out;
        var previousError = CmdlineInternals.Error;
        CmdlineInternals.Out = stdout;
        CmdlineInternals.Error = stderr;
        try
        {
            var code = await DshCli.RunAsync([flag], Options(), new DshCliSeams());
            Assert.Equal(expected, code);
        }
        finally
        {
            CmdlineInternals.Out = previousOut;
            CmdlineInternals.Error = previousError;
        }
    }

    // ── ⑤ 两档未接：显式失败，不静默退化 ────────────────────────────────────

    // ── ⑤ profile 档：转发逐字 ＋ 生产路径等应用自己的退出请求 ────────────────

    [Fact]
    public async Task ForwardsTheProfileInvocationVerbatim()
    {
        // ⚠️ 这是 profile 路由唯一可靠的观察面：`RunProfileSeams.Boot` 只看得到 boot 的参数，
        //    看不到路由塞进去的 profile／patches／args —— 所以从 `Profile` 委托拿原始 options。
        RunProfileOptions? observed = null;
        var options = new DshCliOptions(
            Version,
            Environment((InstallAnchorSource.VariableName, "C:/env/package.json")),
            Home: "/custom/home");

        var code = await DshCli.RunAsync(
            [
                "--install-anchor", Anchor,
                "rescue",
                "--from-default-profile", "web",
                "--patch", "a.yml",
                "task", "words",
            ],
            options,
            new DshCliSeams
            {
                Profile = (profileOptions, _) =>
                {
                    observed = profileOptions;
                    return Task.FromResult(7);
                },
            });

        // 替身返回什么，进程退出码就是什么 —— 路由不掺自己的意见。
        Assert.Equal(7, code);
        var call = Assert.IsType<RunProfileOptions>(observed);
        Assert.Equal("rescue", call.Profile);
        Assert.Equal(Anchor, call.InstallAnchor);
        Assert.Equal(Version, call.RuntimeVersion);
        Assert.Equal(["a.yml"], call.PatchFiles);
        Assert.Equal(["task", "words"], call.Args);
        Assert.Equal("web", call.FromDefaultProfile);
        Assert.Equal("/custom/home", call.Home);
    }

    // ── ⑥ dump-config 真进程端到端 ──────────────────────────────────────────

    /// <summary>
    /// schema 档仍是显式失败（<c>N034</c>）：那条边界的判据跟着行为走，
    /// <c>profile</c> 档接上了它就退场，schema 档没接它就留下。
    /// </summary>
    [Fact]
    public async Task SchemaDumpIsWiredToTheCommandLine()
    {
        DumpConfigSchemaCall? captured = null;
        var code = await DshCli.RunAsync(
            ["--profile", "web", "--dump-config-schema"],
            Options((InstallAnchorSource.VariableName, Anchor)),
            new DshCliSeams
            {
                DumpConfigSchema = call =>
                {
                    captured = call;
                    return Task.FromResult(42);
                },
            });

        Assert.Equal(42, code);
        Assert.NotNull(captured);
        Assert.Equal("web", captured.Profile);
        Assert.Empty(captured.Patches);
        Assert.Equal(Anchor, captured.InstallAnchor);
    }

    /// <summary>
    /// 从判据进程启动**真的** <c>Dsh.Cli.exe</c>，走 <c>Main → DshCli → RunDumpConfig</c> 全链。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>为什么需要这条（替身判据替代不了）。</b> <see cref="Program.Main"/> 里的三件事
    /// （stdout 的 BOM、进程层环境快照、退出码交回进程）没有任何用例直接跑到 ——
    /// 判据打的是分发，这一条打的是<b>产品确实能启动并产出正确字节</b>。
    /// </para>
    /// <para>
    /// <b>期望不是手写的。</b> 先在判据进程里用同一份夹具调 <see cref="RunDumpConfig.Run"/>
    /// 生成期望文本，再断言 exe 的 stdout 与它逐字节一致 ——
    /// 两条路径共享下游但管道不同，比的是"管道不丢字节、不改编码"。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task RunsDumpConfigEndToEndThroughTheRealExecutable()
    {
        var home = NewHome();
        NewProfile(home, "custom");
        var anchor = NewInstallAnchor(home);

        var expected = new StringWriter();
        RunDumpConfig.Run(
            "custom", defaultOnly: false, patches: [], fromDefaultProfile: null,
            installAnchor: anchor, runtimeVersion: Version,
            output: expected, home: home, binName: "dsh");

        var start = new ProcessStartInfo(LocateCliExecutable())
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add("--profile");
        start.ArgumentList.Add("custom");
        start.ArgumentList.Add("--dump-config");
        start.ArgumentList.Add("--install-anchor");
        start.ArgumentList.Add(anchor);
        start.EnvironmentVariables["DSH_HOME"] = home;

        using var process = Process.Start(start)
            ?? throw new InvalidOperationException("the CLI executable did not start");
        var stdout = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();

        Assert.Equal(0, process.ExitCode);
        Assert.Equal(expected.ToString(), stdout);
    }

    /// <summary>定位被测的 CLI 可执行文件（与测试输出同一棵构建树）。</summary>
    private static string LocateCliExecutable()
    {
        var configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent?.Name
            ?? throw new InvalidOperationException("Could not infer the test build configuration");
        var candidate = Path.GetFullPath(Path.Join(
            AppContext.BaseDirectory,
            "..", "..", "..", "..", "..",
            "src", "Dsh.Cli", "bin", configuration, "net11.0", "Dsh.Cli.exe"));
        Assert.True(File.Exists(candidate), "CLI executable not built: " + candidate);
        return candidate;
    }

    /// <summary>造一个临时 home（端到端夹具；用完即删）。</summary>
    private static string NewHome()
    {
        var home = Path.GetFullPath(
            Path.Join(Path.GetTempPath(), "dsh-cli-e2e-" + Guid.NewGuid().ToString("n")));
        Directory.CreateDirectory(home);
        return home;
    }

    /// <summary>在 home 里造一个具名 profile（清单 ＋ 一个 bundle）。</summary>
    private static void NewProfile(string home, string name)
    {
        var dir = ProfileLayout.ResolveProfileDir(name, home);
        ProfileLayout.InitProfile(dir, [BundleName]);
    }

    /// <summary>造一个安装锚点，并在它下面装一个带真实补丁的 bundle 包。</summary>
    private static string NewInstallAnchor(string home)
    {
        var installDir = Path.Join(home, "install");
        Directory.CreateDirectory(installDir);
        var anchor = Path.Join(installDir, ProfileLayout.ManifestFileName);
        File.WriteAllText(anchor, "{}\n");

        var packageDir = Path.Join(installDir, "node_modules", BundleName);
        Directory.CreateDirectory(packageDir);

        File.WriteAllText(
            Path.Join(packageDir, "bundle.patch.yml"),
            $"- insert:\n    - id: {BundleName}-row\n      name: '@scope/{BundleName}'\n");
        File.WriteAllText(
            Path.Join(packageDir, ProfileLayout.ManifestFileName),
            "{\"name\":\"" + BundleName + "\",\"version\":\"1.0.0\","
            + "\"dsh\":{\"bundle\":{\"patch\":\"./bundle.patch.yml\"}}}");
        return anchor;
    }
}
