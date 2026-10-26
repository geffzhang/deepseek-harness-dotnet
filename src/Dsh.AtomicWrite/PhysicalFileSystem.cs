namespace Dsh.AtomicWrite;

using System.ComponentModel;
using System.Diagnostics;

/// <summary>真实磁盘实现（上游 <c>node:fs/promises</c> 的等价物）。</summary>
/// <remarks>
/// <para>
/// <b>权限位只在这个类里落地，且只在 Unix 上。</b> Windows 上 <see cref="UnixFileMode"/> 直接抛
/// <see cref="PlatformNotSupportedException"/>；吞掉它会让"权限没设上"变静默事实，
/// 所以这里是显式判平台后**不设**，而不是 try/catch 掉。
/// </para>
/// <para>
/// <b>errno 的翻译放在这里，不往上层漏。</b> 上层只认 <see cref="AtomicFileErrorCode"/>，
/// 于是同一段协议在 Windows 与 Unix 上跑的是同一份代码，只有这个类里那几行平台分支不同。
/// </para>
/// </remarks>
public sealed class PhysicalFileSystem : IAtomicFileSystem
{
    /// <summary>共用的那一份（无状态）。</summary>
    public static readonly PhysicalFileSystem Instance = new();

    /// <inheritdoc />
    public bool IsWindows => OperatingSystem.IsWindows();

    /// <inheritdoc />
    public int CurrentProcessId => Environment.ProcessId;

    /// <inheritdoc />
    public void CreateDirectory(string path, UnixFileMode? mode)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        try
        {
            // `dirMode` 缺省时用 mkdir 的默认值（受 umask 影响），这一分支在 Unix 上是
            // `CreateDirectory(path)` 本身，不额外传 mode。
            if (mode is { } explicitMode && !OperatingSystem.IsWindows())
            {
                _ = Directory.CreateDirectory(path, explicitMode);
            }
            else
            {
                _ = Directory.CreateDirectory(path);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw Translate(error, path);
        }
    }

    /// <inheritdoc />
    public Task WriteNewAsync(string path, ReadOnlyMemory<byte> content, UnixFileMode mode)
    {
        var options = new FileStreamOptions
        {
            // `flag: 'wx'`：**独占创建**。这一位是整套协议的地基之一——它保证"我建的这个临时文件
            // 一定是我的"，也保证锁文件的创建是一次原子的抢占。用 `Create` 或不带 flag 的写，
            // 两个写者会互相覆盖对方的临时文件，而改名提交会把别人的内容当成自己的。
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,

            // 共享位照 libuv 的默认值（见 `TryReadTextAsync`）：**删除与读取都不拒绝**。
            // 用 `FileShare.None` 会让"另一个写者读到一半"变成一次创建失败——那条路上还能
            // 解释成争用，但"持有者删不掉自己刚写的锁"就没有第二个人能救了。
            Share = FileShare.ReadWrite | FileShare.Delete,
        };

        if (!OperatingSystem.IsWindows())
        {
            // 新 inode 从出生就带着声明的权限位，不经过 chmod 的窗口。
            options.UnixCreateMode = mode;
        }

        try
        {
            using var stream = new FileStream(path, options);
            stream.Write(content.Span);
            stream.Flush();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw TranslateExclusiveCreate(error, path);
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task RenameAsync(string source, string target)
    {
        try
        {
            // `overwrite: true` 对应 Node 的 `rename(2)`：目标被**替换**。
            // 目标若是符号链接，替换的是链接本身——上游那一条「不写穿到被指向的文件」靠的就是这个。
            File.Move(source, target, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw Translate(error, source);
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task DeleteAsync(string path)
    {
        try
        {
            // `rm(force: true)` 的等价物：不存在的路径**不是**失败。
            File.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw Translate(error, path);
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    /// <remarks>
    /// <b>共享位必须带上 <see cref="FileShare.Delete"/>。</b> 上游走 libuv，<c>open(2)</c> 在 Windows 上
    /// 默认带 <c>FILE_SHARE_READ|WRITE|DELETE</c>——也就是说**别人读着，持有者照样能删**。.NET 的
    /// <c>File.ReadAllText</c> 默认只带 <c>FileShare.Read</c>（不许删），于是"一方正读锁、另一方
    /// 刚跑完要删锁"时删除会失败，锁变成**孤儿**：记录里是本进程 pid，而本进程还活着 ⇒ 谁都
    /// 不接管，其余写者全部等满期限。实测症状：`AdmitsOneContenderAtATimeWhenSeveralTakeOverTheSameExitedHolder`
    /// 十次红六次，报超时而不是重叠，诊断里 `reads=` 恒等于自己的 pid。
    /// </remarks>
    public async Task<string?> TryReadTextAsync(string path)
    {
        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.Open,
                Access = FileAccess.Read,
                Share = FileShare.ReadWrite | FileShare.Delete,
            };

            await using var stream = new FileStream(path, options);
            using var reader = new StreamReader(stream);
            return await reader.ReadToEndAsync().ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 与上游一致：**任何**读取失败都等于"这条记录不可读"，不往上抛。
            _ = error;
            return null;
        }
    }

    /// <inheritdoc />
    public Task<bool> ExistsAsync(string path)
    {
        try
        {
            // `File.GetAttributes` 对**目录**也返回属性，而 `File.Exists` 对目录答 false——
            // 上游那条「锁被一个同名目录占住时一直等」的用例正需要"目录也算存在"。
            _ = File.GetAttributes(path);
            return Task.FromResult(true);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return Task.FromResult(false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 读不到属性但路径**确实在**（例如权限不足）。答"存在"是安全的方向：
            // 答"不存在"会让上层把一个真实存在的锁当成已经释放。
            _ = error;
            return Task.FromResult(true);
        }
    }

    /// <inheritdoc />
    public bool ReportsAbsent(int pid)
    {
        if (pid <= 0) return false;

        try
        {
            using var process = Process.GetProcessById(pid);
            return process.HasExited;
        }
        catch (ArgumentException)
        {
            // .NET 对"没有这个进程"抛 ArgumentException（Unix 侧就是 ESRCH）。
            return true;
        }
        catch (InvalidOperationException)
        {
            return true;
        }
        catch (Win32Exception)
        {
            // 访问被拒（别的用户的进程）：**证明不了它已经走了**，所以答"还在"。
            return false;
        }
    }

    /// <inheritdoc />
    public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken) =>
        Task.Delay(delay, cancellationToken);

    /// <summary>
    /// <c>wx</c> 失败的翻译：先认 <see cref="Exception.HResult"/>，再退回"那条路现在还在不在"。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>不能按消息文本判。</b> <c>error.Message.Contains("already exists")</c> 是本地化文本：
    /// 中文 Windows 上它写的是"文件已存在"，判据会在本机绿、在别人机器上把每一次争用都报成
    /// <c>Other</c>（于是锁永远拿不到、错误信息还看不出原因）。
    /// </para>
    /// <para>
    /// <b>也不能只按"失败后那条路还在不在"判。</b> 这个探针有竞态，而且是协议自己制造的：
    /// 一方独占创建失败的那一刻另一方可能刚把锁删掉（`finally` 释放或死锁接管），于是探针答
    /// "不在"、分类落到 `Other`、上层把一次正常争用当成真错误抛出去。八路竞争者接管同一个
    /// 死者的锁时这条必现（`AdmitsOneContenderAtATimeWhenSeveralTakeOverTheSameExitedHolder`）。
    /// </para>
    /// <para>
    /// <b>主判据是实测出来的</b>：Windows 上 <see cref="FileMode.CreateNew"/> 撞到已存在的文件给
    /// <see cref="IOException"/> ＋ <c>HResult = 0x80070050</c>（<c>ERROR_FILE_EXISTS</c>）；撞到同名
    /// 目录反而给 <see cref="UnauthorizedAccessException"/> ＋ <c>0x80070005</c>（那条走上层的
    /// "权限错误 + 路径存在 ⇒ 争用"分支，仍然对）。`0x800700B7`（<c>ERROR_ALREADY_EXISTS</c>）来自
    /// <c>CreateDirectory</c>，这条路上到不了，所以这里不认它。
    /// </para>
    /// <para>
    /// ⚠️ Unix 侧的 <c>HResult == EEXIST</c> 在开发机上**量不出来**，所以那一半仍只靠探针
    /// （<c>C185</c>）。这不是"顺手少写一条"，是"没量过的不许当判据"。
    /// </para>
    /// </remarks>
    private static AtomicFileSystemException TranslateExclusiveCreate(Exception error, string path)
    {
        if (error is not UnauthorizedAccessException
            && (IsWindowsFileExists(error) || Path.Exists(path)))
        {
            return new AtomicFileSystemException(
                AtomicFileErrorCode.AlreadyExists, $"{path}: exclusive create found an existing entry", error);
        }

        return Translate(error, path);
    }

    /// <summary>Windows 的"这个文件已经在了"（<c>HRESULT_FROM_WIN32(ERROR_FILE_EXISTS)</c>）。</summary>
    private static bool IsWindowsFileExists(Exception error) =>
        OperatingSystem.IsWindows() && error.HResult == unchecked((int)0x80070050);

    /// <summary>把宿主异常翻译成协议认识的分类。</summary>
    /// <remarks>
    /// ⚠️ 一处已知差（<c>C185</c>）：.NET 的异常里没有 <c>ENOTDIR</c> 与 <c>EBUSY</c> 这两个名字，
    /// 前者只能靠消息文本嗅探，后者在 Windows 上是 <c>UnauthorizedAccessException</c> 的一种。
    /// 改名的三码重试因此**在真磁盘上几乎观察不到**（Windows 上真要撞 `EBUSY` 得靠杀毒软件
    /// 恰好按住文件）；那三条判据靠注入走，不靠真磁盘。
    /// </remarks>
    private static AtomicFileSystemException Translate(Exception error, string path)
    {
        var code = error switch
        {
            FileNotFoundException => AtomicFileErrorCode.NotFound,
            DirectoryNotFoundException => AtomicFileErrorCode.NotFound,

            UnauthorizedAccessException => AtomicFileErrorCode.Permission,
            _ => AtomicFileErrorCode.Other,
        };

        if (code == AtomicFileErrorCode.NotFound && error.Message.Contains("Not a directory", StringComparison.OrdinalIgnoreCase))
        {
            code = AtomicFileErrorCode.NotDirectory;
        }

        return new AtomicFileSystemException(code, $"{path}: {error.Message}", error);
    }
}
