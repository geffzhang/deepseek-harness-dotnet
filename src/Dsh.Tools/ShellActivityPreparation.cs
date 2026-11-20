namespace Dsh.Tools;

/// <summary>
/// 私有 shell 生命周期文件的准备（上游 <c>shell-activity.ts</c> 的 <c>prepareShellActivity</c> 的落盘那半）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 判定与脚本内容在 §492 已落</b>（<see cref="ShellActivityIntegration.ShouldIntegrate"/>／
/// <see cref="ShellActivityIntegration.BashRcLines"/>／<see cref="ShellActivityIntegration.ZshEnvLines"/>）。
/// 本片补的是<strong>把它们真的写到私有目录里</strong>：<c>mkdtempSync</c> 建目录、<c>0600</c>＋<c>wx</c>
/// 写文件、失败时递归删目录再 rethrow。文件动作走 <see cref="IPosixFileSystem"/>。
/// </para>
/// <para>
/// <b>⚠️ 失败必须先删目录再抛。</b> 上游的 <c>catch { rmSync(directory, {recursive:true, force:true}); throw }</c>
/// 是**清理而非补救**：目录已经建出来了（<c>mkdtempSync</c> 是第一步），写脚本却失败了——不删就留下一个
/// 半成品私有目录，里面可能已经写进去一份 <c>0600</c> 的启动脚本，而调用方拿不到它的路径、永远清不掉。
/// </para>
/// <para>
/// <b>⚠️ bash 与 zsh 的返回值不同。</b> bash 换掉 argv（<c>[0, '--rcfile', rc, '-i']`），环境原样；
/// zsh 保留 argv，但把 <c>ZDOTDIR</c> 指向私有目录（并保留调用方的其它环境项）。两者都返回一个
/// <see cref="ShellActivityState"/> 给上层做状态观测。
/// </para>
/// </remarks>
public static class ShellActivityPreparation
{
    /// <summary>私有目录的临时区前缀（上游 <c>join(tmpdir(), 'dsh-shell-')</c>）。</summary>
    public const string TempPrefix = "/tmp/dsh-shell-";

    /// <summary>一次准备的结果：状态观测器 ＋ 实际启动参数。</summary>
    /// <param name="Activity">状态观测器（<see cref="ShellActivityState.Dispose"/> 负责清理）。</param>
    /// <param name="Launch">实际要用的 argv 与环境。</param>
    public sealed record Result(ShellActivityState Activity, ShellActivityLaunch Launch);

    /// <summary>
    /// 为一次受支持的交互式启动准备私有文件。
    /// </summary>
    /// <param name="spec">终端启动请求（只读 <c>Argv</c> 与 <c>ShellActivity</c>）。</param>
    /// <param name="environment">已脱敏的目标环境。</param>
    /// <param name="platform">执行平台。</param>
    /// <param name="fileSystem">文件动作的实现。</param>
    /// <returns>准备结果；不受支持时 <see langword="null"/>。</returns>
    /// <exception cref="ArgumentNullException">任一引用参数为 <see langword="null"/>。</exception>
    public static Result? Prepare(
        ShellActivitySpawnSpec spec,
        IReadOnlyDictionary<string, string> environment,
        string platform,
        IPosixFileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(platform);
        ArgumentNullException.ThrowIfNull(fileSystem);

        // ① 判定（§492 已落）：不支持就原样返回 undefined，一个文件都不建。
        if (!ShellActivityIntegration.ShouldIntegrate(spec, platform))
        {
            return null;
        }

        var shell = ShellActivityIntegration.ShellKindOf(spec.Argv[0]);
        if (shell is null)
        {
            return null;
        }

        // ② 建私有目录（mktemp -d 语义：随机后缀＋独占＋700）。
        var directory = fileSystem.MakeTempDirectory(TempPrefix);
        var activity = new ShellActivityState(directory, fileSystem);

        try
        {
            if (shell == ShellKind.Bash)
            {
                // ③ bash：写 bashrc，argv 换成 --rcfile 形式。
                var rc = JoinPosix(directory, "bashrc");
                fileSystem.WriteFileExclusive(
                    rc,
                    string.Join('\n', ShellActivityIntegration.BashRcLines(directory)));

                var argv = new List<string> { spec.Argv[0], "--rcfile", rc, "-i" };
                return new Result(
                    activity,
                    new ShellActivityLaunch(argv, new Dictionary<string, string>(environment, StringComparer.Ordinal)));
            }

            // ③ zsh：写 .zshenv，环境里的 ZDOTDIR 指向私有目录。
            var original = environment.TryGetValue("ZDOTDIR", out var zdotdir) ? zdotdir : null;
            fileSystem.WriteFileExclusive(
                JoinPosix(directory, ".zshenv"),
                string.Join('\n', ShellActivityIntegration.ZshEnvLines(directory, original)));

            var zshEnvironment = new Dictionary<string, string>(environment, StringComparer.Ordinal)
            {
                ["ZDOTDIR"] = directory,
            };
            return new Result(activity, new ShellActivityLaunch([.. spec.Argv], zshEnvironment));
        }
        catch (Exception)
        {
            // ④ 失败：先删私有目录再抛——留着就是一个清不掉的半成品。
            activity.Dispose();
            throw;
        }
    }

    private static string JoinPosix(string directory, string name) =>
        directory.EndsWith('/') ? directory + name : directory + "/" + name;
}
