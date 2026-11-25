namespace Dsh.Cli.Tests;

using Dsh.Boot.Cmdline;
using Dsh.LaunchEnvironment;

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
public sealed class DshCliTests
{
    private const string Version = "9.8.7";
    private const string Anchor = "C:/dsh/package.json";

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

    [Fact]
    public async Task ProfileBootIsExplicitlyNotWiredToTheCommandLine()
    {
        var failure = await Assert.ThrowsAsync<NotSupportedException>(
            () => DshCli.RunAsync(["--profile", "web"], Options(), new DshCliSeams()));

        Assert.Contains("N033", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SchemaDumpIsExplicitlyNotWiredToTheCommandLine()
    {
        var failure = await Assert.ThrowsAsync<NotSupportedException>(
            () => DshCli.RunAsync(
                ["--profile", "web", "--dump-config-schema"],
                Options(),
                new DshCliSeams()));

        Assert.Contains("N034", failure.Message, StringComparison.Ordinal);
        Assert.Contains("C229", failure.Message, StringComparison.Ordinal);
    }
}
