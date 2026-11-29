namespace Dsh.Cli;

using System.Text;
using Dsh.AtomicWrite;
using Dsh.Boot.AppBoot;

/// <summary>
/// `N032` 之后 plugin 命名空间里**归 dsh 自己**的三条命令（上游 `plugin.ts` 的 `versionCommand`）。
/// </summary>
/// <remarks>
/// <b>它们必须在 pnpm 转发之前被认出来。</b> 一旦逐字转给 pnpm，`allow-version` 就会变成一次
/// 毫无意义的 `pnpm allow-version`，用户以为授权成功而实际上什么都没写。
/// 三条命令的参数边界与上游逐条一致：`--dsh-version` 只认第一次，`--accept-risk` 只有授权档认，
/// 第一个非旗标 token 是精确的 `包名@版本`，其余一律拒。
/// </remarks>
public static class PluginVersionCommands
{
    /// <summary>这个首 token 是不是 dsh 自有的 plugin 命令。</summary>
    public static bool IsDshCommand(string? first) =>
        first is "allow-version" or "revoke-version" or "version-exemptions";

    /// <summary>不是这三条时返回 <see langword="null"/>；是则跑完并返回退出码。</summary>
    /// <param name="profile">plugin 档解析出的 profile。</param>
    /// <param name="args">逐字转发的参数（首 token 是命令名）。</param>
    /// <param name="runtimeVersion">当前 dsh 版本（授权只能点名它）。</param>
    /// <param name="home">harness home；为空时现取。</param>
    /// <param name="stdout">正常输出通道。</param>
    /// <param name="stderr">告警与诊断通道。</param>
    public static async Task<int?> TryRunAsync(
        string profile,
        IReadOnlyList<string> args,
        string runtimeVersion,
        string? home,
        Func<string, Task> stdout,
        Func<string, Task> stderr,
        IAtomicFileSystem? fileSystem = null)
    {
        ArgumentNullException.ThrowIfNull(args);
        var command = args.Count == 0 ? null : args[0];
        if (!IsDshCommand(command))
        {
            return null;
        }

        try
        {
            var (packageVersion, targetVersion, acceptRisk) = Parse(command!, args);
            var dir = ProfileLayout.ResolveProfileDir(profile, home);
            Directory.CreateDirectory(dir);
            var manifest = Path.Join(dir, "package.json");

            if (profile == "desktop" && !File.Exists(manifest))
            {
                throw new InvalidOperationException(
                    "Open DeepSeek Harness Desktop once to initialize its profile, then fully quit it "
                    + "before running dsh plugin --profile desktop.");
            }

            if (profile != "desktop" && !File.Exists(manifest))
            {
                ProfileLayout.InitProfile(dir, ProfileLayout.DefaultBundles);
            }

            return await AtomicFile.WithFileLockAsync(
                manifest,
                async () =>
                {
                    var snapshot = ProfileCompatibility.Read(dir);
                    foreach (var warning in snapshot.Warnings)
                    {
                        await stderr($"dsh: warning: {warning}\n").ConfigureAwait(false);
                    }

                    if (command == "version-exemptions")
                    {
                        await stdout(RenderExemptions(snapshot)).ConfigureAwait(false);
                        return 0;
                    }

                    await ProfileCompatibility.SetVersionExemptionAsync(
                        dir, packageVersion!, targetVersion!, command == "allow-version",
                        acceptRisk, runtimeVersion, fileSystem).ConfigureAwait(false);
                    await stdout($"dsh: {command} {packageVersion} for DSH {targetVersion}\n")
                        .ConfigureAwait(false);
                    return 0;
                },
                new FileLockOptions { Wait = TimeSpan.FromSeconds(120) },
                fileSystem).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            await stderr($"dsh: {error}\n").ConfigureAwait(false);
            return 1;
        }
    }

    private static (string? Package, string? Runtime, bool AcceptRisk) Parse(
        string command, IReadOnlyList<string> args)
    {
        string? package = null;
        string? runtime = null;
        var accept = false;

        for (var index = 1; index < args.Count; index++)
        {
            var token = args[index];
            if (command == "allow-version" && token == "--accept-risk" && !accept)
            {
                accept = true;
                continue;
            }

            if (token == "--dsh-version" && runtime is null)
            {
                if (index + 1 >= args.Count)
                {
                    throw new InvalidOperationException("unexpected argument \"--dsh-version\"");
                }

                runtime = args[++index];
                continue;
            }

            if (token.StartsWith("--dsh-version=", StringComparison.Ordinal) && runtime is null)
            {
                runtime = token["--dsh-version=".Length..];
                continue;
            }

            if (!token.StartsWith('-', StringComparison.Ordinal) && package is null)
            {
                package = token;
                continue;
            }

            throw new InvalidOperationException($"unexpected argument {Quote(token)}");
        }

        if (command == "version-exemptions")
        {
            if (args.Count > 1)
            {
                throw new InvalidOperationException("usage: dsh plugin version-exemptions");
            }

            return (null, null, false);
        }

        if (package is null || runtime is null)
        {
            throw new InvalidOperationException(
                $"usage: dsh plugin {command} <package@version> --dsh-version <exact>"
                + (command == "allow-version" ? " --accept-risk" : string.Empty));
        }

        return (package, runtime, accept);
    }

    /// <summary>按上游 `JSON.stringify(exemptions, undefined, 2)` 手写有序 JSON（AOT 安全）。</summary>
    private static string RenderExemptions(ProfileCompatibility.Snapshot snapshot)
    {
        var entries = snapshot.Exemptions;
        if (entries.Count == 0)
        {
            return "{}\n";
        }

        var text = new StringBuilder("{\n");
        var index = 0;
        foreach (var (key, versions) in entries)
        {
            if (index++ > 0)
            {
                text.Append(",\n");
            }

            text.Append("  ").Append(Quote(key)).Append(": [\n");
            for (var cursor = 0; cursor < versions.Count; cursor++)
            {
                if (cursor > 0)
                {
                    text.Append(",\n");
                }

                text.Append("    ").Append(Quote(versions[cursor]));
            }

            text.Append("\n  ]");
        }

        return text.Append("\n}\n").ToString();
    }

    private static string Quote(string value) =>
        "\"" + System.Text.Json.JsonEncodedText.Encode(value).ToString() + "\"";
}
