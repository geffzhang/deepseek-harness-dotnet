using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Dsh.Ai;

namespace Dsh.Fs.Local;

using Dsh.Fs;

/// <summary>
/// 原子写的可替换内部边界（上游 <c>FsIoInternals</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这些不是「测试专用钩子」，是生产 API 的一部分。</b> 上游把平台差异（Win32 的
/// DACL 复制与安全替换、POSIX 的硬链接发布）和故障场景都收敛到这一组委托里，
/// 判据通过替换委托来驱动那些**无法靠造文件情形得到**的分支（例如「替换失败」）。
/// </para>
/// <para>
/// 这与 §473 的 <c>vi.doMock('node:fs/promises')</c> 是两回事：那是测试侧替换模块导出、
/// 本仓无等价物；这里是被测函数签名自带的参数，照搬即可。
/// </para>
/// </remarks>
public sealed class FsWriteInternals
{
    /// <summary>覆盖宿主平台（让 win32 分支在非 Windows 上也能被驱动）。</summary>
    public string? Platform { get; init; }

    /// <summary>覆盖私有暂存目录名（相对目标目录）。</summary>
    public Func<string, string>? TempDirName { get; init; }

    /// <summary>覆盖暂存文件名（相对私有暂存目录）。</summary>
    public Func<string, string>? TempName { get; init; }

    /// <summary>覆盖 Win32 的 DACL 复制边界。</summary>
    public Func<string, string, Task>? CopyFileDacl { get; init; }

    /// <summary>覆盖 Win32 的保 ACL 替换边界。</summary>
    public Func<string, string, Task>? ReplaceFile { get; init; }

    /// <summary>覆盖「硬链接发布（不覆盖）」边界。</summary>
    public Func<string, string, Task>? LinkFile { get; init; }

    /// <summary>覆盖受保护创建失败后的目标检查。</summary>
    public Func<string, Task<FsWriteTargetInfo>>? InspectPublicationTarget { get; init; }

    /// <summary>覆盖暂存目录清理（提交后清理失败不能让写入失败）。</summary>
    public Func<string, Task>? RemoveStagingDir { get; init; }

    /// <summary>
    /// 临时文件写完并 sync 之后、最终 chmod 与发布之前的观察点。
    /// </summary>
    /// <remarks>可同步也可异步：C# 统一用 <see cref="Task"/>，同步实现返回 <c>Task.CompletedTask</c>。</remarks>
    public Func<FsWriteTempPaths, Task>? InspectTemp { get; init; }
}

/// <summary>委托观察点看到的暂存路径。</summary>
/// <param name="StagingDir">私有暂存目录的绝对路径。</param>
/// <param name="TempPath">临时文件的绝对路径。</param>
public sealed record FsWriteTempPaths(string StagingDir, string TempPath);

/// <summary>受保护创建后检查到的目标事实。</summary>
/// <param name="IsFile">目标是不是普通文件。</param>
public sealed record FsWriteTargetInfo(bool IsFile);

/// <summary>「目标不存在才创建」的发布模式及其展示路径。</summary>
/// <param name="DisplayPath">
/// 报给用户的路径——**可以不同于物理路径**（上游用它给出「linked-workspace」视角的错误消息）。
/// </param>
public sealed record FsCreateIfAbsent(string DisplayPath);

/// <summary>
/// 带 POSIX 风格 errno 码的 IO 异常——让注入的故障能像上游那样按 <c>code</c> 分类。
/// </summary>
/// <remarks>
/// 上游用 <c>Object.assign(new Error(...), { code: 'EACCES' })</c> 造带码故障；
/// .NET 的 <see cref="IOException"/> 没有这个字段，故用本类型承载同一信息。
/// </remarks>
public sealed class FsIoException : IOException
{
    /// <summary>构造一个带 errno 码的 IO 异常。</summary>
    /// <param name="code">POSIX 风格码，例如 <c>ENOENT</c>／<c>EACCES</c>／<c>EEXIST</c>。</param>
    /// <param name="message">人类可读描述。</param>
    public FsIoException(string code, string message)
        : base(message) => ErrorCode = code;

    /// <summary>POSIX 风格 errno 码。</summary>
    public string ErrorCode { get; }
}

/// <summary>
/// 文件系统本地写的原子发布实现（上游 <c>writeFileAtomic</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>核心顺序（不可换）：</b>建目标父目录 → 建私有暂存目录（<c>0700</c>）→ 独占建临时文件
/// （<c>wx</c>＋<c>0600</c>）→（win32 且指定 mode 时）先复制目标 DACL → 写内容 → <c>sync</c>
/// → <see cref="FsWriteInternals.InspectTemp"/> → 最终 chmod → 关句柄 → 发布 → 清理暂存。
/// </para>
/// <para>
/// <b>「先复制 DACL 再写内容」是安全要求，不是顺序偏好：</b>目标若已有访问控制，
/// 临时文件必须在承载任何内容之前就带上同样的保护，否则暂存期间会短暂暴露。
/// </para>
/// <para>
/// <b>提交点后的清理失败被吞掉：</b>目标已经落定，残留一个 owner-only 的暂存目录
/// 不能把一次成功写入翻成失败。提交**前**的清理失败则照抛（见 <c>RemoveStagingDirOrThrow</c>）。
/// </para>
/// <para>
/// <b>取消形状差（§473 既定）：</b>上游抛 <c>FsError('write aborted','FS_ABORTED')</c>；
/// 本仓用 .NET 的 <see cref="OperationCanceledException"/>（<c>ThrowIfCancellationRequested</c>）。
/// 判据钉「取消时不留文件」，不钉异常类型。
/// </para>
/// </remarks>
public static class LocalFsWrite
{
    private const string Win32Platform = "win32";
    private const int ErrorFileNotFound = 2;
    private const int ErrorPathNotFound = 3;
    private const int ErrorAccessDenied = 5;
    private const int ErrorAlreadyExists = 183;

    /// <summary>把内容原子地写到目标路径。</summary>
    /// <param name="absolutePath">目标的绝对路径。</param>
    /// <param name="content">要写的 UTF-8 文本。</param>
    /// <param name="mode">最终权限位；<see langword="null"/> 表示不改权限。</param>
    /// <param name="signal">中止写；已中止时在**任何文件操作之前**抛。</param>
    /// <param name="internals">可替换的内部边界。</param>
    /// <param name="createIfAbsent">
    /// 非 <see langword="null"/> 时用「不存在才创建」的硬链接发布，而不是覆盖式替换。
    /// </param>
    /// <returns>写完成。</returns>
    /// <exception cref="OperationCanceledException">取消。</exception>
    /// <exception cref="FsError">受保护创建撞到已存在目标等结构化失败。</exception>
    public static async Task WriteAtomicAsync(
        string absolutePath,
        string content,
        int? mode,
        CancellationToken signal,
        FsWriteInternals? internals = null,
        FsCreateIfAbsent? createIfAbsent = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(absolutePath);
        var di = internals ?? new FsWriteInternals();

        signal.ThrowIfCancellationRequested();
        var directory = Path.GetDirectoryName(absolutePath)!;
        Directory.CreateDirectory(directory);

        signal.ThrowIfCancellationRequested();
        var basename = Path.GetFileName(absolutePath);
        var stagingDirName = di.TempDirName?.Invoke(absolutePath)
            ?? $".{basename}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmpdir";
        var stagingDir = Path.Combine(directory, stagingDirName);
        var tempName = di.TempName?.Invoke(absolutePath) ?? $"{basename}.tmp";
        var tempPath = Path.Combine(stagingDir, tempName);
        var platform = di.Platform ?? (OperatingSystem.IsWindows() ? Win32Platform : "posix");
        var copyFileDacl = di.CopyFileDacl ?? CopyFileDaclDefaultAsync;
        var replaceFile = di.ReplaceFile ?? ReplaceFileDefaultAsync;
        var linkFile = di.LinkFile ?? LinkFileDefaultAsync;
        var inspectPublicationTarget = di.InspectPublicationTarget ?? InspectPublicationTargetDefaultAsync;
        var removeStagingDir = di.RemoveStagingDir ?? RemoveStagingDirDefaultAsync;

        FileStream? handle = null;
        var stagingCreated = false;
        try
        {
            // ⚠️ 上游 `mkdir(stagingDir, { mode: 0o700 })` **不带 recursive**：
            // 目录已存在就是 EEXIST（这正是「暂存路径不被 clobber」那条判据的落点）。
            // .NET 的 CreateDirectory 是幂等的，故先显式判存在。
            if (Directory.Exists(stagingDir))
            {
                throw new FsIoException("EEXIST", $"staging directory already exists: {stagingDir}");
            }

            _ = Directory.CreateDirectory(stagingDir);
            stagingCreated = true;
            TrySetOwnerOnly(stagingDir, directory: true);

            // CreateNew 提供独占创建（已存在 ⇒ IOException/EEXIST）；
            // FileShare.Read 让 inspectTemp 钩子能读到刚写的内容（上游 Node 句柄不持锁）。
            handle = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            TrySetOwnerOnly(tempPath, directory: false);
            if (string.Equals(platform, Win32Platform, StringComparison.Ordinal) && mode is not null)
            {
                await copyFileDacl(absolutePath, tempPath).ConfigureAwait(false);
            }

            var bytes = System.Text.Encoding.UTF8.GetBytes(content);
            await handle.WriteAsync(bytes, signal).ConfigureAwait(false);
            // 上游 handle.sync()：FlushAsync 没有 flushToDisk 重载 ⇒ 用同步 Flush 落盘。
            handle.Flush(flushToDisk: true);
            if (di.InspectTemp is { } inspect)
            {
                await inspect(new FsWriteTempPaths(stagingDir, tempPath)).ConfigureAwait(false);
            }

            if (mode is not null)
            {
                TrySetMode(tempPath, mode.Value);
            }

            await handle.DisposeAsync().ConfigureAwait(false);
            handle = null;

            signal.ThrowIfCancellationRequested();
            if (createIfAbsent is not null)
            {
                try
                {
                    await linkFile(tempPath, absolutePath).ConfigureAwait(false);
                }
                catch (Exception error)
                {
                    await ThrowGuardedCreateFailureAsync(
                        error, absolutePath, createIfAbsent.DisplayPath, inspectPublicationTarget).ConfigureAwait(false);
                }
            }
            else if (string.Equals(platform, Win32Platform, StringComparison.Ordinal) && mode is not null)
            {
                try
                {
                    await replaceFile(absolutePath, tempPath).ConfigureAwait(false);
                }
                catch (Exception error) when (IsEnoent(error))
                {
                    // 暂存期间目标消失：已复制的 DACL 仍在临时文件上，直接改名重建。
                    File.Move(tempPath, absolutePath, overwrite: true);
                }
            }
            else
            {
                File.Move(tempPath, absolutePath);
            }

            // ⚠️ 提交之后：清理失败必须吞掉。
            try
            {
                await removeStagingDir(stagingDir).ConfigureAwait(false);
            }
            catch (Exception)
            {
            }
        }
        catch (Exception error)
        {
            if (handle is not null)
            {
                await handle.DisposeAsync().ConfigureAwait(false);
                handle = null;
            }

            if (!stagingCreated)
            {
                throw;
            }

            await RemoveStagingDirOrThrowAsync(stagingDir, error, removeStagingDir).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// 受保护创建失败后的分类（上游 <c>throwGuardedCreateFailure</c>）。
    /// </summary>
    /// <remarks>
    /// <b>关键：link 的 errno 在各平台/文件系统上不一致</b>，所以不能只看 <c>EEXIST</c>，
    /// 必须**回查目标**：目标在 ⇒ 冲突；目标不是普通文件 ⇒ 类型错；目标没了 ⇒ 抛原始失败。
    /// 这保证「不支持硬链接」不会被误报成「目标已存在」。
    /// </remarks>
    private static async Task ThrowGuardedCreateFailureAsync(
        Exception error,
        string absolutePath,
        string displayPath,
        Func<string, Task<FsWriteTargetInfo>> inspectPublicationTarget)
    {
        FsWriteTargetInfo? existing;
        try
        {
            existing = await inspectPublicationTarget(absolutePath).ConfigureAwait(false);
        }
        catch (Exception metadataError) when (IsEnoent(metadataError) || IsENotdir(metadataError))
        {
            existing = null;
        }
        catch (Exception metadataError)
        {
            throw new FsError(
                $"cannot write \"{displayPath}\": {metadataError.Message}",
                "FS_IO_ERROR",
                metadataError);
        }

        if (existing is not null)
        {
            if (!existing.IsFile)
            {
                throw new FsError(
                    $"cannot write \"{displayPath}\": not a regular file",
                    "FS_NOT_REGULAR_FILE",
                    error);
            }

            throw new FsError(
                $"cannot overwrite existing \"{displayPath}\" without reading it first",
                "FS_NOT_OBSERVED",
                error);
        }

        // ⚠️ 目标检查时已消失，也不能原样抛。link 的 errno 跨平台不一致：
        // EEXIST 仍按「撞到并发创建者」报 FS_NOT_OBSERVED（目标后来被删了也一样）；
        // 其余（例如 EACCES：不支持硬链接/无权限）报 FS_IO_ERROR。
        if (IsEexist(error))
        {
            throw new FsError(
                $"cannot overwrite existing \"{displayPath}\" without reading it first",
                "FS_NOT_OBSERVED",
                error);
        }

        throw new FsError($"cannot write \"{displayPath}\": {error.Message}", "FS_IO_ERROR", error);
    }

    /// <summary>提交前失败：清理暂存目录，清理也失败时把两者合成一条错误。</summary>
    private static async Task RemoveStagingDirOrThrowAsync(
        string stagingDir,
        Exception failure,
        Func<string, Task> removeStagingDir)
    {
        try
        {
            await removeStagingDir(stagingDir).ConfigureAwait(false);
        }
        catch (Exception cleanupError)
        {
            throw new FsError(
                $"write failed ({failure.Message}) and staging cleanup failed ({cleanupError.Message})",
                "FS_NOT_FOUND",
                failure);
        }
    }

    private static async Task CopyFileDaclDefaultAsync(string source, string destination)
    {
        if (OperatingSystem.IsWindows())
        {
            CopyFileDaclWin32(source, destination);
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }

    [SupportedOSPlatform("windows")]
    private static void CopyFileDaclWin32(string source, string destination)
    {
        var security = new FileInfo(source).GetAccessControl(AccessControlSections.Access);
        new FileInfo(destination).SetAccessControl(security);
    }

    private static async Task ReplaceFileDefaultAsync(string replaced, string replacement)
    {
        if (OperatingSystem.IsWindows())
        {
            ReplaceFileWin32(replaced, replacement);
        }
        else
        {
            File.Move(replacement, replaced, overwrite: true);
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }

    [SupportedOSPlatform("windows")]
    private static void ReplaceFileWin32(string replaced, string replacement)
    {
        var security = new FileInfo(replaced).GetAccessControl(AccessControlSections.Access);
        File.Move(replacement, replaced, overwrite: true);
        new FileInfo(replaced).SetAccessControl(security);
    }

    private static async Task LinkFileDefaultAsync(string existingPath, string newPath)
    {
        File.CreateHardLink(newPath, existingPath);
        await Task.CompletedTask.ConfigureAwait(false);
    }

    private static async Task<FsWriteTargetInfo> InspectPublicationTargetDefaultAsync(string path)
    {
        // ⚠️ 上游是 `lstat(path)`：不存在就抛 ENOENT。若这里返回一个 IsFile=false 的对象，
        // 「目标已消失」会被误判成「目标不是普通文件」（实测那条 FS_IO_ERROR 变 FS_NOT_REGULAR_FILE）。
        if (!File.Exists(path) && !Directory.Exists(path))
        {
            throw new FsIoException("ENOENT", $"no such file: {path}");
        }

        return await Task.FromResult(new FsWriteTargetInfo(File.Exists(path))).ConfigureAwait(false);
    }

    private static async Task RemoveStagingDirDefaultAsync(string stagingDir)
    {
        if (Directory.Exists(stagingDir))
        {
            Directory.Delete(stagingDir, recursive: true);
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }

    private static void TrySetOwnerOnly(string path, bool directory)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        const UnixFileMode ownerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        if (directory)
        {
            File.SetUnixFileMode(path, ownerOnly);
        }
        else
        {
            File.SetUnixFileMode(
                path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    private static void TrySetMode(string path, int mode)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        File.SetUnixFileMode(path, (UnixFileMode)mode);
    }

    private static bool IsEnoent(Exception error)
    {
        if (error is FsIoException known)
        {
            return string.Equals(known.ErrorCode, "ENOENT", StringComparison.Ordinal);
        }

        return Win32CodeOf(error) is ErrorFileNotFound or ErrorPathNotFound;
    }

    private static bool IsENotdir(Exception error)
        => error is FsIoException known && string.Equals(known.ErrorCode, "ENOTDIR", StringComparison.Ordinal);

    private static bool IsEexist(Exception error)
    {
        if (error is FsIoException known)
        {
            return string.Equals(known.ErrorCode, "EEXIST", StringComparison.Ordinal);
        }

        return Win32CodeOf(error) == ErrorAlreadyExists;
    }

    private static int? Win32CodeOf(Exception error)
        => OperatingSystem.IsWindows() ? (int)(error.HResult & 0xFFFF) : null;
}
