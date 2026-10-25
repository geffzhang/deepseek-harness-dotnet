namespace Dsh.Session.Persistence.Jsonl;

using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Dsh.Session;
using Dsh.Session.Persistence;

/// <summary>一条写句柄持有的跨进程写锁（上游 <c>SessionWriteLease</c> 的契约面）。</summary>
/// <remarks>
/// <b>只有释放没有获取。</b> 获取是一个静态工厂（<see cref="JsonlWriteLease.AcquireAsync"/>），
/// 因为它失败的方式是"别人拿着"而不是"这个对象状态不对"——把它做成实例方法就得先造一个
/// 半成品实例，而半成品实例的可观察状态只有两种：能释放（假的）和不能释放（那就是没拿到）。
/// </remarks>
public interface IJsonlWriteLease
{
    /// <summary>释放内核锁。幂等、不可取消。</summary>
    /// <returns>释放完成。</returns>
    Task ReleaseAsync();
}

/// <summary>一份锁文件（或它背后那段路径）的弱身份。</summary>
/// <param name="Exists">路径上现在有东西。</param>
/// <param name="Length">字节数。</param>
/// <param name="MtimeNs">修改时间（纳秒）。</param>
/// <remarks>
/// <para>
/// <b>上游用 <c>{dev, ino}</c>，本仓只剩这两个字段。</b> 上游那对数字回答的是"锁住的那个
/// inode 还是路径上那个文件吗"；.NET 没有公开取得 inode 的 API（`C160` 里同一件事已经记过
/// 一次：generation 的 <c>StatAsync</c> 把 <c>dev</c>/<c>ino</c> 恒填 0）。所以这一层能回答的
/// 退化成"路径上的文件是不是还是我打开时那一份（按长度与修改时间）"。
/// </para>
/// <para>
/// <b>退化的方向要说清。</b> 上游漏判的形态是"unlink 之后又原样重建"——inode 变了但它认不出来；
/// 本仓漏判的形态是"unlink 之后重建出一份长度与 mtime 都相同的文件"。后者需要刻意做，
/// 而前者只需一个 <c>rm</c> 加一次 <c>open</c>，所以这个弱身份实际比听起来强一点。
/// 但它**确实**是判据变弱，不是"等价实现"，登记为 <c>C165</c>。
/// </para>
/// </remarks>
public readonly record struct JsonlLockIdentity(bool Exists, long Length, long MtimeNs);

/// <summary>一个已打开的锁文件句柄（POSIX 那条路上的内核锁就挂在它上面）。</summary>
public interface IJsonlLeaseLockHandle : IAsyncDisposable
{
    /// <summary>持有着这个描述符时看到的身份。</summary>
    JsonlLockIdentity Held { get; }

    /// <summary>关掉描述符（内核锁随之释放）。</summary>
    /// <returns>关闭完成。</returns>
    Task CloseAsync();
}

/// <summary>租约要用的四件文件系统能力。</summary>
/// <remarks>
/// <b>比 <see cref="IJsonlGenerationFileSystem"/> 更窄，而且是故意分开的。</b> 两边的实现
/// 可以一样（真实磁盘），但把它们合成一个接口会让"租约只要这四个动作"这件事消失，
/// 而租约的正确性恰恰只取决于这四个动作的失败方式。
/// </remarks>
public interface IJsonlLeaseFileSystem
{
    /// <summary>建出锁文件所在的目录（权限 0700，已存在不算错）。</summary>
    /// <param name="path">目录。</param>
    /// <returns>建好之后完成。</returns>
    Task EnsureDirectoryAsync(string path);

    /// <summary>以独占方式打开锁文件，拿到的句柄就是锁本身。</summary>
    /// <param name="path">锁文件路径。</param>
    /// <returns>已持锁的句柄。</returns>
    /// <exception cref="JsonlFileSystemException">
    /// 争用时 <see cref="JsonlFileSystemException.Code"/> 是 <c>EAGAIN</c>（等价于上游的
    /// <c>EWOULDBLOCK</c>，两者在这里合并成一个码）；其余失败是它自己的码。
    /// </exception>
    Task<IJsonlLeaseLockHandle> OpenAsync(string path);

    /// <summary>看一下锁路径现在是什么。</summary>
    /// <param name="path">锁文件路径。</param>
    /// <returns>弱身份；路径不在时 <see cref="JsonlLockIdentity.Exists"/> 为假。</returns>
    Task<JsonlLockIdentity> InspectAsync(string path);
}

/// <summary>租约的可替换依赖（上游没有这一层，它的测试用模块替身做到同一件事）。</summary>
public sealed record JsonlLeaseRuntimeOverrides
{
    /// <summary>平台标识，取值与上游 `process.platform` 一致（<c>win32</c> 走信号量）。</summary>
    public string? Platform { get; init; }

    /// <summary>文件系统；空表示真实磁盘。</summary>
    public IJsonlLeaseFileSystem? FileSystem { get; init; }

    /// <summary>取一把命名信号量（Windows 那条路）；返回句柄，失败抛异常。</summary>
    public Func<string, Task<nint>>? AcquireWin32 { get; init; }

    /// <summary>还一把命名信号量。</summary>
    public Func<nint, Task>? ReleaseWin32 { get; init; }
}

/// <summary>
/// 一个会话产物目录上的跨进程写锁：只要写句柄活着就held。
/// </summary>
/// <remarks>
/// <para>
/// <b>裁决者是内核，不是这个类。</b> POSIX 上是一份 <c>flock(2)</c>（本仓用
/// <see cref="FileShare.None"/> 表达，见 <see cref="JsonlLeaseFileSystem"/> 的注释）；
/// Windows 上是一把**命名内核信号量**——刻意不是文件锁，也不是文件句柄，所以读者、搜索、
/// 以及删除目录在锁被持有时照常进行。
/// </para>
/// <para>
/// <b>争用映射到 <see cref="SessionAlreadyOwnedException"/>。</b> 进程内的"我先声明了"
/// 由后端簿记负责（`storage.ts` 的 tracker），这一层只回答跨进程那一半。
/// </para>
/// <para>
/// <b>持有者进程死掉时锁自动消失。</b> 这是选内核原语的全部理由：描述符或最后一个句柄
/// 关闭时内核就释放，包括进程崩溃；所以一个崩掉的持有者永远不会挡住后来者。
/// 反过来，一个活着但卡住的持有者会一直拿着锁——**刻意没有过期时间**，
/// 因为"抢占一个卡住的写者"会让它恢复后的追加撕裂日志。
/// </para>
/// <para>
/// <b>POSIX 的锁认 inode，不认路径。</b> 所以拿到锁之后要复核"锁住的那个文件还是路径上
/// 那个文件吗"，不是就重来：一份 unlink 之后重建的锁文件带着新的 inode，而锁在一个
/// 已孤儿化的 inode 上什么也证明不了。删掉一个**活着**的会话的锁文件因此在 POSIX 上
/// 等于放弃互斥（本仓没有任何地方这么做）；Windows 那条路根本没有锁文件。
/// </para>
/// <para>
/// <b>获取时机由调用方决定。</b> 已存在产物的写打开在打开时取；一个刚创建、还没物化的会话
/// 在**第一次要落盘的写之前**才取——没物化的会话在文件系统上没有任何足迹。
/// </para>
/// <para>
/// <b>释放从不删掉 POSIX 那个锁文件。</b> 每一把被取到的锁都属于一个已物化或正在物化的会话，
/// 而留下的文件提供了后来者要复核的那个稳定 inode。
/// </para>
/// </remarks>
public sealed class JsonlWriteLease : IJsonlWriteLease
{
    /// <summary>会话目录里内核锁文件的基名。</summary>
    public const string LeaseFilename = "session.lock";

    /// <summary>锁路径不稳定时最多试几次（上游的有界重试）。</summary>
    public const int MaxAttempts = 3;

    private readonly JsonlLeaseRuntime _runtime;
    private readonly SessionId _id;
    private readonly bool _isWin32;
    private readonly IJsonlLeaseLockHandle? _lock;
    private readonly nint _semaphore;
    private bool _released;

    private JsonlWriteLease(
        JsonlLeaseRuntime runtime,
        SessionId id,
        bool isWin32,
        IJsonlLeaseLockHandle? posixLock,
        nint semaphore)
    {
        _runtime = runtime;
        _id = id;
        _isWin32 = isWin32;
        _lock = posixLock;
        _semaphore = semaphore;
    }

    /// <summary>取一个会话目录的内核写锁。</summary>
    /// <param name="directory">该会话的产物目录（不存在则建出来）。</param>
    /// <param name="id">这把锁护住的会话，只为错误身份。</param>
    /// <param name="overrides">可替换依赖；空表示真实磁盘与真实平台。</param>
    /// <returns>已持有的锁。</returns>
    /// <exception cref="SessionAlreadyOwnedException">另一个持有者还拿着锁。</exception>
    public static Task<JsonlWriteLease> AcquireAsync(
        string directory,
        SessionId id,
        JsonlLeaseRuntimeOverrides? overrides = null) =>
        AcquireAsync(directory, id, overrides, CancellationToken.None);

    /// <summary>取一个会话目录的内核写锁。</summary>
    /// <param name="directory">该会话的产物目录（不存在则建出来）。</param>
    /// <param name="id">这把锁护住的会话，只为错误身份。</param>
    /// <param name="overrides">可替换依赖；空表示真实磁盘与真实平台。</param>
    /// <param name="cancellationToken">取消（在建目录之前观察一次）。</param>
    /// <returns>已持有的锁。</returns>
    /// <exception cref="SessionAlreadyOwnedException">另一个持有者还拿着锁。</exception>
    public static async Task<JsonlWriteLease> AcquireAsync(
        string directory,
        SessionId id,
        JsonlLeaseRuntimeOverrides? overrides,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(directory);
        cancellationToken.ThrowIfCancellationRequested();

        var runtime = JsonlLeaseRuntime.Create(overrides);
        var path = Path.Combine(directory, LeaseFilename);

        // 目录权限 0700，与写路径建目录的地方一致：锁有可能是**第一个**碰这个目录的东西，
        // 两个创建者必须对权限达成一致，否则后到的那个要么改权限，要么建的目录比别人的宽。
        await runtime.FileSystem.EnsureDirectoryAsync(directory).ConfigureAwait(false);

        if (runtime.Platform == "win32")
        {
            var name = SemaphoreName(path);
            nint handle;
            try
            {
                handle = await runtime.AcquireWin32(name).ConfigureAwait(false);
            }
            catch (JsonlFileSystemException error) when (error.Code == "EBUSY")
            {
                throw new SessionAlreadyOwnedException(id);
            }

            return new JsonlWriteLease(runtime, id, isWin32: true, posixLock: null, handle);
        }

        // 有界重试：刚释放的创建者 unlink 过的 inode、或者被重建过的路径，
        // 重开一次就落到新文件上。稳态只需要一遍。
        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            IJsonlLeaseLockHandle lockHandle;
            try
            {
                lockHandle = await runtime.FileSystem.OpenAsync(path).ConfigureAwait(false);
            }
            catch (JsonlFileSystemException error) when (error.Code is "EAGAIN" or "EWOULDBLOCK")
            {
                throw new SessionAlreadyOwnedException(id);
            }

            JsonlLockIdentity current;
            try
            {
                current = await runtime.FileSystem.InspectAsync(path).ConfigureAwait(false);
            }
            catch
            {
                await lockHandle.CloseAsync().ConfigureAwait(false);
                throw;
            }

            if (current.Exists && current == lockHandle.Held)
            {
                return new JsonlWriteLease(runtime, id, isWin32: false, lockHandle, semaphore: 0);
            }

            // 锁住的那个 inode 已经不是锁路径上那个文件了：对着现在站在那里的东西重来。
            await lockHandle.CloseAsync().ConfigureAwait(false);
        }

        throw new SessionAlreadyOwnedException(id);
    }

    /// <summary>释放内核锁（关闭描述符或句柄）。幂等。</summary>
    /// <returns>释放完成。</returns>
    public async Task ReleaseAsync()
    {
        if (_released)
        {
            return;
        }

        _released = true;
        if (_isWin32)
        {
            await _runtime.ReleaseWin32(_semaphore).ConfigureAwait(false);
            return;
        }

        await _lock!.CloseAsync().ConfigureAwait(false);
    }

    /// <summary><c>await using</c> 支持：委托给 <see cref="ReleaseAsync"/>。</summary>
    /// <returns>释放完成。</returns>
    public ValueTask DisposeAsync() => new(ReleaseAsync());

    /// <summary>由规范锁路径推出信号量名（上游同样的算法：大小写折叠后取 SHA-256）。</summary>
    /// <param name="path">锁文件路径。</param>
    /// <returns>内核对象名。</returns>
    /// <remarks>
    /// <b>大小写必须折叠。</b> Windows 的路径不区分大小写，同一个目录用两种拼法打开时
    /// 必须落到同一把锁上；不折叠就会出现"两个写者各拿一把锁、各自以为自己是唯一写者"。
    /// <b><c>Local\</c> 不是随便选的。</b> 它把作用域限制在登录会话内，与上游一致。
    /// </remarks>
    public static string SemaphoreName(string path)
    {
        var canonical = Path.GetFullPath(path).ToLowerInvariant();
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))
            .ToLowerInvariant();
        return "Local\\dsh-session-lock-" + digest;
    }

    /// <summary>一次获取绑定的依赖。</summary>
    private sealed record JsonlLeaseRuntime(
        string Platform,
        IJsonlLeaseFileSystem FileSystem,
        Func<string, Task<nint>> AcquireWin32,
        Func<nint, Task> ReleaseWin32)
    {
        public static JsonlLeaseRuntime Create(JsonlLeaseRuntimeOverrides? overrides) =>
            new(
                overrides?.Platform ?? JsonlLeaseRuntimeDefaults.Platform,
                overrides?.FileSystem ?? JsonlLeaseRuntimeDefaults.FileSystem,
                overrides?.AcquireWin32 ?? JsonlLeaseRuntimeDefaults.AcquireSemaphoreAsync,
                overrides?.ReleaseWin32 ?? JsonlLeaseRuntimeDefaults.ReleaseSemaphoreAsync);
    }

    /// <summary>真实平台与真实磁盘。</summary>
    private static class JsonlLeaseRuntimeDefaults
    {
        public static readonly string Platform =
            OperatingSystem.IsWindows() ? "win32" : OperatingSystem.IsMacOS() ? "darwin" : "linux";

        public static readonly IJsonlLeaseFileSystem FileSystem = new JsonlLeaseFileSystem();

        private const uint WaitObject0 = 0;
        private const uint WaitTimeout = 0x00000102;

        public static async Task<nint> AcquireSemaphoreAsync(string name)
        {
            await Task.Yield();
            if (!OperatingSystem.IsWindows())
            {
                throw new PlatformNotSupportedException("named semaphores are a Win32 lock mechanism");
            }

            var handle = CreateSemaphoreW(IntPtr.Zero, 1, 1, name);
            if (handle == IntPtr.Zero)
            {
                throw new JsonlFileSystemException(
                    "EIO", $"CreateSemaphoreW failed with Win32 error {Marshal.GetLastWin32Error()}", name);
            }

            var wait = WaitForSingleObject(handle, 0);
            if (wait == WaitObject0)
            {
                return handle;
            }

            _ = CloseHandle(handle);
            throw wait == WaitTimeout
                ? new JsonlFileSystemException("EBUSY", $"lock semaphore \"{name}\" is held", name)
                : new JsonlFileSystemException(
                    "EIO", $"WaitForSingleObject failed with Win32 error {Marshal.GetLastWin32Error()}", name);
        }

        public static async Task ReleaseSemaphoreAsync(nint handle)
        {
            await Task.Yield();
            var released = ReleaseSemaphore(handle, 1, out _);
            var closed = CloseHandle(handle);
            if (!released || !closed)
            {
                throw new JsonlFileSystemException(
                    "EIO", $"ReleaseSemaphore failed with Win32 error {Marshal.GetLastWin32Error()}", $"handle:{handle}");
            }
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateSemaphoreW(IntPtr security, int initial, int maximum, string name);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ReleaseSemaphore(IntPtr handle, int count, out int previous);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr handle);
    }
}
