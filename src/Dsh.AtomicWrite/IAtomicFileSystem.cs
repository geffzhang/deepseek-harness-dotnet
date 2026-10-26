namespace Dsh.AtomicWrite;

/// <summary>
/// 原子写与写锁用到的全部文件系统动作（上游直接调 <c>node:fs/promises</c> 的那半边）。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么这层是接缝而不是几个静态调用。</b> 上游 510 行测试里有 **28 条用例中的 20 条**
/// 靠 `vi.mock('node:fs/promises')` 注入失败来判——注入的不是"抛个异常"，而是**具体哪个 errno
/// 出现在哪一次调用上**：第三次改名给 `EPERM` 要重试、第九次给 `EPERM` 要放弃、独占创建给
/// `EPERM` 要看那条路在不在、接管用的 claim 给 `EIO` 要立刻上抛。没有这层，这些判据一条都写不出来，
/// 只能退化成"在真磁盘上跑一遍看看"——而真磁盘不会按你的意思返回 `EBUSY`。
/// </para>
/// <para>
/// <b>平台也走接缝。</b> `IsWindows` 是成员而不是 `OperatingSystem.IsWindows()`：上游那条
/// 「Windows 上改名重试 / 非 Windows 上一次都不重试」的判据，在 Linux 或 macOS 上根本跑不出红。
/// 走成员之后，一台机器就能把两边都判了（§130 的教训：平台分支里调静态方法 = 判据永远绿）。
/// </para>
/// <para>
/// <b>失败的分类必须显式。</b> 每个方法抛 <see cref="AtomicFileSystemException"/> 并带
/// <see cref="AtomicFileErrorCode"/>；协议按那个码分支（见 <see cref="AtomicFile"/> 的注释）。
/// 把 `IOException` 直接漏出来的话，调用方只能猜"这次是争用还是坏了"。
/// </para>
/// </remarks>
public interface IAtomicFileSystem
{
    /// <summary>当前平台是不是 Windows（决定改名重试与"未确认的 EPERM"两条分支）。</summary>
    bool IsWindows { get; }

    /// <summary>本进程的 pid（写进锁记录，用来判"是不是我自己的锁"）。</summary>
    int CurrentProcessId { get; }

    /// <summary>递归建目录；<paramref name="mode"/> 只对新建的目录生效，已有目录保持原样。</summary>
    /// <param name="path">目录路径。</param>
    /// <param name="mode">权限位；只在 Unix 上使用。</param>
    void CreateDirectory(string path, UnixFileMode? mode);

    /// <summary>独占创建（<c>wx</c>）并写入全部内容；已存在时报 <see cref="AtomicFileErrorCode.AlreadyExists"/>。</summary>
    /// <param name="path">目标路径。</param>
    /// <param name="content">完整内容。</param>
    /// <param name="mode">新 inode 的权限位；只在 Unix 上使用。</param>
    /// <returns>写完的时候。</returns>
    Task WriteNewAsync(string path, ReadOnlyMemory<byte> content, UnixFileMode mode);

    /// <summary>改名覆盖；目标已存在时被替换（连同符号链接本身，而不是它指向的东西）。</summary>
    /// <param name="source">源路径。</param>
    /// <param name="target">目标路径。</param>
    /// <returns>改完的时候。</returns>
    Task RenameAsync(string source, string target);

    /// <summary>删除；目标不存在不算失败（上游 <c>rm(force: true)</c>）。</summary>
    /// <param name="path">路径。</param>
    /// <returns>删完的时候。</returns>
    Task DeleteAsync(string path);

    /// <summary>读文本；**任何**读取失败都返回 <see langword="null"/>（上游把异常整个吞掉）。</summary>
    /// <param name="path">路径。</param>
    /// <returns>内容，或 <see langword="null"/>。</returns>
    /// <remarks>
    /// 吞掉是有意的：锁记录读不出来只证明"这条记录此刻不可信"，不证明持锁者死了。
    /// 把它变成异常会让一次"还没来得及写内容的锁"把整个等待过程炸掉。
    /// <para>
    /// <b>实现必须允许别人在这个读进行期间把它删掉。</b> Windows 上这条靠 handle 的
    /// <c>FILE_SHARE_DELETE</c> 位（libuv 的默认值）；.NET 的 <c>File.ReadAllText</c> 只带
    /// <c>FileShare.Read</c>，用它写会让"一方正读锁、另一方刚跑完要删锁"的删除失败，锁变成孤儿
    /// ——而锁记录里往往就是本进程 pid，谁也接管不了（`C186`，实测八路竞争者十次红六次）。
    /// </para>
    /// </remarks>
    Task<string?> TryReadTextAsync(string path);

    /// <summary>这条路此刻存不存在（同 <c>lstat</c>：不穿透符号链接）。</summary>
    /// <param name="path">路径。</param>
    /// <returns>存在 → <see langword="true"/>。</returns>
    Task<bool> ExistsAsync(string path);

    /// <summary>探测一个 pid：**只有证明它已经不在**时才返回 <see langword="true"/>。</summary>
    /// <param name="pid">进程号。</param>
    /// <returns>已确认不存在 → <see langword="true"/>。</returns>
    /// <remarks>
    /// <b>"证明不了"必须答"还在"。</b> 上游拿 <c>kill(pid, 0)</c> 探，只有 <c>ESRCH</c> 算走了；
    /// <c>EPERM</c>（别的用户的进程）算还在。答反了就会去接管一个**活着的**写者的锁，
    /// 那正是这把锁唯一要防的事。
    /// </remarks>
    bool ReportsAbsent(int pid);

    /// <summary>等待（退避用）；可被取消。</summary>
    /// <param name="delay">时长。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>等完的时候。</returns>
    Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken);
}
