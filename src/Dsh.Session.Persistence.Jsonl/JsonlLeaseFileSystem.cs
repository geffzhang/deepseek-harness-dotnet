namespace Dsh.Session.Persistence.Jsonl;

using System.Diagnostics;

/// <summary>租约用的真实磁盘实现（上游 <c>lease.ts</c> 里直接调 <c>node:fs/promises</c> 的那半边）。</summary>
/// <remarks>
/// <para>
/// <b>POSIX 的 <c>flock(2)</c> 在本仓用 <see cref="FileShare.None"/> 表达。</b> 这不是"借一个
/// 差不多的东西"：.NET 在 Unix 上就是用 <c>flock</c> 实现 <see cref="FileShare"/> 的
/// （<c>FileShare.None</c> → <c>LOCK_EX | LOCK_NB</c>），在 Windows 上则退化成强制共享模式。
/// 于是同一段代码在两个平台上都真的排他，只是**失败时的错误码不同**——
/// 而这个差别正好被收在 <see cref="OpenAsync"/> 里：争用一律翻译成 <c>EAGAIN</c>，
/// 于是上层不需要知道自己在哪个平台上。
/// </para>
/// <para>
/// <b>Windows 上这条路只在测试里走。</b> 真实运行时 Windows 用命名信号量
/// （<see cref="JsonlWriteLease"/>），刻意不碰文件系统。让文件这条路在 Windows 上也能跑，
/// 是为了能在**一台机器上**验证 POSIX 那半边的逻辑（重试、复核、码翻译）——否则那半边的
/// 唯一判据就只剩"在 Linux 上应该没事"。
/// </para>
/// </remarks>
public sealed class JsonlLeaseFileSystem : IJsonlLeaseFileSystem
{
    /// <summary>共用的那一份（无状态）。</summary>
    public static readonly JsonlLeaseFileSystem Instance = new();

    /// <inheritdoc />
    /// <remarks>
    /// <b>权限是 0700，而且只有 Unix 才有这一半。</b> 锁有可能是第一个碰这个目录的东西，
    /// 建目录的两个创建者必须对权限达成一致。Windows 上 <see cref="UnixFileMode"/> 直接抛
    /// <see cref="PlatformNotSupportedException"/>，所以必须先判平台而不是把异常吞掉——
    /// 吞掉会让"权限没设上"变成静默事实。
    /// </remarks>
    public Task EnsureDirectoryAsync(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            _ = Directory.CreateDirectory(path);
            return Task.CompletedTask;
        }

        _ = Directory.CreateDirectory(
            path,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    /// <remarks>
    /// <b>这是<b>截断</b>打开，和上游 <c>open(path, 'w')</c> 一致。</b> 锁文件永远没有内容
    /// （没有任何代码往它写字节），所以截断在稳态下不可观察；但上游的语义是"每次取锁都把
    /// 这个文件重置为空"，而锁文件的空是后来者复核时依赖的那个稳定形状。
    /// </remarks>
    public Task<IJsonlLeaseLockHandle> OpenAsync(string path)
    {
        FileStream stream;
        try
        {
            stream = new FileStream(
                path,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw TranslateOpen(error, path);
        }

        try
        {
            // 身份的**长度**取描述符侧（`fstat`），路径侧只补修改时间：上游比的是
            // `handle.stat()` 与 `stat(path)` 两个来源，只比路径与路径就成了自己跟自己比。
            // .NET 没有公开的描述符侧 mtime，所以另一半只能留在路径侧 —— 这是 C165 记下的
            // 第二处变弱，比"长度 + 修改时间"这件事本身更隐蔽。
            return Task.FromResult<IJsonlLeaseLockHandle>(new LockHandle(stream, ReadHeldIdentity(path, stream)));
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    /// <inheritdoc />
    public Task<JsonlLockIdentity> InspectAsync(string path) => Task.FromResult(ReadIdentity(path));

    private static JsonlLockIdentity ReadHeldIdentity(string path, FileStream stream)
    {
        var current = ReadIdentity(path);
        return current.Exists ? current with { Length = stream.Length } : current;
    }

    private static JsonlLockIdentity ReadIdentity(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists)
        {
            return default;
        }

        return new JsonlLockIdentity(
            Exists: true,
            info.Length,
            (info.LastWriteTimeUtc - DateTime.UnixEpoch).Ticks * 100L);
    }

    /// <summary>把一次打开失败翻译成上层要的两个码之一。</summary>
    /// <param name="error">底层异常。</param>
    /// <param name="path">锁文件路径。</param>
    /// <returns>要抛出去的那个异常。</returns>
    /// <remarks>
    /// <para>
    /// <b>争用与真失败必须分开。</b> 争用意味着"另一个写者活着"，上层要报
    /// <see cref="Dsh.Session.Persistence.SessionAlreadyOwnedException"/>；权限不足意味着
    /// "这个目录根本不能写"，上层要原样透出。把两者混成一个码，用户会看到"会话已被占用"
    /// 而其实没有任何人占用它。
    /// </para>
    /// <para>
    /// <b>三个数字各有出处。</b> Windows 的共享冲突是 <c>ERROR_SHARING_VIOLATION = 32</c>
    /// （实测 <c>IOException.HResult = 0x80070020</c>）；POSIX 的 <c>flock</c> 争用是
    /// <c>EAGAIN = 11</c>，一部分 libc 拼成 <c>EWOULDBLOCK</c>（Linux 上与 EAGAIN 同值，
    /// macOS 上是 35）。上游同样枚举了两种拼法。
    /// </para>
    /// </remarks>
    private static JsonlFileSystemException TranslateOpen(Exception error, string path) =>
        IsContention(error)
            ? new JsonlFileSystemException("EAGAIN", error.Message, path, error)
            : new JsonlFileSystemException(
                error is UnauthorizedAccessException ? "EACCES" : "EIO",
                error.Message,
                path,
                error);

    private static bool IsContention(Exception error) => (error.HResult & 0xFFFF) switch
    {
        32 => true,  // ERROR_SHARING_VIOLATION
        11 => true,  // EAGAIN
        35 => true,  // EWOULDBLOCK (macOS)
        _ => false,
    };

    /// <summary>一个已持锁的描述符。</summary>
    /// <param name="stream">打开的文件流；它的关闭就是解锁。</param>
    /// <param name="held">打开那一刻的身份。</param>
    private sealed class LockHandle(FileStream stream, JsonlLockIdentity held) : IJsonlLeaseLockHandle
    {
        public JsonlLockIdentity Held { get; } = held;

        public Task CloseAsync()
        {
            stream.Dispose();
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            stream.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
