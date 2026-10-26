namespace Dsh.AtomicWrite;

using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

/// <summary>
/// 原子替换与写者协调（上游 <c>packages/util/atomic-write</c> 的两个导出函数）。
/// </summary>
/// <remarks>
/// <para>
/// <b>整套东西只有一句话在支撑：改名是原子的。</b> 读者从不加锁，因为它们看到的永远是
/// 一份完整的旧内容或一份完整的新内容；写者才需要排队，而排队用的锁本身也是靠"独占创建"
/// 这一个原子操作抢的。任何一处换成"先读后写""先删后建"，两边都会退化成可能看到半份文件。
/// </para>
/// <para>
/// <b>权限位跟着新 inode 走，不走 chmod。</b> 临时文件在出生时就带着声明的权限位，
/// 改名把它（连同权限）一起带过去。这样"把一个 0644 的文件换成 0600"没有中间窗口，
/// 也就不需要"先 chmod 再写"那种会把文件短暂放开的写法。
/// </para>
/// </remarks>
public static partial class AtomicFile
{
    /// <summary>锁的默认等待上限：2 秒（上游 <c>DEFAULT_LOCK_WAIT_MS</c>）。</summary>
    /// <remarks>
    /// 这个值不是"协议不变式"，而是"**一次只做文件工作**的操作该等多久"的经验值。持锁期间要跑
    /// 网络往返的那种操作必须自己给 <see cref="FileLockOptions.Wait"/>，否则它会把同一份文件的
    /// 其他写者全部饿死在这个默认值上。
    /// </remarks>
    public static readonly TimeSpan DefaultLockWait = TimeSpan.FromMilliseconds(2_000);

    /// <summary>退出重试的初始间隔（两个退避序列共用同一个起点，与上游一致）。</summary>
    private static readonly TimeSpan RetryInitial = TimeSpan.FromMilliseconds(20);

    /// <summary>退避的上限。</summary>
    private static readonly TimeSpan RetryMax = TimeSpan.FromMilliseconds(200);

    /// <summary>Windows 改名重试的次数上限：**重试** 8 次 ⇒ 最多 **9** 次尝试。</summary>
    /// <remarks>
    /// 差一在这条上特别容易写错：上游是 `if (retries &gt;= LIMIT) throw`，`retries` 从 0 起，
    /// 于是失败尝试是 1..9 共九次、等待八次。判据断言的就是 **9**。
    /// </remarks>
    private const int RenameRetryLimit = 8;

    /// <summary>锁文件的权限位：只有属主可读写（记录里是 pid，不是秘密，但没必要放开）。</summary>
    private const UnixFileMode LockMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    /// <summary>把 <paramref name="content"/> 原子地写成 <paramref name="filename"/> 的全部内容。</summary>
    /// <param name="filename">最终路径。</param>
    /// <param name="content">完整的下一份内容。</param>
    /// <param name="options">替换用的权限位。</param>
    /// <param name="fileSystem">文件系统接缝；省略用真实磁盘。</param>
    /// <returns>写完的时候。</returns>
    /// <exception cref="AtomicFileSystemException">写或改名失败（临时文件会被删掉）。</exception>
    public static Task WriteFileAtomicAsync(
        string filename,
        ReadOnlyMemory<byte> content,
        WriteFileOptions options,
        IAtomicFileSystem? fileSystem = null) =>
        WriteFileAtomicCoreAsync(filename, content, options, fileSystem ?? PhysicalFileSystem.Instance);

    /// <summary>把一段文本原子地写成 <paramref name="filename"/> 的全部内容（UTF-8，不带 BOM）。</summary>
    /// <param name="filename">最终路径。</param>
    /// <param name="content">完整的下一份文本。</param>
    /// <param name="options">替换用的权限位。</param>
    /// <param name="fileSystem">文件系统接缝；省略用真实磁盘。</param>
    /// <returns>写完的时候。</returns>
    public static Task WriteFileAtomicAsync(
        string filename,
        string content,
        WriteFileOptions options,
        IAtomicFileSystem? fileSystem = null) =>
        WriteFileAtomicAsync(filename, Utf8(content), options, fileSystem);

    /// <summary>持着 <paramref name="filename"/> 的跨进程写锁跑一次操作。</summary>
    /// <typeparam name="T">操作的返回值类型。</typeparam>
    /// <param name="filename">这把锁保护的**最终**文件路径（锁是它的 <c>.lock</c> 兄弟）。</param>
    /// <param name="operation">持锁期间要跑的读-渲染-提交循环。</param>
    /// <param name="options">取锁选项；省略等 <see cref="DefaultLockWait"/>。</param>
    /// <param name="fileSystem">文件系统接缝；省略用真实磁盘。</param>
    /// <returns>操作的返回值；无论成败都会释放锁。</returns>
    /// <exception cref="TimeoutException">等到上限还没拿到锁。</exception>
    public static Task<T> WithFileLockAsync<T>(
        string filename,
        Func<Task<T>> operation,
        FileLockOptions? options = null,
        IAtomicFileSystem? fileSystem = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(filename);
        ArgumentNullException.ThrowIfNull(operation);

        return WithFileLockCoreAsync(
            filename,
            operation,
            options ?? FileLockOptions.Default,
            fileSystem ?? PhysicalFileSystem.Instance);
    }

    private static async Task WriteFileAtomicCoreAsync(
        string filename,
        ReadOnlyMemory<byte> content,
        WriteFileOptions options,
        IAtomicFileSystem fileSystem)
    {
        ArgumentException.ThrowIfNullOrEmpty(filename);
        ArgumentNullException.ThrowIfNull(options);

        // `dirname(filename)`：Node 对没有目录部分的路径给 `.`，而 `Path.GetDirectoryName` 给空串。
        var directory = Path.GetDirectoryName(filename);
        fileSystem.CreateDirectory(string.IsNullOrEmpty(directory) ? "." : directory, options.DirMode);

        // 同目录的兄弟文件：改名不跨文件系统，才可能原子。
        var temp = $"{filename}.{RandomSuffix()}.tmp";
        try
        {
            await fileSystem.WriteNewAsync(temp, content, options.Mode).ConfigureAwait(false);
            await RenameAtomicTempAsync(fileSystem, temp, filename).ConfigureAwait(false);
        }
        catch
        {
            // 与上游一致：**不吞**这次的删除失败。真删不掉，那个错误比原来的更有信息量
            // （"连清理都失败"说明目录已经不是我们以为的样子了）。
            await fileSystem.DeleteAsync(temp).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>改名；Windows 上对瞬时干扰做有界重试。</summary>
    /// <remarks>
    /// <b>只有 Windows 重试。</b> 上游这么写的理由写在注释里（"temporary interference"）：
    /// Windows 上杀毒、索引、打开着的句柄会让 <c>File.Move</c> 短暂地报 `EACCES`/`EBUSY`/`EPERM`。
    /// 在 Unix 上同样的情况不会自愈，重试只是把一次错误拖成九次。
    /// </remarks>
    private static async Task RenameAtomicTempAsync(
        IAtomicFileSystem fileSystem,
        string temp,
        string filename)
    {
        var delay = RetryInitial;
        for (var retries = 0; ; retries++)
        {
            try
            {
                await fileSystem.RenameAsync(temp, filename).ConfigureAwait(false);
                return;
            }
            catch (AtomicFileSystemException error)
            {
                if (!IsTransientRenameError(fileSystem, error)) throw;
                if (retries >= RenameRetryLimit) throw;
            }

            await fileSystem.DelayAsync(delay, CancellationToken.None).ConfigureAwait(false);
            delay = Backoff(delay);
        }
    }

    private static bool IsTransientRenameError(IAtomicFileSystem fileSystem, AtomicFileSystemException error) =>
        fileSystem.IsWindows
        && error.Code is AtomicFileErrorCode.Access or AtomicFileErrorCode.Busy or AtomicFileErrorCode.Permission;

    private static async Task<T> WithFileLockCoreAsync<T>(
        string filename,
        Func<Task<T>> operation,
        FileLockOptions options,
        IAtomicFileSystem fileSystem)
    {
        var lockPath = $"{filename}.lock";
        var started = Stopwatch.GetTimestamp();
        var delay = RetryInitial;

        // **未确认的 EPERM 只原谅一次。** Windows 的独占创建在"对方刚好在这一瞬间释放"时会报
        // EPERM，而 `lstat` 那时已经看不到锁（所以判不出争用）。这种情形只值一次重试：
        // 持续的权限错误是真的权限错误，重试它只是把一句有用的报错延后。
        var retriedUnconfirmedPermissionError = false;

        for (;;)
        {
            options.CancellationToken.ThrowIfCancellationRequested();

            try
            {
                await fileSystem
                    .WriteNewAsync(lockPath, Utf8($"{fileSystem.CurrentProcessId}\n"), LockMode)
                    .ConfigureAwait(false);
                break;
            }
            catch (AtomicFileSystemException error)
            {
                if (!await IsLockContentionAsync(fileSystem, error, lockPath).ConfigureAwait(false))
                {
                    if (!fileSystem.IsWindows
                        || error.Code != AtomicFileErrorCode.Permission
                        || retriedUnconfirmedPermissionError)
                    {
                        throw;
                    }

                    retriedUnconfirmedPermissionError = true;
                }
                else if (await TakeOverExitedLockAsync(fileSystem, lockPath).ConfigureAwait(false))
                {
                    // 拿掉了死者的锁：**立刻**重试，不睡也不判超时（上游就是 `continue`）。
                    // 差这一下，`waitMs: 0` 的接管就永远失败。
                    continue;
                }
            }

            // ⚠️ 这里必须是 `?? DefaultLockWait`。`Wait` 是 `TimeSpan?`，直接拿去比较走的是
            // **提升比较**：左边有值、右边是 null 时结果是 `false`，于是"没给上限"变成"永远
            // 不超时"——一个没有判据的地方能安静地永久等下去。上游那一侧是
            // `options?.waitMs ?? DEFAULT_LOCK_WAIT_MS`，两处默认值也在这里合流。
            if (Stopwatch.GetElapsedTime(started) >= (options.Wait ?? DefaultLockWait))
            {
                throw new TimeoutException($"atomic-write: timed out waiting for the writer lock at {lockPath}");
            }

            await fileSystem.DelayAsync(delay, options.CancellationToken).ConfigureAwait(false);
            delay = Backoff(delay);
        }

        try
        {
            // 拿到锁之后再检查一次取消：上游在这里也查，理由是"等待期间就可能被取消，
            // 而操作一旦开始，取消与否由操作自己决定"。
            options.CancellationToken.ThrowIfCancellationRequested();
            return await operation().ConfigureAwait(false);
        }
        finally
        {
            // **释放失败的锁不吞。** 上游这里就是一句裸的 `rm(lockPath, { force: true })`：
            // 删不掉时它让这个失败盖掉操作的结果，因为这把锁已经变成孤儿（记录里是本进程
            // pid，而本进程还活着 ⇒ 后面谁都拿不到，只会等超时）。吞掉它等于把一个精确的
            // "删不掉"换成一句十分钟后才出现的"超时"。
            await fileSystem.DeleteAsync(lockPath).ConfigureAwait(false);
        }
    }

    /// <summary>独占创建失败到底是"有人在用"还是"真的坏了"。</summary>
    /// <remarks>
    /// <c>EPERM</c> 只有在**那条路此刻确实存在**时才算争用。Windows 上独占创建对着一个
    /// 正被释放的锁会报 EPERM；而 Unix 上的 EPERM 是真的没权限。少了那次 `lstat` 复核，
    /// 一次权限错误会被当成争用，然后一直等到超时——报错变成了"超时"，而真正的原因没了。
    /// </remarks>
    private static async Task<bool> IsLockContentionAsync(
        IAtomicFileSystem fileSystem,
        AtomicFileSystemException error,
        string lockPath)
    {
        if (error.Code == AtomicFileErrorCode.AlreadyExists) return true;
        if (error.Code != AtomicFileErrorCode.Permission) return false;
        return await fileSystem.ExistsAsync(lockPath).ConfigureAwait(false);
    }

    /// <summary>持锁进程已经死了的话，把它的锁拿掉。</summary>
    /// <returns>这次调用是否真的拿掉了。</returns>
    /// <remarks>
    /// <para>
    /// <b>为什么要一个 claim 文件。</b> 读到"记录里的 pid 已经没了"的竞争者可能不止一个：
    /// 若各自直接删锁，第二个会把**第一个刚拿到的新锁**删掉（记录已经换了，但它们删的时候不知道）。
    /// claim 的名字是记录内容的摘要，于是"针对同一条记录"的清理被串起来；进 claim 之后**重读一次**
    /// 记录并要求仍然逐字相同、pid 仍然不在，才动手。这样"删"这个动作作用的一定是自己看见的那把锁。
    /// </para>
    /// <para>
    /// <b>pid 被复用是已知的坏情况。</b> 上游注释明说："A holder whose PID a live process reused
    /// keeps its lock until an operator removes it." 接管只证明**那个号**曾经存在过的进程不在了，
    /// 证明不了持锁者不是复用这个号的新进程——所以判据里有一条专测"claim 期间 pid 被复用"。
    /// </para>
    /// </remarks>
    private static async Task<bool> TakeOverExitedLockAsync(IAtomicFileSystem fileSystem, string lockPath)
    {
        var record = await fileSystem.TryReadTextAsync(lockPath).ConfigureAwait(false);
        if (record is null || !HolderExited(fileSystem, record)) return false;

        var claim = $"{lockPath}.takeover-{ClaimSuffix(record)}";
        try
        {
            await fileSystem
                .WriteNewAsync(claim, Utf8($"{fileSystem.CurrentProcessId}\n"), LockMode)
                .ConfigureAwait(false);
        }
        catch (AtomicFileSystemException error)
        {
            // 别人正在为同一条记录做清理（EEXIST），或者 Windows 还在删它刚释放的 claim（EPERM）。
            if (error.Code is AtomicFileErrorCode.AlreadyExists or AtomicFileErrorCode.Permission) return false;
            throw;
        }

        try
        {
            var current = await fileSystem.TryReadTextAsync(lockPath).ConfigureAwait(false);
            if (!string.Equals(current, record, StringComparison.Ordinal) || !HolderExited(fileSystem, record))
            {
                // 记录换了（有人先一步拿到了锁），或者那个 pid 又活过来了：不删。
                return false;
            }

            try
            {
                await fileSystem.DeleteAsync(lockPath).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // 上游这一处是裸 `catch`：删不掉就等下一轮，`EBUSY` 不代表协议坏了。
                _ = error;
                return false;
            }

            return true;
        }
        finally
        {
            try
            {
                await fileSystem.DeleteAsync(claim).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // 残留的 claim 命名的是一条**已经不是当前锁**的记录，所以它挡不住以后任何接管。
                _ = error;
            }
        }
    }

    /// <summary>锁记录里那个 pid 是不是**已被证明**不在了。</summary>
    /// <remarks>
    /// 四条"不算死"：记录形状不对（正被写或写了一半）、pid 为 0（那寻址的是进程组）、
    /// pid 超出 int32（探针只接受正整数 int32）、以及 pid 就是自己
    /// （某些运行时探不到自己，不能让它们接管自己的锁）。
    /// </remarks>
    internal static bool HolderExited(IAtomicFileSystem fileSystem, string record)
    {
        if (!PidRecord().IsMatch(record)) return false;

        // `Number(record.trim())`：位数超长时 JS 给 1e20，`> 0x7fffffff` 成立 ⇒ 不算死。
        // 本仓用 long，解析不了同样走"不算死"。
        if (!long.TryParse(record.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var pid)) return false;
        if (pid == 0 || pid > 0x7fffffff) return false;
        if (pid == fileSystem.CurrentProcessId) return false;

        return fileSystem.ReportsAbsent((int)pid);
    }

    private static TimeSpan Backoff(TimeSpan delay) =>
        TimeSpan.FromMilliseconds(Math.Min(delay.TotalMilliseconds * 2, RetryMax.TotalMilliseconds));

    private static ReadOnlyMemory<byte> Utf8(string text) => Encoding.UTF8.GetBytes(text);

    private static string RandomSuffix() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6));

    private static string ClaimSuffix(string record) =>
        Convert.ToHexStringLower(SHA256.HashData(Utf8(record).Span))[..16];

    /// <summary>
    /// 锁记录的形状：**恰好**十进制数字加一个换行。
    /// </summary>
    /// <remarks>
    /// ⚠️ 两处 .NET 与 JS 正则的差，两处都会放行不该放行的记录：<c>\d</c> 在 .NET 认全角与阿拉伯
    /// 数字（JS 不认），<c>$</c> 在 .NET 还匹配"末尾换行之前"（JS 的 <c>$</c> 只认串尾）。
    /// 于是 `"12\n\n"` 在 `^[0-9]+\n$` 下**通过**，会被当成一条合法记录。用 `\A`/`\z` 与 `[0-9]`。
    /// </remarks>
    [GeneratedRegex(@"\A[0-9]+\n\z", RegexOptions.CultureInvariant)]
    private static partial Regex PidRecord();
}

/// <summary><see cref="AtomicFile.WriteFileAtomicAsync"/> 的文件系统选项。</summary>
public sealed class WriteFileOptions
{
    /// <summary>替换用的权限位：新 inode 出生就带着它。</summary>
    /// <remarks>
    /// **必填**是上游刻意的设计（"the permission decision stays visible at every call site"）：
    /// 给个默认值，最省事的写法就会变成"随便继承点什么"，而权限是这份文件的契约。
    /// </remarks>
    public required UnixFileMode Mode { get; init; }

    /// <summary>本次调用**新建**的父目录权限位；已有目录保持原样。省略用 mkdir 默认值。</summary>
    /// <remarks>放的是用户私有数据时传 <c>0o700</c>（本例：<c>UserRead|UserWrite|UserExecute</c>）。</remarks>
    public UnixFileMode? DirMode { get; init; }
}

/// <summary><see cref="AtomicFile.WithFileLockAsync{T}"/> 的取锁选项。</summary>
public sealed class FileLockOptions
{
    /// <summary>只等默认值的那一份。</summary>
    internal static readonly FileLockOptions Default = new();

    /// <summary>取消取锁与等待；操作一旦开始，取消由操作自己决定。</summary>
    public CancellationToken CancellationToken { get; init; }

    /// <summary>等锁的上限；省略用 <see cref="AtomicFile.DefaultLockWait"/>。</summary>
    public TimeSpan? Wait { get; init; }
}
