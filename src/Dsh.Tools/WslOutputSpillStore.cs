namespace Dsh.Tools;

/// <summary>
/// <see cref="IOutputSpillStore"/> 的真 POSIX 实现：走 <c>wsl.exe</c>，复用
/// <see cref="WslPosixFileSystem"/> 的脚本通道。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 为什么是「每次写都追加」而不是「持有一个句柄」。</b> <c>wsl.exe</c> 子进程是无状态的：
/// 起一个进程打开文件、再起另一个进程写，那个描述符早就没了。<c>IOutputSpillStore</c> 的
/// <c>handle</c> 在本实现里是<strong>路径</strong>，<c>Write</c> 用 <c>&gt;&gt;</c> 追加。
/// </para>
/// <para>
/// <b>语义等价不变的部分：</b> <c>Open</c> 仍然是<strong>独占创建</strong>（<c>set -C</c> ＋ <c>&gt;</c>，
/// 已存在就失败，symlink 也算），权限位仍是 <c>0600</c>；<c>Close</c> 在这里是 no-op（每次追加写完
/// 描述符就已经关了，不存在「关失败」）；<c>Remove</c> 仍是失败可容忍的删。
/// </para>
/// <para>
/// <b>⚠️ 一处真实的语义收窄（如实记账）。</b> 上游 <c>closeSync</c> 失败会让 <c>spillPath</c>
/// 从结果里撤掉（「落盘不可信」）；本实现没有长期描述符，于是那个失败模式<strong>不存在</strong>
/// ——它变成「每次 <c>Write</c> 都可能失败」，而失败会走 <c>Discard</c>，后果相同（撤路径＋删文件）。
/// 不是降低标准，是把同一个故障面挪到了更早的观测点。
/// </para>
/// </remarks>
public sealed class WslOutputSpillStore : IOutputSpillStore
{
    private readonly WslPosixFileSystem _fileSystem;
    private readonly string _directory;

    /// <summary>造一个真 POSIX 落盘 store。</summary>
    /// <param name="directory">落盘目录（POSIX 路径）。</param>
    /// <param name="fileSystem">脚本通道；缺省新建一个。</param>
    public WslOutputSpillStore(string directory, WslPosixFileSystem? fileSystem = null)
    {
        ArgumentNullException.ThrowIfNull(directory);
        _directory = directory.EndsWith('/') ? directory[..^1] : directory;
        _fileSystem = fileSystem ?? new WslPosixFileSystem();
    }

    /// <inheritdoc/>
    public object? Open(string fileName, out string? path, out Exception? failure)
    {
        ArgumentNullException.ThrowIfNull(fileName);

        var full = _directory + "/" + fileName;

        // 独占创建 + 0600：set -C 让 `>` 在已存在时失败（symlink 也算），
        // umask 077 让新建文件落到 600。`>|` 会绕过 noclobber，绝不能用。
        var stdout = _fileSystem.RunWithEnvironment(
            "set -C; umask 077; : > \"$DSH_ARG_PATH\" 2>&1 && echo OK || echo FAIL",
            [("DSH_ARG_PATH", full)]);

        if (!stdout.Contains("OK", StringComparison.Ordinal))
        {
            path = null;
            failure = new IOException($"could not create the spill file exclusively: {stdout.Trim()}");
            return null;
        }

        path = full;
        failure = null;
        return full; // handle 就是路径。
    }

    /// <inheritdoc/>
    public bool Write(object handle, ReadOnlySpan<byte> bytes, out Exception? failure)
    {
        ArgumentNullException.ThrowIfNull(handle);

        var full = (string)handle;
        // 追加写；字节经 base64 送进去，避免 NUL 与换行在环境变量里被截断。
        var payload = Convert.ToBase64String(bytes);
        var stdout = _fileSystem.RunWithEnvironment(
            "printf '%s' \"$DSH_ARG_B64\" | base64 -d >> \"$DSH_ARG_PATH\" 2>&1 && echo OK || echo FAIL",
            [("DSH_ARG_PATH", full), ("DSH_ARG_B64", payload)]);

        if (!stdout.Contains("OK", StringComparison.Ordinal))
        {
            failure = new IOException($"could not append to the spill file: {stdout.Trim()}");
            return false;
        }

        failure = null;
        return true;
    }

    /// <inheritdoc/>
    public bool Close(object handle)
    {
        // 无长期描述符：每次追加写完就已关闭，不存在「关失败」。
        _ = handle;
        return true;
    }

    /// <inheritdoc/>
    public void Remove(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        // force + recursive 的容忍度：删不掉也只是一点残留，绝不让它冒出去。
        _fileSystem.RunWithEnvironment("rm -f -- \"$DSH_ARG_PATH\" 2>/dev/null || true", [("DSH_ARG_PATH", path)]);
    }
}
