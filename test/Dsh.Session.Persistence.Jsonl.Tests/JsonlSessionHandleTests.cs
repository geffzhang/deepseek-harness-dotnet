namespace Dsh.Session.Persistence.Jsonl.Tests;

using Dsh.Session;
using Dsh.Session.Persistence;

/// <summary>一个不碰磁盘的句柄存储（<see cref="IJsonlHandleStorage"/> 的假件）。</summary>
/// <remarks>
/// <para>
/// <b>它模拟的是"磁盘上那份日志"，不是"方法被调了几次"。</b> <see cref="Log"/> 就是产物里
/// 的事件序列，<see cref="Batches"/> 记下每次真正落盘的批次——因为这一层最有价值的判据
/// 是**顺序**（撕裂尾巴先截、恢复的尾巴再写、最后才是新的批次），而顺序只能看批次序列。
/// </para>
/// <para>
/// 三个注入缝：<see cref="OnPersistBatch"/>（让落盘失败）、<see cref="OnReleaseLease"/>
/// （让释放失败）、<see cref="Pending"/>（假装这个 id 还挂在本进程的待物化表里）。
/// </para>
/// </remarks>
internal sealed class HandleStorageFake : IJsonlHandleStorage
{
    /// <summary>磁盘上的日志（按落盘顺序）。</summary>
    public List<SessionEvent> Log { get; } = [];

    /// <summary>每次落盘的批次（含恢复尾巴那一次）。</summary>
    public List<IReadOnlyList<SessionEvent>> Batches { get; } = [];

    /// <summary>每次落盘时这份会话是否已经物化。</summary>
    public List<bool> MaterializedAtWrite { get; } = [];

    /// <summary>头物化了几次。</summary>
    public int HeaderWrites { get; private set; }

    /// <summary>撕裂截断了几次，及每次截到哪。</summary>
    public List<long> Truncations { get; } = [];

    /// <summary>取了几次写锁。</summary>
    public int LeaseAcquisitions { get; private set; }

    /// <summary>释放了几次写锁。</summary>
    public int LeaseReleases { get; private set; }

    /// <summary>被释放掉的句柄记录（<see cref="ReleaseHandle"/>）。</summary>
    public List<(SessionId Id, bool Materialized)> Released { get; } = [];

    /// <summary>
    /// 要回接的记账器。真实装配里 <c>releaseHandle</c> 就是 <c>tracker.release</c>：
    /// 不接这根线，"句柄关了但记账没交还"这种错就观察不到。
    /// </summary>
    public JsonlBackendTracker? Tracker { get; set; }

    /// <summary>解析当前世代路径返回什么；默认 <c>log.jsonl</c>。</summary>
    public string? CurrentPath { get; set; } = "log.jsonl";

    /// <summary>读取已存储日志时的事件状态。</summary>
    public SessionSeedEventState EventState { get; set; } = SessionSeedEventState.Detached;

    /// <summary><see cref="HasPendingSession"/> 的返回值。</summary>
    public bool Pending { get; set; }

    /// <summary>落盘注入缝：返回值即"这次落盘"的结果。</summary>
    public Func<SessionHeader, IReadOnlyList<SessionEvent>, bool, Task>? OnPersistBatch { get; set; }

    /// <summary>释放注入缝。</summary>
    public Func<Task>? OnReleaseLease { get; set; }

    /// <summary>读取注入缝。</summary>
    public Func<string, SessionId, Task<SessionHandleReadResult>>? OnReadStoredLog { get; set; }

    /// <inheritdoc />
    public Task PersistBatchAsync(
        SessionHeader header,
        IReadOnlyList<SessionEvent> events,
        bool isMaterialized,
        SessionLogOffset inheritedEventCount)
    {
        return PersistCoreAsync(header, events, isMaterialized);
    }

    private async Task PersistCoreAsync(SessionHeader header, IReadOnlyList<SessionEvent> events, bool isMaterialized)
    {
        if (OnPersistBatch is not null)
        {
            await OnPersistBatch(header, events, isMaterialized);
        }

        // 只有**真的落了**才记账：这个假件模拟的是磁盘，而失败的那次什么都没写下去。
        Batches.Add(events);
        MaterializedAtWrite.Add(isMaterialized);
        Log.AddRange(events);
    }

    /// <inheritdoc />
    public Task PersistHeaderAsync(SessionHeader header, SessionLogOffset inheritedEventCount)
    {
        HeaderWrites++;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task TruncateTornTailAsync(SessionHeader header, long truncateTo)
    {
        Truncations.Add(truncateTo);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<string?> ResolveCurrentLogAsync(SessionId id, CancellationToken cancellationToken = default) =>
        Task.FromResult(CurrentPath);

    /// <inheritdoc />
    public Task<SessionHandleReadResult> ReadStoredLogAsync(
        string path,
        SessionId expectedId,
        CancellationToken cancellationToken = default) =>
        OnReadStoredLog is not null
            ? OnReadStoredLog(path, expectedId)
            : Task.FromResult(new SessionHandleReadResult(EventState, [.. Log]));

    /// <inheritdoc />
    public bool HasPendingSession(SessionId id) => Pending;

    /// <inheritdoc />
    public Task<IJsonlWriteLease> AcquireWriteLeaseAsync(SessionHeader header)
    {
        LeaseAcquisitions++;
        return Task.FromResult<IJsonlWriteLease>(new LeaseFake(this));
    }

    /// <inheritdoc />
    public void ReleaseHandle(JsonlSessionHandle handle, bool materialized)
    {
        Released.Add((handle.Id, materialized));
        Tracker?.Release(handle, materialized);
    }

    /// <summary>一个假租约：释放计数并可注入失败。</summary>
    private sealed class LeaseFake(HandleStorageFake owner) : IJsonlWriteLease
    {
        private bool _released;

        public async Task ReleaseAsync()
        {
            if (_released)
            {
                return;
            }

            _released = true;
            if (owner.OnReleaseLease is not null)
            {
                await owner.OnReleaseLease();
            }

            owner.LeaseReleases++;
        }
    }
}

/// <summary>
/// 写句柄与进程内记账（上游 <c>storage.ts</c> 571 行）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一组钉的是句柄自己的判据面</b>：串行链、读单调、活写缓冲的攒批与失败保留、
/// close 的排空与聚合、以及单写者所有权与拆除扫描。压缩、世代、租约、原子发布全在
/// <see cref="IJsonlHandleStorage"/> 后面，一个字节都不碰磁盘。
/// </para>
/// <para>
/// <b>上游那份 spec 里对应的是两处</b>：<c>session-persistence/tests/live-write-contract.ts</c>
/// 的 12 条（任何后端都要满足的活写契约）与 <c>jsonl.spec.ts</c> 里那几条撞到句柄与记账的
/// （空追加不物化 / 服务级 flush 跳过构造中的占位 / 拆解聚合 / 读不倒退）。其余各条属
/// <c>index.ts</c> 的装配面。
/// </para>
/// </remarks>
public sealed class JsonlSessionHandleTests
{
    private static SessionHeader Header(string id = "s") => new()
    {
        Id = new SessionId(id),
        CreatedAt = 1_700_000_000_000,
        Cwd = "/work",
        IsSeeded = false,
    };

    private static TurnStartEvent TurnStart(long seq, long turn = 1) =>
        new(turn) { Seq = new SessionSeq(seq), Time = 1 };

    private static TurnEndEvent TurnEnd(long seq, long turn = 1) =>
        new(turn, new CompletedTurnEnd()) { Seq = new SessionSeq(seq), Time = 2 };

    private static (JsonlSessionHandle Handle, HandleStorageFake Storage) Write(
        string id = "s",
        JsonlStorageHandleState? state = null)
    {
        var storage = new HandleStorageFake();
        var handle = new JsonlSessionHandle(
            storage,
            new SessionId(id),
            Header(id),
            SessionAccess.Write,
            state ?? new JsonlStorageHandleState { InheritedEventCount = SessionLogOffset.Zero });
        return (handle, storage);
    }

    [Fact]
    public async Task AnUnmaterializedWriteHandleReadsAsADetachedEmptyLog()
    {
        var (handle, storage) = Write();

        var result = await handle.ReadAsync();

        Assert.Equal(SessionSeedEventState.Detached, result.EventState);
        Assert.Empty(result.Events);
        Assert.Equal(0, storage.LeaseAcquisitions);
    }

    [Fact]
    public async Task ServesThePrimedPrefixOnAWriteHandleUntilTheFirstAppend()
    {
        var primed = new SessionHandleReadResult(
            SessionSeedEventState.SharedFrozen,
            [TurnStart(0), TurnEnd(1)]);
        var (handle, _) = Write(state: new JsonlStorageHandleState
        {
            InheritedEventCount = SessionLogOffset.Zero,
            Materialized = true,
            Cursor = 2,
            Primed = primed,
        });

        var result = await handle.ReadAsync(1, 1);

        // 写句柄直接用 primed 前缀：它自己就是唯一变更方，磁盘不会比它知道得更多。
        Assert.Equal(SessionSeedEventState.SharedFrozen, result.EventState);
        var single = Assert.Single(result.Events);
        Assert.Equal(1, single.Seq.Value);
    }

    [Fact]
    public async Task RejectsAStoredLogThatShrankBelowAnObservedPrefix()
    {
        var (handle, storage) = Write(state: new JsonlStorageHandleState
        {
            InheritedEventCount = SessionLogOffset.Zero,
            Materialized = true,
            Cursor = 2,
        });
        storage.Log.AddRange([TurnStart(0), TurnEnd(1)]);
        _ = await handle.ReadAsync();

        // 磁盘上那份被换成了更短的日志：宁可报错，也不能安静地返回一个更短的日志——
        // 那会让调用方以为"这个会话被截短了"，而真相是"我们读到的不是同一份"。
        storage.Log.RemoveAt(1);

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => handle.ReadAsync());
        Assert.Contains("shrank below a previously observed prefix", failure.Message);
    }

    [Fact]
    public async Task ReadsOnlyTheRequestedSliceWithJsClamping()
    {
        var (handle, storage) = Write(state: new JsonlStorageHandleState
        {
            InheritedEventCount = SessionLogOffset.Zero,
            Materialized = true,
            Cursor = 3,
        });
        storage.Log.AddRange([TurnStart(0), TurnEnd(1), TurnStart(2, turn: 2)]);

        Assert.Empty((await handle.ReadAsync(offset: 9)).Events);
        Assert.Empty((await handle.ReadAsync(offset: 1, length: 0)).Events);
        // 越过末尾的长度不是错误，只是切到末尾为止。
        Assert.Equal(2, (await handle.ReadAsync(offset: 1, length: 99)).Events.Count);
    }

    [Fact]
    public async Task RefusesTheClosedHandleBeforeValidatingTheArguments()
    {
        var (handle, _) = Write();
        await handle.CloseAsync();

        var failure = await Assert.ThrowsAsync<SessionHandleClosedException>(
            () => handle.ReadAsync(offset: -1));

        // 上游同样把"关闭拒绝"排在参数校验之前：已关闭的句柄无论参数如何都报 closed。
        Assert.Equal("read", failure.Operation);
    }

    [Fact]
    public async Task RejectsReadArgumentsOutsideTheSafeIntegerRange()
    {
        var (handle, _) = Write();

        var offset = await Assert.ThrowsAsync<ArgumentException>(() => handle.ReadAsync(offset: -1));
        var length = await Assert.ThrowsAsync<ArgumentException>(() => handle.ReadAsync(length: -1));

        Assert.Contains("read offset must be a non-negative safe integer", offset.Message);
        Assert.Contains("read length must be a non-negative safe integer", length.Message);
    }

    [Fact]
    public async Task AnEmptyAppendBatchIsANoOpThatDoesNotMaterialize()
    {
        var (handle, storage) = Write();

        await handle.AppendAsync([]);

        Assert.Empty(storage.Batches);
        Assert.Empty(storage.Truncations);
        Assert.Equal(0, storage.LeaseAcquisitions);
        Assert.False(handle.HoldsLease);
    }

    [Fact]
    public async Task AppendsTakeTheLeaseThenPersistAndAdvanceTheCursor()
    {
        var (handle, storage) = Write();

        await handle.AppendAsync([TurnStart(0)]);
        await handle.AppendAsync([TurnEnd(1)]);

        Assert.Equal(1, storage.LeaseAcquisitions); // 只在第一次物化之前取一次
        Assert.Equal([false, true], storage.MaterializedAtWrite);
        Assert.Equal(2, storage.Log.Count);
    }

    [Fact]
    public async Task AppendRejectsASeqThatDoesNotContinueTheStoredCursor()
    {
        var (handle, storage) = Write();

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => handle.AppendAsync([TurnStart(5)]));

        Assert.Contains("append seq mismatch", failure.Message);
        Assert.Empty(storage.Batches);
    }

    [Fact]
    public async Task FlushMaterializesTheHeaderForAnExplicitlyDurableEmptySession()
    {
        var (handle, storage) = Write();

        await handle.FlushAsync();

        Assert.Equal(1, storage.HeaderWrites);
        Assert.Equal(1, storage.LeaseAcquisitions);
        // 再刷一次：已经物化过了，不该重复写头。
        await handle.FlushAsync();
        Assert.Equal(1, storage.HeaderWrites);
    }

    [Fact]
    public async Task FlushOnAReadHandleReportsReadOnly()
    {
        var storage = new HandleStorageFake();
        var read = new JsonlSessionHandle(
            storage,
            new SessionId("s"),
            Header(),
            SessionAccess.Read,
            new JsonlStorageHandleState { InheritedEventCount = SessionLogOffset.Zero });

        _ = await Assert.ThrowsAsync<SessionReadOnlyException>(() => read.FlushAsync());
        _ = await Assert.ThrowsAsync<SessionReadOnlyException>(() => read.AppendAsync([TurnStart(0)]));
    }

    [Fact]
    public async Task RepairsTheTornTailBeforeTheFirstNewBatchAndClearsItOnlyOnce()
    {
        var (handle, storage) = Write(state: new JsonlStorageHandleState
        {
            InheritedEventCount = SessionLogOffset.Zero,
            Materialized = true,
            Cursor = 1,
            TornTruncateTo = 40,
            RecoveredTail = [TurnStart(0)],
        });

        await handle.AppendAsync([TurnEnd(1)]);

        // 顺序即契约：先截掉撕裂字节，再把恢复出来的完整事件写回去，最后才是新批次。
        Assert.Equal([40L], storage.Truncations);
        Assert.Equal(2, storage.Batches.Count);
        Assert.Equal([0L], storage.Batches[0].Select(e => e.Seq.Value));
        Assert.Equal([1L], storage.Batches[1].Select(e => e.Seq.Value));

        // 状态只在落位之后清：下一次追加不再截断、不再重写恢复尾巴。
        await handle.AppendAsync([TurnStart(2, turn: 2)]);
        Assert.Single(storage.Truncations);
        Assert.Equal(3, storage.Batches.Count);
    }

    [Fact]
    public async Task AFailedBatchRetriesTheTornRepairOnTheNextMutation()
    {
        var (handle, storage) = Write(state: new JsonlStorageHandleState
        {
            InheritedEventCount = SessionLogOffset.Zero,
            Materialized = true,
            Cursor = 1,
            TornTruncateTo = 40,
            RecoveredTail = [TurnStart(0)],
        });
        var refused = new IOException("disk refused");
        storage.OnPersistBatch = (_, _, _) => throw refused;

        var failure = await Assert.ThrowsAsync<IOException>(() => handle.AppendAsync([TurnEnd(1)]));
        Assert.Same(refused, failure);
        // 截断那一步落了地，但恢复尾巴与批次都没落：状态不能被清掉。
        Assert.Single(storage.Truncations);
        Assert.Empty(storage.Batches);

        storage.OnPersistBatch = null;
        await handle.AppendAsync([TurnEnd(1)]);
        Assert.Equal(2, storage.Batches.Count);
    }

    [Fact]
    public async Task RoutesLiveEventsOnlyAfterTheBatchingDeadline()
    {
        var (handle, storage) = Write();
        await handle.FlushAsync(); // 先用真 I/O 物化，别把取锁塞进定时窗口

        handle.EnqueueLive(TurnStart(0), _ => { });
        handle.EnqueueLive(TurnEnd(1), _ => { });

        // 窗口差 1ms 时一条都不该落：缓冲是"有界延迟"，不是"立刻写"。
        await Task.Delay(JsonlSessionHandle.LiveWriteBatchMaxDelayMs - 60);
        Assert.Empty(storage.Batches);

        await WaitUntilAsync(() => storage.Log.Count == 2);
        Assert.Equal([0L, 1L], storage.Log.Select(e => e.Seq.Value));
    }

    [Fact]
    public async Task AFailedDrainKeepsTheOrderAndPausesTheAutomaticPath()
    {
        var (handle, storage) = Write();
        await handle.FlushAsync();
        var failures = new List<Exception>();
        var refused = new IOException("first drain refused");
        storage.OnPersistBatch = (_, _, _) => throw refused;

        handle.EnqueueLive(TurnStart(0), failures.Add);
        handle.EnqueueLive(TurnEnd(1), failures.Add);
        await WaitUntilAsync(() => failures.Count == 1);
        Assert.Same(refused, failures[0]);

        // 失败之后到的新事件加入保留队列，自动路径不再武装新的定时器。
        var later = 0;
        handle.EnqueueLive(TurnStart(2, turn: 2), _ => later++);
        await Task.Delay(JsonlSessionHandle.LiveWriteBatchMaxDelayMs * 2);
        Assert.Empty(storage.Batches);
        Assert.Equal(0, later);

        // 后端恢复之后显式排空：四条按 0..2 的顺序落盘，一条不多一条不少。
        storage.OnPersistBatch = null;
        await handle.DrainLiveAsync();
        Assert.Equal([0L, 1L, 2L], storage.Log.Select(e => e.Seq.Value));
    }

    [Fact]
    public async Task ConcurrentDrainsJoinOneDrain()
    {
        var (handle, storage) = Write();
        await handle.FlushAsync();

        handle.EnqueueLive(TurnStart(0), _ => { });
        var first = handle.DrainLiveAsync();
        var second = handle.DrainLiveAsync();

        Assert.Same(first, second);
        await first;
        Assert.Single(storage.Batches);
    }

    [Fact]
    public async Task CloseDrainsTheBufferedEventsBeforeReleasingTheOwnership()
    {
        var (handle, storage) = Write();
        await handle.FlushAsync();
        handle.EnqueueLive(TurnStart(0), _ => { });

        await handle.CloseAsync();

        Assert.Equal([0L], storage.Log.Select(e => e.Seq.Value));
        Assert.Equal(1, storage.LeaseReleases);
        var released = Assert.Single(storage.Released);
        Assert.True(released.Materialized);
    }

    [Fact]
    public async Task CloseIsIdempotent()
    {
        var (handle, storage) = Write();
        await handle.FlushAsync();

        var first = handle.CloseAsync();
        var second = handle.CloseAsync();

        await Task.WhenAll(first, second);
        // 同一个关闭任务：租约只释放一次，记账只丢一次。
        Assert.Equal(1, storage.LeaseReleases);
        Assert.Single(storage.Released);
    }

    [Fact]
    public async Task CloseSurfacesTheDrainFailureAndStillReleasesOwnership()
    {
        var (handle, storage) = Write();
        await handle.FlushAsync();
        var refused = new IOException("storage refused the drain");
        storage.OnPersistBatch = (_, _, _) => throw refused;
        handle.EnqueueLive(TurnStart(0), _ => { });

        var failure = await Assert.ThrowsAsync<IOException>(() => handle.CloseAsync());

        // 抛出的是**同一个实例**（上游 `rejects.toBe(failure)`），而不是包一层。
        Assert.Same(refused, failure);
        // 排空失败也照样释放：跳过去会让这个 id 在本进程里被一把内核早就丢掉的锁卡死。
        Assert.Equal(1, storage.LeaseReleases);
        Assert.Single(storage.Released);
    }

    [Fact]
    public async Task CloseAggregatesADrainFailureAndAReleaseFailure()
    {
        var (handle, storage) = Write();
        await handle.FlushAsync();
        var drain = new IOException("storage refused the drain");
        var release = new InvalidOperationException("lock release refused");
        storage.OnPersistBatch = (_, _, _) => throw drain;
        storage.OnReleaseLease = () => throw release;
        handle.EnqueueLive(TurnStart(0), _ => { });

        var failure = await Assert.ThrowsAsync<AggregateException>(() => handle.CloseAsync());

        Assert.Equal([drain, release], failure.InnerExceptions, ReferenceEqualityComparer.Instance);
        // 两个失败都报出来，所有权仍然被丢掉。
        Assert.Single(storage.Released);
    }

    [Fact]
    public async Task PreAbortedOperationsRejectBeforeTouchingStorage()
    {
        var (handle, storage) = Write();
        using var aborted = new CancellationTokenSource();
        await aborted.CancelAsync();

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => handle.AppendAsync([TurnStart(0)], aborted.Token));
        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => handle.FlushAsync(aborted.Token));
        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => handle.ReadAsync(cancellationToken: aborted.Token));

        Assert.Empty(storage.Batches);
        Assert.Equal(0, storage.LeaseAcquisitions);
        Assert.Equal(0, storage.HeaderWrites);
    }

    [Fact]
    public async Task SerializesConcurrentAppendsOnOneChain()
    {
        var (handle, storage) = Write();
        var gate = new TaskCompletionSource();
        storage.OnPersistBatch = async (_, _, _) => await gate.Task;

        var first = handle.AppendAsync([TurnStart(0)]);
        var second = handle.AppendAsync([TurnEnd(1)]);
        // 第二条必须等第一条落盘：顺序错了磁盘上就会出现 1 在 0 之前。
        Assert.Empty(storage.Batches);

        gate.SetResult();
        await Task.WhenAll(first, second);
        Assert.Equal([0L, 1L], storage.Log.Select(e => e.Seq.Value));
    }

    [Fact]
    public async Task SharesTheLiveEventReferenceInsteadOfCloningItAtEnqueue()
    {
        // C166：上游在入队时 `structuredClone(event)` 一份"持久化自己的副本"，本仓直接把
        // 引用放进缓冲。SessionEvent 是密封 record，唯一可变的面是 `object?` 载荷——
        // 这条用例钉住**本仓的**行为（改载荷之后写出的是改后的值），
        // 为的是将来没人能误以为这里做过深拷贝。
        var (handle, storage) = Write();
        await handle.FlushAsync();
        var payload = new Dictionary<string, object?> { ["count"] = 1 };
        var published = new UnknownSessionEvent("plugin:state", payload) { Seq = new SessionSeq(0), Time = 1 };

        handle.EnqueueLive(published, _ => { });
        payload["count"] = 2;
        await handle.DrainLiveAsync();

        var stored = Assert.IsType<UnknownSessionEvent>(Assert.Single(storage.Log));
        var data = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(stored.Data);
        Assert.Equal(2, data["count"]);
    }

    /// <summary>等一个判据成立（最多几秒），失败时把实际值报出来。</summary>
    /// <param name="predicate">判据。</param>
    /// <returns>成立即完成。</returns>
    private static async Task WaitUntilAsync(Func<bool> predicate)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            if (predicate())
            {
                return;
            }

            await Task.Delay(10);
        }

        Assert.Fail("condition was not reached within 5 seconds");
    }
}
