namespace Dsh.Boot.AppBoot.Tests;

using Dsh.AtomicWrite;

/// <summary>
/// 记录调用顺序的文件系统接缝：转发给真实磁盘，只把"做了哪些动作"记下来。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么需要它。</b> 这一层有两条契约在真磁盘上**看不出来**：
/// ① 落盘必须走写锁（"两个并发授权不丢一个"需要真并发才观察得到，而并发测试是概率的）；
/// ② 落盘必须是"随机后缀兄弟文件 ＋ 改名"（半份文件只在进程被杀的那一刻出现）。
/// 上游的写法是 `vi.mock('node:fs/promises')` 记调用序列，本仓照做——断言的是**顺序**
/// （先建目录、再拿锁、再写临时文件、改名、最后释放锁），不是"调了几次"。
/// </para>
/// <para>
/// <b>不伪造行为。</b> 每个动作都真的落到磁盘（转发给 <see cref="PhysicalFileSystem"/>），
/// 所以用例同时还能断言"文件里到底是什么"；只记录不伪造，是因为要判的两件事里
/// 有一件（原子替换的结果）必须由真磁盘给出。
/// </para>
/// </remarks>
internal sealed class RecordingFileSystem : IAtomicFileSystem
{
    private readonly IAtomicFileSystem _inner = PhysicalFileSystem.Instance;

    /// <summary>按发生顺序记录的动作，形如 <c>write compatibility.json.lock</c>。</summary>
    public List<string> Calls { get; } = [];

    /// <inheritdoc />
    public bool IsWindows => _inner.IsWindows;

    /// <inheritdoc />
    public int CurrentProcessId => _inner.CurrentProcessId;

    /// <inheritdoc />
    public void CreateDirectory(string path, UnixFileMode? mode)
    {
        Calls.Add($"mkdir {Path.GetFileName(path)}");
        _inner.CreateDirectory(path, mode);
    }

    /// <inheritdoc />
    public Task WriteNewAsync(string path, ReadOnlyMemory<byte> content, UnixFileMode mode)
    {
        Calls.Add($"write {Path.GetFileName(path)}");
        return _inner.WriteNewAsync(path, content, mode);
    }

    /// <inheritdoc />
    public Task RenameAsync(string source, string target)
    {
        Calls.Add($"rename {Path.GetFileName(source)} {Path.GetFileName(target)}");
        return _inner.RenameAsync(source, target);
    }

    /// <inheritdoc />
    public Task DeleteAsync(string path)
    {
        Calls.Add($"delete {Path.GetFileName(path)}");
        return _inner.DeleteAsync(path);
    }

    /// <inheritdoc />
    public Task<string?> TryReadTextAsync(string path)
    {
        Calls.Add($"read {Path.GetFileName(path)}");
        return _inner.TryReadTextAsync(path);
    }

    /// <inheritdoc />
    public Task<bool> ExistsAsync(string path)
    {
        Calls.Add($"exists {Path.GetFileName(path)}");
        return _inner.ExistsAsync(path);
    }

    /// <inheritdoc />
    public bool ReportsAbsent(int pid) => _inner.ReportsAbsent(pid);

    /// <inheritdoc />
    public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        Calls.Add($"delay {delay.TotalMilliseconds:0}");
        return _inner.DelayAsync(delay, cancellationToken);
    }
}
