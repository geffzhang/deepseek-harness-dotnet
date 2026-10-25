namespace Dsh.Session.Persistence.Jsonl;

/// <summary>JSONL 会话句柄：一条串行链上的变更、按需求重扫的读、以及有界的活写缓冲。</summary>
/// <remarks>
/// <para>
/// <b>变更靠一条链串起来，不靠锁。</b> 每次追加/刷新都接到句柄自己那条 <c>Task</c> 后面，
/// 一次只跑一件；链本身**永不失败**（每个操作的拒绝在先被它的调用方看到之后从这里吞掉），
/// 所以一次失败的追加不会把后面的追加一起堵死。
/// </para>
/// <para>
/// <b>读是重扫，但永不倒退。</b> 每次读都重新读一遍磁盘产物（它可能已经被别的进程写长了），
/// 唯一的约束是 <see cref="ObservedLength"/> 单调：一旦读到过 N 条，之后读到少于 N 条就是
/// 日志被换掉/截断，必须**报错**而不是安静地返回一个更短的日志。
/// </para>
/// <para>
/// <b>活写事件攒在一个有界窗口里。</b> 路由过来的 <c>session/event</c> 先进缓冲，
/// 静默 200ms 后由一个后台排空写出去；排空失败时事件**按原顺序留在缓冲里**并把自动路径
/// 暂停，等下一次显式 flush 重试——这样失败不会被追加的新事件冲掉。
/// </para>
/// <para>
/// <b>与上游的一处平台差异：这里有一把门闩。</b> 上游跑在 JS 的单线程事件循环上，
/// <c>buffered</c>/<c>batchTimer</c>/<c>draining</c> 的读改天然不并发；本仓的
/// <see cref="DrainLiveAsync"/> 会被定时器线程、<c>close</c>、以及服务级 flush 同时调用，
/// 所以这三样东西的读写都压在 <c>_gate</c> 上。语义（谁先到谁排空、并发调用者加入同一次排空）
/// 不变，变的是"靠什么保证"。
/// </para>
/// </remarks>
public sealed class JsonlSessionHandle : ISessionHandle
{
    /// <summary>路由来的活写事件开始落盘之前，最长要等多久。</summary>
    public const int LiveWriteBatchMaxDelayMs = 200;

    private readonly IJsonlHandleStorage _storage;
    private readonly JsonlStorageHandleState _state;
    private readonly Lock _gate = new();

    private IJsonlWriteLease? _lease;
    private Task _chain = Task.CompletedTask;
    private Task? _closing;
    private long _observedLength;

    /// <summary>等着攒批窗口到期的活写事件（持久化自己拥有的副本）。</summary>
    private readonly List<SessionEvent> _buffered = [];

    private CancellationTokenSource? _batchTimer;
    private bool _drainPaused;
    private Task? _draining;

    /// <summary>建一个句柄。</summary>
    /// <param name="storage">它所属服务的存储原语。</param>
    /// <param name="id">会话。</param>
    /// <param name="header">不可变头。</param>
    /// <param name="access">读写还是只读。</param>
    /// <param name="state">这个句柄的可变日志状态。</param>
    /// <param name="lease">跨进程写锁；创建出来的句柄在第一次物化时才取。</param>
    public JsonlSessionHandle(
        IJsonlHandleStorage storage,
        SessionId id,
        SessionHeader header,
        SessionAccess access,
        JsonlStorageHandleState state,
        IJsonlWriteLease? lease = null)
    {
        _storage = storage;
        Id = id;
        Header = header;
        Access = access;
        _state = state;
        _lease = lease;
    }

    /// <inheritdoc />
    public SessionId Id { get; }

    /// <inheritdoc />
    public SessionHeader Header { get; }

    /// <inheritdoc />
    public SessionAccess Access { get; }

    /// <inheritdoc />
    public SessionLogOffset InheritedEventCount => _state.InheritedEventCount;

    /// <summary>这个句柄已经读到过的最大事件条数（只增不减）。</summary>
    internal long ObservedLength => _observedLength;

    /// <summary>本进程是否已经取得这个会话的写锁。</summary>
    public bool HoldsLease => _lease is not null;

    /// <summary>这个句柄是否已经（或正在）关闭。</summary>
    public bool IsClosed
    {
        get
        {
            lock (_gate)
            {
                return _closing is not null;
            }
        }
    }

    /// <inheritdoc />
    public async Task<SessionHandleReadResult> ReadAsync(
        long offset = 0,
        long? length = null,
        CancellationToken cancellationToken = default)
    {
        // 关闭拒绝先于参数校验：已关闭的句柄无论参数如何都报 closed。
        AssertOpen("read");
        if (offset < 0 || offset > SessionPositions.MaxSafeInteger)
        {
            throw new ArgumentException(
                $"read offset must be a non-negative safe integer, got {offset}",
                nameof(offset));
        }

        var take = length ?? SessionPositions.MaxSafeInteger;
        if (take < 0 || take > SessionPositions.MaxSafeInteger)
        {
            throw new ArgumentException(
                $"read length must be a non-negative safe integer, got {take}",
                nameof(length));
        }

        cancellationToken.ThrowIfCancellationRequested();

        var primed = _state.Primed;
        if (primed is not null)
        {
            if (Access == SessionAccess.Write)
            {
                return ReadPrimed(primed, offset, take);
            }

            var currentPath = await _storage.ResolveCurrentLogAsync(Id, cancellationToken).ConfigureAwait(false);
            if (currentPath is null)
            {
                return ReadPrimed(primed, offset, take);
            }

            _state.Primed = null;
            return await ReadCurrentAsync(currentPath, offset, take, cancellationToken).ConfigureAwait(false);
        }

        if (Access == SessionAccess.Write && !_state.Materialized)
        {
            return new SessionHandleReadResult(SessionSeedEventState.Detached, []);
        }

        var path = await _storage.ResolveCurrentLogAsync(Id, cancellationToken).ConfigureAwait(false);
        if (path is not null)
        {
            return await ReadCurrentAsync(path, offset, take, cancellationToken).ConfigureAwait(false);
        }

        if (_storage.HasPendingSession(Id))
        {
            return new SessionHandleReadResult(SessionSeedEventState.Detached, []);
        }

        throw new SessionPersistenceNotFoundException(Id);
    }

    /// <inheritdoc />
    public async Task AppendAsync(IReadOnlyList<SessionEvent> events, CancellationToken cancellationToken = default)
    {
        AssertOpen("append");
        // 校验与快照在**入链之前**做：这样被校验的值就是被落盘的值。
        var batch = StorageContract.MaterializeAppendBatch(events);
        await RunAsync(
            "append",
            async () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                await PersistContiguousAsync(batch).ConfigureAwait(false);
            }).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task FlushAsync(CancellationToken cancellationToken = default) =>
        RunAsync(
            "flush",
            async () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (Access != SessionAccess.Write)
                {
                    throw new SessionReadOnlyException(Id, "flush");
                }

                if (_state.Materialized)
                {
                    return; // 追加落定即已持久
                }

                await EnsureLeaseAsync().ConfigureAwait(false);
                await _storage.PersistHeaderAsync(Header, _state.InheritedEventCount).ConfigureAwait(false);
                _state.Materialized = true;
            });

    /// <inheritdoc />
    public Task CloseAsync()
    {
        lock (_gate)
        {
            return _closing ??= CloseCoreAsync();
        }
    }

    /// <summary><c>await using</c> 的支撑：委托给 <see cref="CloseAsync"/>。</summary>
    /// <returns>释放完成。</returns>
    public ValueTask DisposeAsync() => new(CloseAsync());

    /// <summary>缓冲一条被发布的活会话事件，并在空闲时武装那个有界的攒批窗口。</summary>
    /// <param name="event">活事件。</param>
    /// <param name="reportBackgroundFailure">观察"到期触发的排空失败"（事件仍留在缓冲里，下次排空会大声重试）。</param>
    public void EnqueueLive(SessionEvent @event, Action<Exception> reportBackgroundFailure)
    {
        ArgumentNullException.ThrowIfNull(@event);
        ArgumentNullException.ThrowIfNull(reportBackgroundFailure);

        lock (_gate)
        {
            _buffered.Add(@event);
            if (_batchTimer is not null || _drainPaused)
            {
                return;
            }
        }

        ArmBatchTimer(reportBackgroundFailure);
    }

    /// <summary>把路由来的活写缓冲耐久地排空（走同一条变更链）。</summary>
    /// <returns>排空完成；失败时事件按原顺序留着。</returns>
    /// <remarks>
    /// <b>并发的调用者加入同一次排空。</b> 这条不是优化：<c>close</c> 与服务级 flush
    /// 可能同时来，两次排空都去 <c>splice</c> 缓冲的话，第二次会把第一次已经取走的批次
    /// 当成"新到的"再写一遍。
    /// </remarks>
    public Task DrainLiveAsync()
    {
        lock (_gate)
        {
            if (_draining is not null)
            {
                return _draining;
            }

            var drain = DrainBufferedAsync();
            if (drain.IsCompleted)
            {
                // 空缓冲：没有可加入的东西，也不该在字段里留一个已完成的占位。
                return drain;
            }

            _draining = drain;
            return drain;
        }
    }

    private void ArmBatchTimer(Action<Exception> reportBackgroundFailure)
    {
        var cts = new CancellationTokenSource();
        lock (_gate)
        {
            if (_batchTimer is not null)
            {
                cts.Dispose();
                return;
            }

            _batchTimer = cts;
        }

        _ = RunDeadlineAsync(cts, reportBackgroundFailure);
    }

    private async Task RunDeadlineAsync(CancellationTokenSource cts, Action<Exception> reportBackgroundFailure)
    {
        try
        {
            await Task.Delay(LiveWriteBatchMaxDelayMs, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 被一次显式排空提前取消：那条路自己会把定时器清掉。
            return;
        }

        lock (_gate)
        {
            if (!ReferenceEquals(_batchTimer, cts))
            {
                return;
            }

            _batchTimer = null;
        }

        try
        {
            await DrainLiveAsync().ConfigureAwait(false);
        }
        catch (Exception error)
        {
            // 上游是 `.catch(report)`：上报本身若炸掉，也不该让这个后台任务变成未观察异常。
            try
            {
                reportBackgroundFailure(error);
            }
            catch (Exception)
            {
                // 上报通道坏了没有更好的去处。
            }
        }
        finally
        {
            cts.Dispose();
        }
    }

    private async Task DrainBufferedAsync()
    {
        CancellationTokenSource? timer;
        lock (_gate)
        {
            timer = _batchTimer;
            _batchTimer = null;
            _drainPaused = false;
        }

        timer?.Cancel();
        timer?.Dispose();

        try
        {
            while (true)
            {
                lock (_gate)
                {
                    if (_buffered.Count == 0)
                    {
                        return;
                    }
                }

                await EnqueueChainAsync(async () =>
                {
                    // 只有这一次单飞排空会 splice 缓冲，所以 while 判据看到的那批
                    // 在链上这一转轮到时还在。
                    List<SessionEvent> batch;
                    lock (_gate)
                    {
                        batch = [.. _buffered];
                        _buffered.Clear();
                    }

                    try
                    {
                        await PersistContiguousAsync(StorageContract.MaterializeAppendBatch(batch)).ConfigureAwait(false);
                    }
                    catch
                    {
                        lock (_gate)
                        {
                            _buffered.InsertRange(0, batch);
                            _drainPaused = true;
                        }

                        throw;
                    }
                }).ConfigureAwait(false);
            }
        }
        finally
        {
            // 无论成功失败，占位都要清：否则后续排空会永远加入一个已经结束的任务。
            lock (_gate)
            {
                _draining = null;
            }
        }
    }

    private async Task CloseCoreAsync()
    {
        Exception? drainFailure = null;
        // 别的纤程上的生产者可能在 close 等待在途变更时还在发布（根销毁是并发的），
        // 所以反复排空直到一整轮之后缓冲为空。链本身永不失败，所以这里等它是安全的。
        while (true)
        {
            try
            {
                await DrainLiveAsync().ConfigureAwait(false);
            }
            catch (Exception error)
            {
                drainFailure = error;
                break;
            }

            await _chain.ConfigureAwait(false);
            lock (_gate)
            {
                if (_buffered.Count == 0)
                {
                    break;
                }
            }
        }

        // 排空失败之后链上可能还有在途变更。
        await _chain.ConfigureAwait(false);

        var failures = new List<Exception>(2);
        if (drainFailure is not null)
        {
            failures.Add(drainFailure);
        }

        // 无论内核锁那一步怎么样，都要把进程内的所有权释放掉：跳过 releaseHandle
        // 会让这个 id 在这个进程里被一把内核可能早就丢掉的锁卡死。
        try
        {
            if (_lease is not null)
            {
                await _lease.ReleaseAsync().ConfigureAwait(false);
            }
        }
        catch (Exception releaseFailure)
        {
            failures.Add(releaseFailure);
        }

        _storage.ReleaseHandle(this, _state.Materialized);

        if (failures.Count > 1)
        {
            throw new AggregateException(
                $"session \"{Id}\": close failed to drain and to release its write lock",
                failures);
        }

        if (failures.Count == 1)
        {
            // 刻意抛出**同一个实例**：上游 `rejects.toBe(failure)` 比的是身份，
            // 而这里吞掉再包一层会让调用方拿不到它自己注入的那个失败。
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failures[0]).Throw();
        }
    }

    /// <summary>共享的落盘追加体：连续性、所有权、撕裂修复、存储写入、状态推进。</summary>
    /// <param name="batch">连续的批次。</param>
    /// <returns>落盘完成。</returns>
    private async Task PersistContiguousAsync(IReadOnlyList<SessionEvent> batch)
    {
        if (Access != SessionAccess.Write)
        {
            throw new SessionReadOnlyException(Id, "append");
        }

        if (batch.Count == 0)
        {
            return;
        }

        await EnsureLeaseAsync().ConfigureAwait(false);
        StorageContract.AssertContiguous(Id, batch, _state.Cursor);
        // 先把待处理的撕裂修复做完，每一步的状态只在真正落位之后才清掉，
        // 这样失败的步骤会在下一次变更时重试：先截掉撕裂的字节，
        // 再耐久地重写从里面恢复出来的完整事件（它们已经算进 primed 的游标）。
        if (_state.TornTruncateTo is { } truncateTo)
        {
            await _storage.TruncateTornTailAsync(Header, truncateTo).ConfigureAwait(false);
            _state.TornTruncateTo = null;
        }

        if (_state.RecoveredTail is { } recovered)
        {
            if (recovered.Count > 0)
            {
                await _storage
                    .PersistBatchAsync(Header, recovered, _state.Materialized, _state.InheritedEventCount)
                    .ConfigureAwait(false);
            }

            _state.RecoveredTail = null;
        }

        await _storage
            .PersistBatchAsync(Header, batch, _state.Materialized, _state.InheritedEventCount)
            .ConfigureAwait(false);
        _state.Materialized = true;
        _state.Cursor += batch.Count;
        _state.Primed = null;
        _observedLength = _state.Cursor;
    }

    /// <summary>在这份会话第一次耐久写入之前握住跨进程写锁。</summary>
    /// <returns>锁已持有。</returns>
    /// <remarks>
    /// 打开成写的句柄在构造时就持有它；创建出来的句柄在这里取——**紧挨着第一批日志字节
    /// 发布之前**——并且一直持有到 close，哪怕物化随后失败，
    /// 这样"正在物化"的会话在重试之间仍然是独占的。
    /// </remarks>
    private async Task EnsureLeaseAsync()
    {
        _lease ??= await _storage.AcquireWriteLeaseAsync(Header).ConfigureAwait(false);
    }

    /// <summary>把一个操作接到链上，但**不做**关闭拒绝（close 自己的排空要用）。</summary>
    /// <param name="operation">要串行执行的操作。</param>
    /// <returns>操作自身的完成。</returns>
    private Task EnqueueChainAsync(Func<Task> operation)
    {
        lock (_gate)
        {
            var next = RunAfterAsync(_chain, operation);
            _chain = SwallowAsync(next);
            return next;
        }
    }

    /// <summary>把一个公开的变更操作串行到这条链上。</summary>
    /// <param name="operation">操作名（进拒绝文案）。</param>
    /// <param name="body">操作体。</param>
    /// <returns>操作自身的完成。</returns>
    private async Task RunAsync(string operation, Func<Task> body)
    {
        AssertOpen(operation);
        await EnqueueChainAsync(async () =>
        {
            AssertOpen(operation);
            await body().ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    private void AssertOpen(string operation)
    {
        if (Volatile.Read(ref _closing) is not null)
        {
            throw new SessionHandleClosedException(Id, operation);
        }
    }

    private static async Task RunAfterAsync(Task previous, Func<Task> operation)
    {
        await previous.ConfigureAwait(false); // 链永不失败
        await operation().ConfigureAwait(false);
    }

    private static async Task SwallowAsync(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch
        {
            // 每个操作的拒绝都由它的调用方观察；链只负责继续往下走。
        }
    }

    /// <summary>从这份句柄保留的历史前缀里读一段。</summary>
    /// <param name="source">准备好的历史前缀。</param>
    /// <param name="offset">起始。</param>
    /// <param name="length">最多多少条。</param>
    /// <returns>切片。</returns>
    private SessionHandleReadResult ReadPrimed(SessionHandleReadResult source, long offset, long length)
    {
        _observedLength = Math.Max(_observedLength, source.Events.Count);
        return new SessionHandleReadResult(source.EventState, Slice(source.Events, offset, length));
    }

    /// <summary>读当前物理世代，并执行这个句柄的单调视图。</summary>
    /// <param name="path">物理路径。</param>
    /// <param name="offset">起始。</param>
    /// <param name="length">最多多少条。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>切片。</returns>
    private async Task<SessionHandleReadResult> ReadCurrentAsync(
        string path,
        long offset,
        long length,
        CancellationToken cancellationToken)
    {
        var source = await _storage.ReadStoredLogAsync(path, Id, cancellationToken).ConfigureAwait(false);
        if (source.Events.Count < _observedLength)
        {
            throw new InvalidOperationException(
                $"session \"{Id}\": stored log shrank below a previously observed prefix " +
                $"({source.Events.Count} < {_observedLength})");
        }

        _observedLength = source.Events.Count;
        return new SessionHandleReadResult(source.EventState, Slice(source.Events, offset, length));
    }

    /// <summary>按 JS 的 <c>slice(offset, offset + length)</c> 口径切一段。</summary>
    /// <param name="events">源列表。</param>
    /// <param name="offset">起始。</param>
    /// <param name="length">最多多少条。</param>
    /// <returns>新列表。</returns>
    private static IReadOnlyList<SessionEvent> Slice(IReadOnlyList<SessionEvent> events, long offset, long length)
    {
        if (offset >= events.Count || length == 0)
        {
            return [];
        }

        var take = (int)Math.Min(events.Count - offset, length);
        var slice = new SessionEvent[take];
        for (var index = 0; index < take; index++)
        {
            slice[index] = events[(int)offset + index];
        }

        return slice;
    }
}
