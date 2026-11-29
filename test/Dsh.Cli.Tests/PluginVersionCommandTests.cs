namespace Dsh.Cli.Tests;

using Dsh.Cli;
using Dsh.LaunchEnvironment;

/// <summary>
/// `C406`：plugin 命名空间里三条 dsh 自有命令（上游 `plugin.ts` 的 `versionCommand`）。
/// </summary>
public sealed class PluginVersionCommandTests
{
    private const string Runtime = "9.9.9";
    private const string Package = "plugin@1.2.3";
    private const string VersionFlag = "--dsh-version";

    [Fact]
    public async Task T2412ExemptionTableStartsEmpty()
    {
        using var home = new TempHome();
        var (code, output, error) = await Run(home.Path, ["version-exemptions"]);

        Assert.Equal(0, code);
        Assert.Equal("{}\n", output);
        Assert.Equal(string.Empty, error);
    }

    [Fact]
    public async Task T2413AllowAndRevokeWriteTheExactVersionGrant()
    {
        using var home = new TempHome();

        var unsafeCall = await Run(home.Path, ["allow-version", Package, VersionFlag, Runtime]);
        Assert.Equal(1, unsafeCall.Code);
        Assert.Contains("--accept-risk", unsafeCall.Error, StringComparison.Ordinal);

        var allowed = await Run(home.Path, ["allow-version", Package, VersionFlag, Runtime, "--accept-risk"]);
        Assert.Equal(0, allowed.Code);
        Assert.Contains($"dsh: allow-version {Package} for DSH {Runtime}", allowed.Output, StringComparison.Ordinal);

        var listed = await Run(home.Path, ["version-exemptions"]);
        Assert.Contains(Package, listed.Output, StringComparison.Ordinal);
        Assert.Contains(Runtime, listed.Output, StringComparison.Ordinal);

        var revoked = await Run(home.Path, ["revoke-version", Package, VersionFlag, Runtime]);
        Assert.Equal(0, revoked.Code);
        var after = await Run(home.Path, ["version-exemptions"]);
        Assert.Equal("{}\n", after.Output);
    }

    [Fact]
    public async Task T2414DesktopProfileRequiresTheApplicationToHaveInitializedIt()
    {
        using var home = new TempHome();
        var (code, _, error) = await Run(home.Path, ["version-exemptions"], profile: "desktop");

        Assert.Equal(1, code);
        Assert.Contains("Open DeepSeek Harness Desktop once", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task T2415DshOwnedCommandsNeverReachThePnpmCarrier()
    {
        using var home = new TempHome();
        var options = new DshCliOptions(
            "test-version",
            LaunchEnvironmentSnapshot.Create(
                [new LaunchEnvironmentLayer(
                    LaunchEnvironmentSource.Process,
                    new Dictionary<string, string>(StringComparer.Ordinal))]),
            Home: home.Path);

        var code = await DshCli.RunAsync(
            ["plugin", "--profile", "tui", "version-exemptions"],
            options,
            new DshCliSeams
            {
                Plugin = (_, _) => throw new InvalidOperationException("pnpm carrier must not be called"),
            });

        Assert.Equal(0, code);
    }

    private static async Task<(int Code, string Output, string Error)> Run(
        string home,
        string[] args,
        string profile = "tui")
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var code = await PluginVersionCommands.TryRunAsync(
            profile,
            args,
            Runtime,
            home,
            text => { output.Write(text); return Task.CompletedTask; },
            text => { error.Write(text); return Task.CompletedTask; });
        return (code!.Value, output.ToString(), error.ToString());
    }
}
