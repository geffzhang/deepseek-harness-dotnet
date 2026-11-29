namespace Dsh.Cli.Tests;

using Dsh.Boot.Cmdline;
using Dsh.Cli;
using Dsh.LaunchEnvironment;

/// <summary>
/// `N032`：`dsh plugin` 的 argv 边界与转发路由（上游 `args.spec.ts` 四条 plugin 用例）。
/// </summary>
[Collection("CliConsole")]
public sealed class PluginForwardingTests
{
    private const string Version = "test-version";

    [Theory]
    [InlineData(new[] { "plugin", "--profile", "tui", "add", "turtle-ui" }, "tui", new[] { "add", "turtle-ui" })]
    [InlineData(new[] { "plugin", "--profile", "tui", "remove", "turtle-ui" }, "tui", new[] { "remove", "turtle-ui" })]
    [InlineData(new[] { "plugin", "--profile", "tui", "why", "@deepseek-ai/cordis" }, "tui", new[] { "why", "@deepseek-ai/cordis" })]
    [InlineData(new[] { "plugin", "--profile", "tui", "add", "--save-dev", "x" }, "tui", new[] { "add", "--save-dev", "x" })]
    [InlineData(new[] { "plugin", "--profile", "tui", "add", "--help" }, "tui", new[] { "add", "--help" })]
    [InlineData(new[] { "plugin", "--profile", "tui", "add", "-h", "--profile", "x" }, "tui", new[] { "add", "-h", "--profile", "x" })]
    [InlineData(new[] { "plugin", "--profile", "tui", "--filter", "x", "--profile", "y", "add", "z" }, "tui", new[] { "--filter", "x", "--profile", "y", "add", "z" })]
    public void T2407PnpmArgumentsAreForwardedVerbatim(string[] argv, string profile, string[] args)
    {
        var invocation = Assert.IsType<DshInvocation.PluginInvocation>(DshArgs.Parse(argv, Version));

        Assert.Equal(profile, invocation.Profile);
        Assert.Equal(args, invocation.Args);
    }

    [Theory]
    [InlineData("plugin", "--help")]
    [InlineData("plugin", "-h")]
    [InlineData("plugin", "--profile", "tui", "--help")]
    [InlineData("plugin", "--profile", "tui", "--filter", "x", "add", "--help")]
    public void T2408ForwarderHelpIsPrintedBeforePassthrough(params string[] argv)
    {
        var result = Exit(argv);

        Assert.Equal(DshArgs.ExitSuccess, result.Code);
        Assert.Contains("Usage: dsh plugin [options] [args...]", result.Output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("plugin", "add", "x", "--profile", "tui")]
    [InlineData("plugin", "--filter", "x", "add", "--profile", "tui")]
    [InlineData("plugin", "--profile", "tui")]
    [InlineData("plugin", "--profile", "", "add", "x")]
    [InlineData("plugin", "--profile", "desktop", "add", "x")]
    public void T2409MalformedForwardingFailsLoudly(params string[] argv)
    {
        Assert.Equal(DshArgs.ExitUsage, Exit(argv).Code);
    }

    [Theory]
    [InlineData("desktop")]
    [InlineData("Desktop")]
    [InlineData("DESKTOP")]
    public void T2410DesktopProfileIsOnlyAvailableToTheInstalledCarrier(string profile)
    {
        var argv = new[] { "plugin", "--profile", profile, "add", "example-plugin" };

        var allowed = Assert.IsType<DshInvocation.PluginInvocation>(
            DshArgs.Parse(argv, Version, manageDesktopProfile: true));
        Assert.Equal("desktop", allowed.Profile);
        Assert.Equal(new[] { "add", "example-plugin" }, allowed.Args);
        Assert.Equal(DshArgs.ExitUsage, Exit(argv).Code);
    }

    [Fact]
    public async Task T2411RunAsyncRoutesToThePluginCarrierWithTheResolvedProfileDir()
    {
        var home = Path.Combine(Path.GetTempPath(), $"dsh-plugin-{Guid.NewGuid():N}");
        DshInvocation.PluginInvocation? captured = null;
        var capturedDir = string.Empty;
        var options = new DshCliOptions(
            Version,
            LaunchEnvironmentSnapshot.Create(
                [new LaunchEnvironmentLayer(
                    LaunchEnvironmentSource.Process,
                    new Dictionary<string, string>(StringComparer.Ordinal))]),
            Home: home);

        var code = await DshCli.RunAsync(
            ["plugin", "--profile", "tui", "add", "x"],
            options,
            new DshCliSeams
            {
                Plugin = (invocation, dir) =>
                {
                    captured = invocation;
                    capturedDir = dir;
                    return Task.FromResult(42);
                },
            });

        Assert.Equal(42, code);
        Assert.NotNull(captured);
        Assert.Equal("tui", captured.Profile);
        Assert.Equal(new[] { "add", "x" }, captured.Args);
        Assert.Equal(Path.Combine(home, "profiles", "tui"), capturedDir);
    }

    private sealed record ExitResult(int Code, string Output, string Error);

    private static ExitResult Exit(params string[] argv)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var previousOut = CmdlineInternals.Out;
        var previousError = CmdlineInternals.Error;

        CmdlineInternals.Out = output;
        CmdlineInternals.Error = error;
        try
        {
            _ = DshArgs.Parse(argv, Version);
            throw new InvalidOperationException($"expected [{string.Join(", ", argv)}] to exit");
        }
        catch (AppExitRequestedException exit)
        {
            return new ExitResult(exit.Code, output.ToString(), error.ToString());
        }
        finally
        {
            CmdlineInternals.Out = previousOut;
            CmdlineInternals.Error = previousError;
        }
    }
}
