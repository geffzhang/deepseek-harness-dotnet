namespace Dsh.Tools;

/// <summary>
/// 私有落盘目录的懒建与清理（上游 <c>output.ts</c> 的 <c>privateSpillDir()</c> 与它的 exit 监听）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 懒建：第一个溢出才建目录。</b> 上游 <c>defaultSpillDir ??= mkdtempSync(...)</c>——大多数 spawn
/// 根本不溢出，提前建目录等于给每个子进程留一份空目录。
/// </para>
/// <para>
/// <b>⚠️ 退出时只在「目录还空着」时才删。</b> 上游注释写明：一个从没落过盘的目录是空的、删它安全；
/// 而装着已完成落盘文件的目录<strong>要留着</strong>（内容还在被外部读取）。所以清理用
/// <c>rmdir</c>（非递归）——目录非空时它自然失败，正好是想要的语义。
/// </para>
/// <para>
/// <b>⚠️ 失败必须完全吞掉。</b> <c>ENOENT</c>／<c>ENOTEMPTY</c>／<c>EBUSY</c>／<c>EPERM</c> 任何一种
/// 改变退出码都是坏结果：清理是 best-effort，宿主退出不能被它拖住。
/// </para>
/// </remarks>
public sealed class PrivateSpillDirectory
{
    /// <summary>目录前缀（上游 <c>join(tmpdir(), 'dsh-subprocess-')</c>）。</summary>
    public const string TempPrefix = "/tmp/dsh-subprocess-";

    private readonly WslPosixFileSystem _fileSystem;
    private string? _directory;

    /// <summary>造一个懒建目录。</summary>
    /// <param name="fileSystem">脚本通道；缺省新建一个。</param>
    public PrivateSpillDirectory(WslPosixFileSystem? fileSystem = null)
        => _fileSystem = fileSystem ?? new WslPosixFileSystem();

    /// <summary>这个目录建过没有（上游 <c>defaultSpillDir !== undefined</c>）。</summary>
    public bool Created => _directory is not null;

    /// <summary>当前目录路径；还没建就是 <see langword="null"/>。</summary>
    public string? Directory => _directory;

    /// <summary>
    /// 取（必要时建）私有目录。
    /// </summary>
    /// <returns>目录的 POSIX 路径。</returns>
    /// <remarks>
    /// <b>⚠️ 建一次就记住。</b> 同一个进程里所有 spawn 共用这一个目录（上游那个模块级
    /// <c>defaultSpillDir</c>）。每次 spawn 新建一个既浪费又让退出清理管不全。
    /// </remarks>
    public string Ensure()
    {
        _directory ??= _fileSystem.MakeTempDirectory(TempPrefix);
        return _directory;
    }

    /// <summary>
    /// 退出清理：目录还空着才删（上游那个 <c>process.once('exit')</c>）。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 用 <c>rmdir</c> 不用 <c>rm -rf</c>。</b> 非空目录删不掉正是想要的——里面已有落盘文件时
    /// 那些内容还在被别人读。<c>rm -rf</c> 会把它们连内容一起删掉。
    /// </remarks>
    public void Cleanup()
    {
        if (_directory is null)
        {
            return;
        }

        // rmdir 隐含「非空就失败」，与上游 `rmdirSync` 同义；失败一律吞。
        _fileSystem.RunWithEnvironment(
            "rmdir -- \"$DSH_ARG_PATH\" 2>/dev/null || true",
            [("DSH_ARG_PATH", _directory)]);
    }
}
