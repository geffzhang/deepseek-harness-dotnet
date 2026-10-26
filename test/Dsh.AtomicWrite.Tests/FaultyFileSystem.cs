namespace Dsh.AtomicWrite.Tests;

/// <summary>
/// 带故障注入的文件系统：**包住真实实现**，只拦上游那 20 条用例需要拦的几个动作。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么不是"假文件系统"。</b> 上游用 `vi.mock` 只替换 <c>rename</c> / <c>rm</c> / <c>writeFile</c>
/// 三个函数，其余（`mkdir` / `readFile` / `lstat` / 真改名）照旧走真磁盘——因为那一半的行为
/// 恰恰是被判的对象。本仓照同一分工：除下面这几个钩子之外一律转发给 <see cref="PhysicalFileSystem"/>。
/// 全盘假的实现会把"真的能改名吗"这条一起假掉。
/// </para>
/// <para>
/// <b><see cref="IsWindows"/> 是变量，不是事实。</b> 上游靠 `vi.spyOn(process, 'platform', 'get')`
/// 改写平台，本仓靠这个属性。差别在于：上游那条"非 Windows 不重试"的用例在 Linux/macOS 上
/// 天然成立（于是它其实什么都没判），而这里两边都能判、都必须判。
/// </para>
/// </remarks>
internal sealed class FaultyFileSystem : IAtomicFileSystem
{
    private readonly IAtomicFileSystem _inner = PhysicalFileSystem.Instance;

    /// <summary>平台：默认是真实平台，用例可以改。</summary>
    public bool Windows { get; set; } = OperatingSystem.IsWindows();

    /// <inheritdoc />
    public bool IsWindows => Windows;

    /// <summary>本进程 pid：默认真实值，用例可以改（判"是不是自己的锁"用的就是它）。</summary>
    public int ProcessId { get; set; } = Environment.ProcessId;

    /// <inheritdoc />
    public int CurrentProcessId => ProcessId;

    /// <summary>进程探针；省略就转发真实实现。传 <c>_ =&gt; true</c> 表示"全都证明不在了"。</summary>
    public Func<int, bool>? Probe { get; set; }

    /// <inheritdoc />
    public bool ReportsAbsent(int pid) => Probe?.Invoke(pid) ?? _inner.ReportsAbsent(pid);

    /// <summary>接下来若干次改名要抛什么。<see langword="null"/> 表示抛一个**没有分类**的 IO 错误。</summary>
    public Queue<AtomicFileErrorCode?> RenameFailures { get; } = new();

    /// <summary>改名被调了几次（判"重试 9 次"与"一次都不重试"）。</summary>
    public int RenameAttempts { get; private set; }

    /// <summary>claim 文件的删除是否失败。</summary>
    public bool ClaimRemovalFails { get; set; }

    /// <summary>锁文件的删除是否失败。</summary>
    public bool LockRemovalFails { get; set; }

    /// <summary>claim 文件写完之后要做的事（模拟"另一个竞争者抢先"）。</summary>
    public Func<string, Task>? AfterClaim { get; set; }

    /// <summary>claim 创建要抛哪一类错；<see langword="null"/> 表示不抛。</summary>
    public AtomicFileErrorCode? ClaimFailure { get; set; }

    /// <summary>锁的独占创建还要失败几次（用 <see cref="AtomicFileErrorCode.Permission"/>）。</summary>
    public int LockCreateFailures { get; set; }

    /// <summary>失败之前先把锁删掉（模拟"对方恰好在这一瞬间释放"）。</summary>
    public bool ReleaseLockBeforeProbe { get; set; }

    /// <summary>每次退避请求的时长，按请求顺序记录（判退避序列用）。</summary>
    public List<TimeSpan> Backoffs { get; } = [];

    /// <inheritdoc />
    public void CreateDirectory(string path, UnixFileMode? mode) => _inner.CreateDirectory(path, mode);

    /// <inheritdoc />
    public Task WriteNewAsync(string path, ReadOnlyMemory<byte> content, UnixFileMode mode)
    {
        if (path.Contains(".lock.takeover-", StringComparison.Ordinal))
        {
            if (ClaimFailure is { } failure)
            {
                throw new AtomicFileSystemException(failure, $"{failure}: injected claim failure");
            }

            var written = _inner.WriteNewAsync(path, content, mode);
            return AfterClaim is null ? written : AfterClaimThen(path, written);
        }

        if (LockCreateFailures > 0 && path.EndsWith(".lock", StringComparison.Ordinal))
        {
            LockCreateFailures--;

            // 上游让 mock 在抛之前先把锁删掉，模拟"Windows 上对方在你探测之前释放"。
            if (ReleaseLockBeforeProbe) _inner.DeleteAsync(path).GetAwaiter().GetResult();
            throw new AtomicFileSystemException(AtomicFileErrorCode.Permission, "EPERM: injected exclusive-create failure");
        }

        return _inner.WriteNewAsync(path, content, mode);
    }

    /// <inheritdoc />
    public Task RenameAsync(string source, string target)
    {
        RenameAttempts += 1;
        if (RenameFailures.Count > 0)
        {
            var code = RenameFailures.Dequeue();
            if (code is null) throw new IOException("injected rename failure without a code");
            throw new AtomicFileSystemException(code.Value, $"{code}: injected rename failure");
        }

        return _inner.RenameAsync(source, target);
    }

    /// <inheritdoc />
    public Task DeleteAsync(string path)
    {
        if (ClaimRemovalFails && path.Contains(".lock.takeover-", StringComparison.Ordinal))
        {
            throw new AtomicFileSystemException(AtomicFileErrorCode.Busy, "EBUSY: injected claim removal failure");
        }

        if (LockRemovalFails && path.EndsWith(".lock", StringComparison.Ordinal))
        {
            throw new AtomicFileSystemException(AtomicFileErrorCode.Busy, "EBUSY: injected lock removal failure");
        }

        return _inner.DeleteAsync(path);
    }

    /// <inheritdoc />
    public Task<string?> TryReadTextAsync(string path) => _inner.TryReadTextAsync(path);

    /// <inheritdoc />
    public Task<bool> ExistsAsync(string path) => _inner.ExistsAsync(path);

    /// <inheritdoc />
    /// <remarks>
    /// <b>记录请求的时长，但只真等 2 毫秒。</b> 判据关心的是"退了几次、每次退多久"（那是协议里
    /// 唯一写死的时序），不关心墙上时间；真按 20/40/80/160/200 等满，一条用例就要一秒多，
    /// 而超时那几条要靠真等待才等得到 50 毫秒的期限。两个目的用同一条钩子满足。
    /// </remarks>
    public async Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        Backoffs.Add(delay);
        await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(delay.TotalMilliseconds, 2)), cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task AfterClaimThen(string path, Task written)
    {
        await written.ConfigureAwait(false);
        var hook = AfterClaim;
        AfterClaim = null;
        if (hook is not null) await hook(path).ConfigureAwait(false);
    }
}
