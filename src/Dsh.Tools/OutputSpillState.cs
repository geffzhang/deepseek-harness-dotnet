namespace Dsh.Tools;

/// <summary>
/// 一次落盘的文件操作（上游 <c>output.ts</c> 里那几个 <c>node:fs</c> 调用）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这不是「为测试后开缝」——它是上游 <c>SpawnInternals</c> 那个既有注入缝的同构延伸。</b>
/// 上游 <c>OutputCollector</c> 的落盘输入本来就是注入的（<c>SpillOptions</c> 的 <c>dir</c>／
/// <c>maxBytes</c>／<c>onFailure</c>，经 <c>prepareManagedProcessBinding(internals)</c> 解析，
/// 而 <c>internals</c> 是 <c>SpawnInternals</c> 的一部分、被 <c>Dsh.Tools</c> 的调用方
/// 逐层传进来）。本仓把这个「从哪儿落盘」再往前推一格：**怎么落**也是注入的。
/// 于是「什么时候开、什么时候弃、什么时候撤」这套状态机可以在**任何平台**上被逐条判。
/// </para>
/// <para>
/// <b>⚠️ 为什么不把整个 <c>node:fs</c> 抄成一个接口。</b> 上游只用到五个动作
/// （开／写／关／删文件／删目录），而真正参与**决策**的只有「开」与「写」的成败；
/// 「关」的成败决定 <c>SpillPath</c> 撤不撤，「删」的成败完全不影响结果
/// （上游注释原话：<c>A failed unlink leaves at most maxSpillBytes behind</c>）。
/// 把五个都摆出来会让每个实现都得写一堆空方法，反而不如只留决策真正用到的两件事。
/// </para>
/// </remarks>
public interface IOutputSpillStore
{
    /// <summary>
    /// 独占创建一个落盘文件。
    /// </summary>
    /// <param name="fileName">文件名（不含目录）。</param>
    /// <param name="path">成功时给出的完整路径。</param>
    /// <returns>成功时返回一个可写的句柄；失败时返回 <see langword="null"/> 并把原因写进 <paramref name="failure"/>。</returns>
    /// <remarks>
    /// <b>「独占」是契约的一半。</b> 上游是 <c>openSync(file, 'wx', 0o600)</c>：
    /// <c>wx</c> 对已存在的路径失败（<strong>符号链接也算</strong>），
    /// 这样共享 tmp 目录里的路径预测与 symlink 预置都失效。
    /// 失败的原因会原样进 <c>onFailure</c>。
    /// </remarks>
    object? Open(string fileName, out string? path, out Exception? failure);

    /// <summary>往一个句柄追加字节。</summary>
    /// <param name="handle"><see cref="Open"/> 给出的句柄。</param>
    /// <param name="bytes">要写的字节。</param>
    /// <returns>成功为 <see langword="true"/>；失败时原因写进 <paramref name="failure"/>。</returns>
    bool Write(object handle, ReadOnlySpan<byte> bytes, out Exception? failure);

    /// <summary>关掉一个句柄。</summary>
    /// <param name="handle">句柄。</param>
    /// <returns>成功为 <see langword="true"/>；失败表示这次落盘不可信。</returns>
    bool Close(object handle);

    /// <summary>删掉一个落盘文件（失败可容忍）。</summary>
    /// <param name="path">要删的路径。</param>
    void Remove(string path);
}

/// <summary>
/// 一次落盘的决策状态机（上游 <c>OutputCollector</c> 的 <c>spillAll</c>／<c>discardSpill</c>／<c>seal</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本类<strong>不做任何文件 I/O</strong>。</b> 它只决定「这一刻该开、该写、该弃、该撤还是该封」，
/// 并把动作交给 <see cref="IOutputSpillStore"/>。于是这套状态机零平台依赖：
/// 本机是 Windows 也能把 <c>ENOENT</c>／<c>ENOTDIR</c>／<c>ENOSPC</c>／<c>EEXIST</c>
/// 四条失败路逐条走一遍。
/// </para>
/// <para>
/// <b>⚠️ 三个字段的组合就是全部语义</b>：<see cref="Path"/>（对外宣称的那个路径）、
/// <see cref="Disabled"/>（这次落盘已经废了）、以及内部的句柄。
/// <c>readFrom</c>／<c>finalize</c> 只按 <see cref="Path"/> 是否非空决定要不要暴露
/// <c>SpillPath</c>。
/// </para>
/// <para>
/// <b>⚠️ 落盘是「尽力而为」，不是收集的前置条件。</b> 上游注释原话：
/// <c>a spill open or write failure discards the spill, reports once … and never interrupts
/// in-memory collection, because push() runs inside the stream's 'data' listener where a thrown
/// error would become an uncaught exception</c>。所以本类的每个失败路都是
/// **弃掉落盘 ＋ 报一次 ＋ 继续**，绝不抛。
/// </para>
/// </remarks>
public sealed class OutputSpillState
{
    private readonly int _maxBytes;
    private readonly string _label;
    private readonly IOutputSpillStore _store;
    private readonly Action<Exception, string> _onFailure;

    private object? _handle;
    private string? _path;
    private bool _disabled;

    /// <summary>建一个落盘状态机。</summary>
    /// <param name="maxBytes">整流允许落盘的总字节上限。</param>
    /// <param name="label">流标签（进文件名与失败报告）。</param>
    /// <param name="store">真正做文件操作的那一层。</param>
    /// <param name="onFailure">落盘失败时报告一次；同一实例最多报一次。</param>
    /// <exception cref="ArgumentNullException">某个参数为 <see langword="null"/>。</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxBytes"/> 为负。</exception>
    public OutputSpillState(
        int maxBytes,
        string label,
        IOutputSpillStore store,
        Action<Exception, string> onFailure)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxBytes);
        ArgumentNullException.ThrowIfNull(label);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(onFailure);

        _maxBytes = maxBytes;
        _label = label;
        _store = store;
        _onFailure = onFailure;
    }

    /// <summary>当前对外宣称的落盘路径；没有落盘或已弃掉时为 <see langword="null"/>。</summary>
    public string? Path => _path;

    /// <summary>这次落盘是不是已经废了。</summary>
    public bool Disabled => _disabled;

    /// <summary>落盘失败被报告过几次（同一实例应最多一次）。</summary>
    public int FailureReports { get; private set; }

    /// <summary>
    /// 整流走到 <paramref name="totalBytes"/> 时，按需落盘这一块。
    /// </summary>
    /// <param name="overflows">这一块是否让内存窗口溢出（上游那个 <c>overflows</c>）。</param>
    /// <param name="totalBytes">含这一块在内的整流累计字节数。</param>
    /// <param name="priorChunks">已经收集过的块（首次开文件时要回填）。</param>
    /// <param name="chunk">这一块。</param>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 门是「首次溢出 <em>或</em> 已经在落盘」。</b> 上游的判据是
    /// <c>(overflows || this.spillFd !== undefined)</c>——不溢出不落盘；
    /// 但一旦开了文件，之后**每一块**都要追加上去，否则落盘里缺一段。
    /// 只在溢出时写会把落盘变成「每隔几块的稀疏采样」。
    /// </para>
    /// <para>
    /// <b>⚠️ 超上限先弃、再判要不要开。</b> 上游的顺序是
    /// <c>if (this.total &gt; spill.maxBytes) { this.discardSpill(); return }</c>——
    /// 整流一旦超过上限，落盘**再也救不回完整流**，所以要当场弃掉并**不再重开**。
    /// 顺序反了会在超限之后再开一个新文件，那个文件注定不完整。
    /// </para>
    /// <para>
    /// <b>⚠️ 首次开文件要把<strong>已收集的块回填</strong>。</b> 上游是
    /// <c>for (const prior of this.chunks) writeSync(fd, prior)</c>——落盘的目的是**保住完整流**，
    /// 不回填就只有溢出之后的部分，那仍然不是完整流。
    /// </para>
    /// </remarks>
    public void Offer(bool overflows, long totalBytes, IReadOnlyList<byte[]> priorChunks, ReadOnlySpan<byte> chunk)
    {
        ArgumentNullException.ThrowIfNull(priorChunks);

        if (_disabled)
        {
            return;
        }

        // 不溢出且还没开过文件 ⇒ 这一块不落盘（上游那个 `overflows || spillFd !== undefined`）。
        if (!overflows && _handle is null)
        {
            return;
        }

        if (totalBytes > _maxBytes)
        {
            Discard();
            return;
        }

        if (_handle is null && !Open(priorChunks))
        {
            return;
        }

        if (!_store.Write(_handle!, chunk, out var writeFailure))
        {
            Fail(writeFailure ?? new IOException("spill write failed"));
        }
    }

    /// <summary>
    /// 封住落盘文件（流结束时调）。幂等。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 关失败就把 <see cref="Path"/> 撤掉，但句柄照清。</b> 上游注释原话：
    /// <c>A delayed writeback failure makes the spill unreliable; keep the in-memory result but
    /// stop advertising that file</c>。撤掉路径是因为那个文件**可能少了尾巴**——
    /// 让调用方拿到一个不完整的「完整流」比拿不到更坏。
    /// </remarks>
    public void Seal()
    {
        if (_handle is null)
        {
            return;
        }

        var handle = _handle;
        _handle = null;
        if (!_store.Close(handle))
        {
            // 落盘不可信：内存结果照留，但不再宣称有个落盘文件。
            _path = null;
        }
    }

    /// <summary>
    /// 弃掉落盘：关句柄、删文件、从此不再落盘，并报一次失败。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 关失败要<strong>把句柄留着</strong>给 <see cref="Seal"/> 重试。</b>
    /// 上游是 <c>catch { this.spillFd = fd }</c>——丢掉句柄就再也没机会关它，
    /// 而一个没关的文件描述符会一直占着（在 Windows 上还会锁住那个文件）。
    /// <b>⚠️ 删失败完全可容忍。</b> 上游注释：<c>A failed unlink leaves at most maxSpillBytes behind,
    /// never an unbounded file</c>。
    /// </remarks>
    public void Discard()
    {
        var handle = _handle;
        var path = _path;
        _path = null;
        _disabled = true;

        if (handle is not null)
        {
            if (_store.Close(handle))
            {
                _handle = null;
            }
            // 关不掉就把句柄留着：Seal 还要再试一次。
        }

        if (path is not null)
        {
            _store.Remove(path);
        }
    }

    /// <summary>
    /// 按上游的命名规则造一个落盘文件名。
    /// </summary>
    /// <param name="processId">进程号。</param>
    /// <param name="counter">本进程内的第几个落盘文件。</param>
    /// <param name="randomSuffix">6 字节随机数的十六进制串。</param>
    /// <param name="label">流标签。</param>
    /// <returns><c>dsh-subprocess-&lt;pid&gt;-&lt;n&gt;-&lt;hex&gt;-&lt;label&gt;.log</c>。</returns>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 随机后缀不是装饰。</b> 上游是
    /// <c>`dsh-subprocess-${process.pid}-${++spillCounter}-${randomBytes(6).toString('hex')}-${this.label}.log`</c>。
    /// 共享 tmp 目录里，**可预测**的文件名让别的本地用户能预先建一个同名 symlink，
    /// 于是我们那次「独占创建」会写进它指向的地方。<c>wx</c> 挡住了 symlink，
    /// 但随机后缀让预置**根本没机会命中**——两道刀互补。
    /// </para>
    /// <para>
    /// <b>counter 与随机后缀都在，不是冗余。</b> counter 保证同一进程内的两次落盘不会撞名
    /// （即使随机数生成器巧合相同）；随机后缀保证跨进程不撞名（即使两个进程的 counter 都是 1）。
    /// </para>
    /// </remarks>
    public static string SpillFileName(int processId, int counter, string randomSuffix, string label)
    {
        ArgumentNullException.ThrowIfNull(randomSuffix);
        ArgumentNullException.ThrowIfNull(label);
        return "dsh-subprocess-"
            + processId.ToString(System.Globalization.CultureInfo.InvariantCulture)
            + "-"
            + counter.ToString(System.Globalization.CultureInfo.InvariantCulture)
            + "-"
            + randomSuffix
            + "-"
            + label
            + ".log";
    }

    private bool Open(IReadOnlyList<byte[]> priorChunks)
    {
        var fileName = SpillFileName(
            Environment.ProcessId,
            NextCounter(),
            RandomHex6(),
            _label);

        var handle = _store.Open(fileName, out var path, out var openFailure);
        if (handle is null)
        {
            Fail(openFailure ?? new IOException("spill open failed"));
            return false;
        }

        // ⚠️ 路径**只在开成功之后**才发布：失败的 open（含 EEXIST 撞上预置项）
        //    绝不能让 Discard 去 unlink 一个本进程没建过的路径。
        _handle = handle;
        _path = path;

        foreach (var prior in priorChunks)
        {
            if (!_store.Write(handle, prior, out var backfillFailure))
            {
                Fail(backfillFailure ?? new IOException("spill backfill failed"));
                return false;
            }
        }

        return true;
    }

    private void Fail(Exception error)
    {
        Discard();
        FailureReports++;

        // ⚠️ 报告者自己抛也不能变成未捕获异常：它同样跑在流的 data 监听里
        //    （上游原话：a failing logger must not become the uncaught exception this path exists to prevent）。
        try
        {
            _onFailure(error, _label);
        }
        catch
        {
            // 故意吞掉：这一路存在的目的就是**不让失败冒泡**。
        }
    }

    private static int _counter;

    private static int NextCounter() => ++_counter;

    private static string RandomHex6()
    {
        Span<byte> buffer = stackalloc byte[6];
        System.Security.Cryptography.RandomNumberGenerator.Fill(buffer);
        return Convert.ToHexStringLower(buffer);
    }
}
