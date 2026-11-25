namespace Dsh.Cli.Tests;

using Dsh.Boot.AppBoot;
using Dsh.Boot.Cmdline;
using Dsh.LaunchEnvironment;
using Dsh.Loader;

/// <summary>
/// `bin.ts` 的 catch 接线（上游 `catch (error) { if (!(error instanceof StartupError)) throw;
/// await reportStartupFailure(...); process.exit(1) }`）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 诊断本体的排版判据在 <c>Dsh.Boot.AppBoot.Tests/StartupReportingTests.cs</c>
/// （<c>C231</c> 已逐条判过），这里不重复。</b> 本文件只判**接线**：
/// CLI 把 <see cref="StartupError"/> 送进了诊断、退出码是 1、其它异常原样冒出去。
/// </para>
/// <para>
/// <b>⚠️ 错误的产生点用 `RunProfileSeams.Boot` 替身。</b> 那是这条错误在真实链路里的
/// 产生点（<c>boot</c> 的 catch 把失败聚成 <see cref="StartupError"/>）；
/// 判据不手搓调用序列，走 <see cref="DshCli.RunAsync"/> 的真路由。
/// </para>
/// </remarks>
public sealed class StartupFailureWiringTests
{
    private const string Version = "9.8.7";
    private const string Profile = "app";

    private static string NewHome()
    {
        var home = Path.GetFullPath(
            Path.Join(Path.GetTempPath(), "dsh-cli-wiring-" + Guid.NewGuid().ToString("n")));
        Directory.CreateDirectory(home);
        return home;
    }

    private static string NewAnchor(string home)
    {
        var install = Path.Join(home, "install");
        Directory.CreateDirectory(install);
        var anchor = Path.Join(install, "package.json");
        File.WriteAllText(anchor, "{}\n");
        return anchor;
    }

    private static LaunchEnvironmentSnapshot EmptyEnvironment() =>
        LaunchEnvironmentSnapshot.Create(
            [new LaunchEnvironmentLayer(
                LaunchEnvironmentSource.Process,
                new Dictionary<string, string>(StringComparer.Ordinal))]);

    [Fact]
    public async Task ASurfacedStartupErrorGoesThroughTheDiagnosticsAndExitsOne()
    {
        var home = NewHome();
        ProfileLayout.InitProfile(ProfileLayout.ResolveProfileDir(Profile, home), []);
        var anchor = NewAnchor(home);
        var terminal = new StringWriter();
        var failure = new StartupError(
            "required entry 'sdk' never activated",
            []);

        var code = await DshCli.RunAsync(
            ["--profile", Profile, "--install-anchor", anchor],
            new DshCliOptions(Version, EmptyEnvironment(), Home: home),
            new DshCliSeams
            {
                DiagnosticsWrite = text => terminal.WriteAsync(text),
                ProfileSeams = new RunProfileSeams
                {
                    Plugins = new PluginTable(),
                    Boot = _ => throw failure,
                },
            });

        // ⚠️ 上游 process.exit(1)。
        Assert.Equal(DshArgs.ExitUsage, code);

        // 终端第一句就是原始 message（报告排版 C231 已判，这里只钉"它真的进了诊断"）。
        Assert.Equal(failure.Message + "\n", terminal.ToString()[..(failure.Message.Length + 1)]);

        // 报告落进了 <home>/logs —— 接线的 home 参数真的传到了诊断。
        var logs = Path.Join(home, "logs");
        Assert.True(Directory.Exists(logs), "logs directory missing");
        Assert.NotEmpty(Directory.GetFiles(logs, "startup-*.log"));
    }

    [Fact]
    public async Task OtherErrorsBubbleUpUntouched()
    {
        var boom = new InvalidOperationException("the program is actually broken");
        var home = NewHome();
        ProfileLayout.InitProfile(ProfileLayout.ResolveProfileDir(Profile, home), []);

        // ⚠️ 必须先给锚点：没有它会在 Boot 之前就被 install-anchor 的用法错误拦下，
        //    抛的就不是 boom —— 那条判据会假绿（错误走的是另一条路）。
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => DshCli.RunAsync(
                ["--profile", Profile, "--install-anchor", NewAnchor(home)],
                new DshCliOptions(Version, EmptyEnvironment(), Home: home),
                new DshCliSeams
                {
                    ProfileSeams = new RunProfileSeams
                    {
                        Plugins = new PluginTable(),
                        Boot = _ => throw boom,
                    },
                }));

        Assert.Same(boom, failure);
    }
}
