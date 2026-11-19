namespace Dsh.Tools.Tests;

/// <summary>
/// 一次落盘的决策状态机（上游 <c>packages/subprocess/subprocess-local/src/output.ts</c> 的
/// <c>OutputCollector</c> 落盘半边；判据 <c>tests/spawn.spec.ts</c> 的
/// <c>describe('OutputCollector')</c> 那 12 条要真文件系统的）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片落的是<strong>状态机</strong>，不是文件 I/O。</b> 上游那 12 条判据靠
/// <c>vi.spyOn(fs)</c> 替换模块导出（<c>openSync</c>／<c>writeSync</c>／<c>closeSync</c>／
/// <c>unlinkSync</c> 各注入失败）——C# 没有模块导出替换面。本仓把「怎么落」提成
/// <see cref="IOutputSpillStore"/>，于是那 12 条要注入的失败路**全部可以逐条走**，
/// 而本机是 Windows 也不受影响。
/// </para>
/// <para>
/// <b>⚠️ 那个抽象不是为测试后开的缝。</b> 上游 <c>OutputCollector</c> 的落盘输入本来就是注入的
/// （<c>SpillOptions</c> 的 <c>dir</c>／<c>maxBytes</c>／<c>onFailure</c> 经
/// <c>prepareManagedProcessBinding(internals)</c> 解析，而 <c>internals</c> 是
/// <c>SpawnInternals</c> 的一部分、被调用方逐层传进来）。本仓只是把这个「从哪儿落盘」
/// 再往前推一格到「怎么落」——**同一个缝，同一层**。
/// </para>
/// <para>
/// <b>⚠️ 落盘是尽力而为。</b> 每一条失败路都是「弃掉落盘 ＋ 报一次 ＋ 继续」，绝不抛：
/// <c>push()</c> 跑在流的 <c>'data'</c> 监听里，抛出去就是未捕获异常。
/// </para>
/// </remarks>
public sealed class OutputSpillStateTests
{
    /// <summary>一比一：<c>keeps the tail and spills the full stream to disk</c> 的状态机半边。</summary>
    /// <remarks>
    /// <b>落盘的目的是保住<strong>完整流</strong>。</b> 首次开文件时要把已经收集过的块
    /// **回填**（上游 <c>for (const prior of this.chunks) writeSync(fd, prior)</c>），
    /// 否则文件里只有溢出之后的部分——那仍然不是完整流。
    /// </remarks>
    [Fact]
    public void TheFirstOverflowOpensASpillAndBackfillsTheWholeStream()
    {
        var store = new FakeStore();
        var spill = new OutputSpillState(100, "stdout", store, (_, _) => { });

        var prior = new List<byte[]> { Bytes("aaaa") };
        spill.Offer(overflows: true, totalBytes: 8, prior, Bytes("bbbb"));

        Assert.Equal(1, store.OpenCalls);
        Assert.Equal("aaaabbbb", store.Content(spill.Path!));
        Assert.NotNull(spill.Path);
        Assert.False(spill.Disabled);
        Assert.Equal(0, spill.FailureReports);
    }

    /// <summary>
    /// 补上游判据的一处缺口：开了文件之后<strong>每一块</strong>都追加，不管溢不溢出。
    /// </summary>
    /// <remarks>
    /// <b>上游的门是 <c>overflows || spillFd !== undefined</c>。</b> 只在溢出时写会把落盘
    /// 变成「每隔几块的稀疏采样」——调用方拿它当「完整流」就错了。
    /// </remarks>
    [Fact]
    public void EveryLaterChunkIsAppendedEvenWhenItDoesNotOverflow()
    {
        var store = new FakeStore();
        var spill = new OutputSpillState(100, "stdout", store, (_, _) => { });

        var prior = new List<byte[]> { Bytes("aaaa") };
        spill.Offer(overflows: true, totalBytes: 8, prior, Bytes("bbbb"));
        spill.Offer(overflows: false, totalBytes: 9, [], Bytes("c"));
        spill.Offer(overflows: false, totalBytes: 10, [], Bytes("d"));

        Assert.Equal("aaaabbbbcd", store.Content(spill.Path!));
        Assert.Equal(1, store.OpenCalls);
    }

    /// <summary>
    /// 补上游判据的一处缺口：不溢出、也没开过文件 ⇒ <strong>一个文件都不建</strong>。
    /// </summary>
    /// <remarks>
    /// <b>这是「没落盘」与「落了盘但空」的区别。</b> 上游那条
    /// <c>a collect mode without spill keeps only the in-memory tail (no file)</c>
    /// 断的是「目录里没有文件」；这里断的是「Open 一次都没调」。
    /// </remarks>
    [Fact]
    public void NoSpillFileIsCreatedWhileTheStreamStaysWithinTheCap()
    {
        var store = new FakeStore();
        var spill = new OutputSpillState(100, "stdout", store, (_, _) => { });

        spill.Offer(overflows: false, totalBytes: 4, [], Bytes("aaaa"));
        spill.Offer(overflows: false, totalBytes: 8, [], Bytes("bbbb"));

        Assert.Equal(0, store.OpenCalls);
        Assert.Null(spill.Path);
        Assert.False(spill.Disabled);
    }

    /// <summary>
    /// 一比一：<c>discards a spill that exceeds its configured cap</c>。
    /// </summary>
    /// <remarks>
    /// <b>整流超上限 ⇒ 落盘再也救不回完整流 ⇒ 当场弃掉、删文件、不再重开。</b>
    /// 上游 <c>if (this.total &gt; spill.maxBytes) { this.discardSpill(); return }</c>。
    /// 判据还要钉「文件真的被删了」——只把 <c>Path</c> 置空而不删，磁盘上会留垃圾。
    /// </remarks>
    [Fact]
    public void ASpillOverItsCapIsDiscardedAndItsFileRemoved()
    {
        var store = new FakeStore();
        var spill = new OutputSpillState(8, "bounded", store, (_, _) => { });

        spill.Offer(overflows: true, totalBytes: 8, [Bytes("aaaa")], Bytes("bbbb"));
        var path = spill.Path;
        Assert.NotNull(path);
        Assert.Equal("aaaabbbb", store.Content(path));

        // 整流走到 9（超上限 8）。
        spill.Offer(overflows: true, totalBytes: 9, [], Bytes("c"));

        Assert.Null(spill.Path);
        Assert.True(spill.Disabled);
        Assert.Equal(1, store.RemoveCalls);
        Assert.Contains(path, store.RemovedPaths);
        Assert.False(store.Exists(path));

        // 弃掉之后不再重开。
        spill.Offer(overflows: true, totalBytes: 13, [], Bytes("dddd"));
        Assert.Equal(1, store.OpenCalls);
    }

    /// <summary>
    /// 一比一：<c>does not create a spill when the first overflowing chunk exceeds the cap</c>。
    /// </summary>
    /// <remarks>
    /// <b>第一块就超上限 ⇒ 一个文件都不建。</b> 这一刻「回填」没有意义（整流已经超限），
    /// 而建一个注定不完整的文件会让调用方以为缺口捞得回来。
    /// </remarks>
    [Fact]
    public void TheFirstOverflowNeverOpensAFileWhenTheWholeStreamAlreadyExceedsTheCap()
    {
        var store = new FakeStore();
        var spill = new OutputSpillState(4, "no-spill", store, (_, _) => { });

        spill.Offer(overflows: true, totalBytes: 8, [], Bytes("abcdefgh"));

        Assert.Equal(0, store.OpenCalls);
        Assert.Null(spill.Path);
        Assert.True(spill.Disabled);
    }

    /// <summary>
    /// 一比一：<c>contains close failures and drops the spill path</c>。
    /// </summary>
    /// <remarks>
    /// <b>关失败 ⇒ 那个文件不可信 ⇒ 撤掉路径，但内存结果照留。</b>
    /// 上游注释：<c>A delayed writeback failure makes the spill unreliable; keep the in-memory
    /// result but stop advertising that file</c>。让调用方拿到一个「少了尾巴的完整流」比拿不到更坏。
    /// </remarks>
    [Fact]
    public void ACloseFailureWithdrawsTheSpillPathWithoutThrowing()
    {
        var store = new FakeStore();
        var spill = new OutputSpillState(100, "closefail", store, (_, _) => { });

        spill.Offer(overflows: true, totalBytes: 8, [Bytes("aaaa")], Bytes("bbbb"));
        Assert.NotNull(spill.Path);

        store.FailNextClose = true;
        var exception = Record.Exception(spill.Seal);

        Assert.Null(exception);
        Assert.False(store.FailNextClose, "失败只能被消费一次");
        Assert.Null(spill.Path);
        Assert.Equal(1, store.CloseCalls);
    }

    /// <summary>
    /// 一比一：<c>contains cleanup failures while disabling an oversize spill</c> 的**关失败半边**。
    /// </summary>
    /// <remarks>
    /// <b>关不掉要把句柄留着给 <see cref="OutputSpillState.Seal"/> 重试。</b>
    /// 上游是 <c>catch { this.spillFd = fd }</c>——丢掉句柄就再也没机会关它，
    /// 而一个没关的描述符会一直占着（Windows 上还会锁住文件）。
    /// <b>删失败完全可容忍</b>（上游：<c>A failed unlink leaves at most maxSpillBytes behind</c>）。
    /// </remarks>
    [Fact]
    public void ACleanupFailureIsContainedAndTheHandleIsKeptForARetry()
    {
        var store = new FakeStore();
        var spill = new OutputSpillState(8, "cleanup-fail", store, (_, _) => { });

        spill.Offer(overflows: true, totalBytes: 8, [Bytes("aaaa")], Bytes("bbbb"));
        var path = spill.Path!;
        store.FailNextClose = true;
        store.FailNextRemove = true;
        var exception = Record.Exception(() => spill.Offer(overflows: true, totalBytes: 9, [], Bytes("c")));

        Assert.Null(exception);
        Assert.True(spill.Disabled);
        Assert.Null(spill.Path);

        Assert.Equal(1, store.CloseCalls);
        Assert.Equal(1, store.LiveHandles);
        spill.Seal();
        Assert.Equal(0, store.LiveHandles);

        // 删失败不抛、不重试。
        Assert.Equal(1, store.RemoveCalls);
        Assert.True(store.Exists(path), "删失败时文件还在——上游明确容忍这一点");
    }

    /// <summary>
    /// 一比一：<c>keeps collecting when the spill directory has been removed (ENOENT on open)</c>。
    /// </summary>
    /// <remarks>
    /// <b>开失败 ⇒ 弃掉、报一次、继续收集。</b> 这一路存在的理由就是「落盘是恢复辅助，
    /// 不是收集的前置条件」。
    /// </remarks>
    [Fact]
    public void AnOpenFailureIsReportedOnceAndCollectionContinues()
    {
        var reports = new List<(Exception Error, string Label)>();
        var store = new FakeStore { FailOpen = true };
        var spill = new OutputSpillState(100, "enoent", store, (error, label) => reports.Add((error, label)));

        var exception = Record.Exception(() =>
            spill.Offer(overflows: true, totalBytes: 8, [Bytes("aaaa")], Bytes("bbbb")));

        Assert.Null(exception);
        Assert.Single(reports);
        Assert.Equal("enoent", reports[0].Label);
        Assert.True(spill.Disabled);
        Assert.Null(spill.Path);

        // 弃掉之后再也不试（不再报第二次、也不再开）。
        spill.Offer(overflows: true, totalBytes: 12, [], Bytes("cccc"));
        Assert.Single(reports);
        Assert.Equal(1, store.OpenCalls);
    }

    /// <summary>
    /// 一比一：<c>withdraws a spill whose append fails after the file exists (ENOSPC on write)</c>。
    /// </summary>
    /// <remarks>
    /// <b>写失败 ⇒ 那个文件已经缺了一段 ⇒ 撤掉并删。</b> 与「关失败只撤不删」不同：
    /// 写失败时文件是本进程建的、而且注定不完整，留着它只会误导。
    /// </remarks>
    [Fact]
    public void AWriteFailureAfterTheFileExistsDiscardsTheSpill()
    {
        var reports = new List<Exception>();
        var store = new FakeStore();
        var spill = new OutputSpillState(100, "enospc", store, (error, _) => reports.Add(error));

        spill.Offer(overflows: true, totalBytes: 8, [Bytes("aaaa")], Bytes("bbbb"));
        var path = spill.Path!;

        store.FailNextWrite = true;
        spill.Offer(overflows: false, totalBytes: 9, [], Bytes("c"));

        Assert.Single(reports);
        Assert.True(spill.Disabled);
        Assert.Null(spill.Path);
        Assert.False(store.Exists(path), "写失败要连文件一起删");
    }

    /// <summary>
    /// 一比一：<c>does not unlink a path it never created when the exclusive open fails (EEXIST)</c>。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>这是最要紧的一条：绝不能删一个本进程没建过的路径。</b> 共享 tmp 目录里，
    /// 别的本地用户可以预置一个同名 symlink；如果 <c>open</c> 失败之后还去
    /// <c>unlink</c>，我们就在删别人（或别的进程）的文件。
    /// </para>
    /// <para>
    /// <b>上游的做法是「路径只在开成功之后才发布」</b>（注释原话：
    /// <c>The path is published only once the open succeeded, so a failed open (EEXIST on a
    /// planted entry included) never lets discardSpill unlink a path this process did not create</c>）。
    /// 本仓把这条钉成「<c>Open</c> 失败 ⇒ <c>Remove</c> 一次都不调」。
    /// </para>
    /// </remarks>
    [Fact]
    public void AFailedExclusiveOpenNeverUnlinksAPathItDidNotCreate()
    {
        var store = new FakeStore { FailOpen = true, PublishPathOnFailure = "/tmp/planted-symlink.log" };
        var spill = new OutputSpillState(100, "eexist", store, (_, _) => { });

        spill.Offer(overflows: true, totalBytes: 8, [Bytes("aaaa")], Bytes("bbbb"));

        Assert.Equal(0, store.RemoveCalls);
        Assert.Empty(store.RemovedPaths);
        Assert.Null(spill.Path);
    }

    /// <summary>
    /// 一比一：<c>contains a reporter that throws and keeps collecting</c>。
    /// </summary>
    /// <remarks>
    /// <b>报告者自己也抛，也绝不能冒出去。</b> 上游注释：
    /// <c>a failing logger must not become the uncaught exception this path exists to prevent</c>。
    /// 它同样跑在流的 <c>'data'</c> 监听里。
    /// </remarks>
    [Fact]
    public void AReporterThatThrowsIsContained()
    {
        var store = new FakeStore { FailOpen = true };
        var spill = new OutputSpillState(100, "loud-reporter", store, (_, _) => throw new InvalidOperationException("boom"));

        var exception = Record.Exception(() =>
            spill.Offer(overflows: true, totalBytes: 8, [Bytes("aaaa")], Bytes("bbbb")));

        Assert.Null(exception);
        Assert.True(spill.Disabled);
        Assert.Equal(1, spill.FailureReports);
    }

    /// <summary>
    /// 补上游判据的一处缺口：落盘文件名带<strong>进程号、序号、随机后缀与标签</strong>。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>随机后缀不是装饰。</b> 共享 tmp 目录里，可预测的文件名让别的本地用户能预先建一个
    /// 同名 symlink，于是那次「独占创建」会写进它指向的地方。<c>wx</c> 挡住了 symlink，
    /// 但随机后缀让预置<strong>根本没机会命中</strong>——两道刀互补。
    /// </para>
    /// <para>
    /// <b>counter 与随机后缀都在，不是冗余。</b> counter 保证同一进程内两次落盘不撞名
    /// （即使随机数巧合相同）；随机后缀保证跨进程不撞名（即使两个进程的 counter 都是 1）。
    /// </para>
    /// </remarks>
    [Fact]
    public void TheSpillFileNameCarriesThePidTheCounterTheRandomSuffixAndTheLabel()
    {
        Assert.Equal(
            "dsh-subprocess-4242-1-0a1b2c3d4e5f-stdout.log",
            OutputSpillState.SpillFileName(4242, 1, "0a1b2c3d4e5f", "stdout"));

        Assert.Equal(
            "dsh-subprocess-1-2-deadbeef0000-stderr.log",
            OutputSpillState.SpillFileName(1, 2, "deadbeef0000", "stderr"));

        // 序号与随机后缀**各自**都要出现：只留一个的实现会让另一个白写着。
        var one = OutputSpillState.SpillFileName(7, 1, "aaaaaaaaaaaa", "stdout");
        var two = OutputSpillState.SpillFileName(7, 2, "aaaaaaaaaaaa", "stdout");
        Assert.NotEqual(one, two);

        var a = OutputSpillState.SpillFileName(7, 1, "aaaaaaaaaaaa", "stdout");
        var b = OutputSpillState.SpillFileName(7, 1, "bbbbbbbbbbbb", "stdout");
        Assert.NotEqual(a, b);
    }

    /// <summary>
    /// 补上游判据的一处缺口：<c>Seal</c> <strong>幂等</strong>，且在没落盘时是 no-op。
    /// </summary>
    /// <remarks>
    /// <b>上游注释：<c>Idempotent; the spawn path seals both collectors at settlement so reads
    /// after exit never point at a still-open file</c>。</b> 不幂等会让第二次 <c>Seal</c>
    /// 关一个已经关掉的描述符，或者在 Windows 上报错。
    /// </remarks>
    [Fact]
    public void SealingTwiceClosesOnlyOnceAndIsANoOpWithoutASpill()
    {
        var store = new FakeStore();
        var spill = new OutputSpillState(100, "stdout", store, (_, _) => { });

        // 没落盘 ⇒ no-op。
        spill.Seal();
        Assert.Equal(0, store.CloseCalls);

        spill.Offer(overflows: true, totalBytes: 8, [Bytes("aaaa")], Bytes("bbbb"));
        spill.Seal();
        spill.Seal();

        Assert.Equal(1, store.CloseCalls);
        Assert.Equal(0, store.LiveHandles);
        Assert.NotNull(spill.Path);
    }

    /// <summary>
    /// 补上游判据的一处缺口：<paramref name="maxBytes"/> 为负当场抛。
    /// </summary>
    /// <remarks>
    /// <b>负数上限会让「超上限」这一判定恒成立</b>——落盘一次都开不了，
    /// 而调用方看不出「是我传错了」还是「磁盘满了」。
    /// </remarks>
    [Fact]
    public void ANegativeCapIsRejectedAtConstruction()
    {
        var store = new FakeStore();

        Assert.Throws<ArgumentOutOfRangeException>(() => new OutputSpillState(-1, "stdout", store, (_, _) => { }));
        Assert.Throws<ArgumentNullException>(() => new OutputSpillState(1, "stdout", null!, (_, _) => { }));
    }

    private static byte[] Bytes(string text) => System.Text.Encoding.UTF8.GetBytes(text);

    /// <summary>注入的落盘存储（等价于上游 <c>vi.spyOn(node:fs, ...)</c> 那一路）。</summary>
    private sealed class FakeStore : IOutputSpillStore
    {
        private readonly Dictionary<string, List<byte>> _files = new(StringComparer.Ordinal);
        private readonly Dictionary<object, string> _handles = [];
        private readonly List<string> _removed = [];
        private int _removeCalls;
        private int _nextHandle = 1;

        public int OpenCalls { get; private set; }

        public int CloseCalls { get; private set; }

        public int RemoveCalls => _removeCalls;

        public IReadOnlyList<string> RemovedPaths => _removed;

        public bool FailOpen { get; set; }

        public bool FailNextClose { get; set; }

        public bool FailNextRemove { get; set; }

        public bool FailNextWrite { get; set; }

        /// <summary>开失败时**仍然**给出一个路径——用来验「不许删它」。</summary>
        public string? PublishPathOnFailure { get; set; }

        public int LiveHandles => _handles.Count;

        public object? Open(string fileName, out string? path, out Exception? failure)
        {
            OpenCalls++;
            if (FailOpen)
            {
                // ⚠️ 关键：失败时**照样**把路径交出去，模拟「预置的 symlink 就在那个位置」。
                //    一个错误实现会拿这个路径去 unlink ⇒ 判据要能看见。
                path = PublishPathOnFailure;
                failure = new IOException("EEXIST: file already exists");
                return null;
            }

            path = "/tmp/dsh-spill/" + fileName;
            var handle = _nextHandle++;
            _handles[handle] = path;
            _files[path] = [];
            failure = null;
            return handle;
        }

        public bool Write(object handle, ReadOnlySpan<byte> bytes, out Exception? failure)
        {
            if (FailNextWrite)
            {
                FailNextWrite = false;
                failure = new IOException("ENOSPC: no space left on device");
                return false;
            }

            if (!_handles.TryGetValue(handle, out var path) || !_files.TryGetValue(path, out var buffer))
            {
                failure = new IOException("EBADF: bad file descriptor");
                return false;
            }

            buffer.AddRange(bytes.ToArray());
            failure = null;
            return true;
        }

        public bool Close(object handle)
        {
            CloseCalls++;
            if (FailNextClose)
            {
                FailNextClose = false;
                return false;
            }

            return _handles.Remove(handle);
        }

        public void Remove(string path)
        {
            // ⚠️ 被调用次数与「真删成功」是两件事：判据要的是前者（上游那条
            //    `contains cleanup failures` 断的是「unlink 被尝试过」）。
            _removeCalls++;
            if (FailNextRemove)
            {
                FailNextRemove = false;
                return;
            }

            _files.Remove(path);
            _removed.Add(path);
        }

        public string Content(string path) =>
            System.Text.Encoding.UTF8.GetString([.. _files[path]]);

        public bool Exists(string path) => _files.ContainsKey(path);
    }
}
