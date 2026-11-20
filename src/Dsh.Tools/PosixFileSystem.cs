using System.Diagnostics;
using System.Globalization;

namespace Dsh.Tools;

/// <summary>
/// 私有目录与私有文件所需的四个 POSIX 动作（上游 <c>shell-activity.ts</c> 用的
/// <c>mkdtempSync</c>／<c>writeFileSync(mode:0o600, flag:'wx')</c>／<c>readFileSync</c>／<c>rmSync(recursive)</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 为什么是一个接口而不是直接调 .NET 文件 API。</b> 这四件事在 Windows 上没有等价语义：
/// ① <c>mkdtempSync</c> 是「随机后缀 ＋ 独占建目录」；② <c>flag: 'wx'</c> 是「已存在就失败」；
/// ③ <c>mode: 0o600</c> 是权限位；④ <c>rmSync(recursive, force)</c> 是递归删除。
/// .NET 的 <c>Directory.CreateTempSubdirectory</c> 只覆盖 ①，<c>FileMode.CreateNew</c> 覆盖 ②，
/// 但 ③④ 在 Windows 上没有对等物（ACL 不是 mode）。
/// </para>
/// <para>
/// <b>所以真实实现走 <see cref="WslPosixFileSystem"/>（<c>wsl.exe</c> 子进程）。</b> 本机是 Windows、
/// 但 WSL 提供真 Linux 内核、真 <c>chmod</c>、真 symlink——判据在 Windows 上跑 .NET 测试，
/// 验的却是真 POSIX 语义。这是本仓对「POSIX 专属判据」的处理方式，不是跳过。
/// </para>
/// </remarks>
public interface IPosixFileSystem
{
    /// <summary>
    /// 建一个带随机后缀的私有目录（上游 <c>mkdtempSync(join(tmpdir(), prefix))</c>）。
    /// </summary>
    /// <param name="prefix">目录名前缀（调用方保证以分隔符结尾，或由实现补齐）。</param>
    /// <returns>建好的目录路径。</returns>
    string MakeTempDirectory(string prefix);

    /// <summary>
    /// 以 <c>0600</c> 权限、独占方式写一个文件（上游 <c>writeFileSync(path, data, { mode: 0o600, flag: 'wx' })</c>）。
    /// </summary>
    /// <param name="path">目标路径。</param>
    /// <param name="contents">文件内容（按 UTF-8 写）。</param>
    /// <exception cref="IOException">路径已存在（<c>wx</c> 语义），或写入失败。</exception>
    void WriteFileExclusive(string path, string contents);

    /// <summary>
    /// 读一个文本文件；读不到时返回空串（上游 <c>read()</c> 的 <c>catch { return '' }</c>）。
    /// </summary>
    /// <param name="path">目标路径。</param>
    /// <returns>文件内容；不存在或不可读时是空串。</returns>
    string ReadText(string path);

    /// <summary>
    /// 递归删除一个目录，失败可容忍（上游 <c>rmSync(dir, { recursive: true, force: true })</c>）。
    /// </summary>
    /// <param name="path">目录路径。</param>
    void RemoveTree(string path);
}

/// <summary>
/// 走 <c>wsl.exe</c> 子进程的真 POSIX 实现。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 每次调用起一个 <c>wsl.exe -e sh -c</c> 子进程。</b> 单次约 0.5 秒（实测），
/// 对判据够用；生产路径上这些动作本来就是一次性的（准备启动文件／读一次状态／拆一次目录）。
/// </para>
/// <para>
/// <b>⚠️ 路径要转成 WSL 视角。</b> 调用方给的是 WSL 内的路径（如 <c>/tmp/dsh-shell-xxx</c>），
/// 直接传给 <c>sh -c</c> 即可；若给的是 Windows 路径（<c>E:\...</c>），实现会转成
/// <c>/mnt/e/...</c>。这条转换只做一次、且只对盘符路径生效。
/// </para>
/// <para>
/// <b>⚠️ 参数经环境变量传递，不拼进命令串。</b> 把内容直接拼进 <c>sh -c</c> 的字符串会需要
/// 再做一次 shell 转义——那是「转义错一层就写坏文件」的经典坑。这里用 <c>DSH_ARG_*</c>
/// 环境变量把内容送进去，命令串里只出现 <c>"$DSH_ARG_X"</c>。
/// </para>
/// </remarks>
public sealed class WslPosixFileSystem : IPosixFileSystem
{
    private readonly string _distro;

    /// <summary>造一个 WSL 实现。</summary>
    /// <param name="distro">发行版名；<see langword="null"/> 表示默认发行版。</param>
    public WslPosixFileSystem(string? distro = null) => _distro = distro ?? string.Empty;

    /// <inheritdoc/>
    public string MakeTempDirectory(string prefix)
    {
        ArgumentNullException.ThrowIfNull(prefix);

        // mktemp -d 生成 700 权限的独占目录（与 Node 的 mkdtempSync 语义一致）。
        var template = ToWslPath(prefix) + "XXXXXX";
        var output = RunScript(
            "d=$(mktemp -d \"$DSH_ARG_TEMPLATE\") || exit 7; printf '%s' \"$d\"",
            [("DSH_ARG_TEMPLATE", template)]);

        var path = output.Trim();
        if (path.Length == 0)
        {
            throw new IOException($"could not create a private directory under {prefix}");
        }

        return path;
    }

    /// <inheritdoc/>
    public void WriteFileExclusive(string path, string contents)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(contents);

        // 0600 + 独占（noclobber）：set -C 让 `>` 在目标已存在时**失败**，与 flag:'wx' 同义。
        // ⚠️ 必须用 `>` 而不是 `>|`——`>|` 是**显式 clobber**，正好绕过 set -C 的保护，
        //    于是「已存在」被静默覆盖，wx 的拒绝语义整个消失（本判据实测抓出过这一点）。
        var output = RunScript(
            "set -C; umask 077; printf '%s' \"$DSH_ARG_CONTENTS\" > \"$DSH_ARG_PATH\" || exit 8",
            [("DSH_ARG_PATH", ToWslPath(path)), ("DSH_ARG_CONTENTS", contents)],
            checkExit: true);

        _ = output;
    }

    /// <inheritdoc/>
    public string ReadText(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        // 读不到给空串（上游 catch 的语义），所以这里允许非零退出。
        return RunScript(
            "cat -- \"$DSH_ARG_PATH\" 2>/dev/null || true",
            [("DSH_ARG_PATH", ToWslPath(path))]);
    }

    /// <inheritdoc/>
    public void RemoveTree(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        // force + recursive：失败可容忍，所以 `|| true`。
        RunScript(
            "rm -rf -- \"$DSH_ARG_PATH\" 2>/dev/null || true",
            [("DSH_ARG_PATH", ToWslPath(path))]);
    }

    /// <summary>
    /// 跑一段只读的 sh 脚本并返回 stdout（判据用来核权限位与存在性）。
    /// </summary>
    /// <param name="script">sh 脚本。</param>
    /// <returns>stdout。</returns>
    /// <remarks>
    /// <b>⚠️ 这是给判据的观察口，不是生产 API。</b> 「权限位是不是 600」「目录还在不在」这类
    /// 结论无法从四个动作的返回值里读出来，只能去问操作系统。所以留一个受 <c>internal</c>
    /// 约束的原始入口（`Dsh.Tools.Tests` 有 `InternalsVisibleTo`），而不是在判据里另起一个
    /// <c>Process.Start</c>——那会把「怎么起 WSL」写两遍。
    /// </remarks>
    internal string RunForTest(string script) => RunScript(script, []);

    /// <summary>
    /// 跑一段 sh 脚本并把参数经环境变量送进去（本程序集内的通用通道）。
    /// </summary>
    /// <param name="script">sh 脚本。</param>
    /// <param name="environment">要透传的 <c>DSH_ARG_*</c> 变量。</param>
    /// <param name="checkExit">非零退出是否抛。</param>
    /// <returns>stdout。</returns>
    /// <remarks>
    /// <b>⚠️ 参数必须走环境变量而不是拼进脚本串。</b> 落盘文件里可能有 NUL、换行、引号；
    /// 拼进 <c>sh -c</c> 就要再做一次 shell 转义，那是「转义错一层就写坏文件」的经典坑。
    /// </remarks>
    internal string RunWithEnvironment(
        string script,
        (string Name, string Value)[] environment,
        bool checkExit = false)
        => RunScript(script, environment, checkExit);

    /// <summary>把 Windows 盘符路径转成 WSL 视角（只对 <c>X:\...</c> 形式生效）。</summary>
    private static string ToWslPath(string path)
    {
        if (path.Length >= 2 && path[1] == ':' && char.IsLetter(path[0]))
        {
            var drive = char.ToLowerInvariant(path[0]);
            var rest = path[2..].Replace('\\', '/');
            return $"/mnt/{drive}{rest}";
        }

        return path.Replace('\\', '/');
    }

    /// <summary>跑一段 sh 脚本；环境变量承载参数。</summary>
    private string RunScript(
        string script,
        (string Name, string Value)[] environment,
        bool checkExit = false)
    {
        var startInfo = new ProcessStartInfo("wsl.exe")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        if (_distro.Length > 0)
        {
            startInfo.ArgumentList.Add("-d");
            startInfo.ArgumentList.Add(_distro);
        }

        startInfo.ArgumentList.Add("-e");
        startInfo.ArgumentList.Add("sh");
        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add(script);

        foreach (var (name, value) in environment)
        {
            startInfo.Environment[name] = value;
        }

        // WSL 只把显式设置的变量透传；要确保它们不被当成 Windows 侧变量屏蔽。
        startInfo.Environment["WSLENV"] = string.Join(
            ':',
            Array.ConvertAll(environment, entry => entry.Name));

        using var process = Process.Start(startInfo)
            ?? throw new IOException("could not start wsl.exe");

        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();

        if (checkExit && process.ExitCode != 0)
        {
            throw new IOException(
                $"wsl exited with {process.ExitCode.ToString(CultureInfo.InvariantCulture)}: {stderr.Trim()}");
        }

        return stdout;
    }
}
