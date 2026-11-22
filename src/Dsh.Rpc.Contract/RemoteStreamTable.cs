namespace Dsh.Rpc;

/// <summary>
/// 一条逻辑流的**关联与生命周期**（上游 <c>RemoteStreamMuxConnection.streams</c> 表的语义）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这不是"请求-响应配对"，是"多流共存于一条连接"。</b>
/// Capastrum 的 <c>JsonRpcPeer</c> 解决的是前者（一条连接上跑多个单次请求）；
/// 上游要的是后者（一条连接上跑多条生命周期不同的流）。两者的共同内核是
/// "一张表 + 每个条目一个完成信号 + 一条读循环分发"，但表的语义不同：
/// <b>这里的键是 <c>streamId</c>，值是**一条正在产出的流**，而不是一个待完成的响应。</b>
/// </para>
/// <para>
/// <b>⚠️ 五条纪律（都来自上游注释，逐条落地）：</b>
/// </para>
/// <list type="number">
/// <item><b>已完成流的迟到帧要丢弃，不是报错</b>（上游 <c>receive()</c> 的注释：
/// 网络在途的帧撤不回，"流刚结束、item 刚好到"是常态）。</item>
/// <item><b>重复 <c>open</c> 是唯一的协议违规</b>，要关连接（<c>1008</c>）。</item>
/// <item><b>接受要在写入之前</b>——上游"创建 inbox 在 opener 解析之前"是同一诉求：
/// Client 在 <c>open</c> 之后立刻发的 item 必须有个地方等，不能丢。</item>
/// <item><b>失败要让所有等待者立刻知道</b>，否则每条流都永远等下去。</item>
/// <item><b>关闭时遍历拍快照</b>——边遍历边删会让某些流逃过清理。</item>
/// </list>
/// </remarks>
public sealed class RemoteStreamTable : IAsyncDisposable
{
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();
    private bool _closed;

    /// <summary>当前存活流的数量（判据用）。</summary>
    public int Count
    {
        get
        {
            lock (_gate) return _entries.Count;
        }
    }

    /// <summary>
    /// 登记一条新流。
    /// </summary>
    /// <param name="streamId">Client 生成的流身份。</param>
    /// <returns>这条流的把手（下行写入 + 上行读取 + 完成信号）。</returns>
    /// <exception cref="DuplicateStreamException">该 id 已经在表里（协议违规）。</exception>
    /// <exception cref="InvalidOperationException">表已关闭。</exception>
    /// <remarks>
    /// <b>⚠️ 这个方法必须**先**登记、后让调用方做任何异步工作。</b>
    /// 上游把 <c>inbox</c> 的创建放在 <c>openStream</c> 的第一步、opener 解析之前，
    /// 就是为了让"open 之后立刻到的 item"有个落点。若先 await 再登记，
    /// 那个窗口里的 item 会被当成"未知流"丢掉。
    /// </remarks>
    public RemoteStreamHandle Open(string streamId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(streamId);

        Entry entry;
        lock (_gate)
        {
            if (_closed) throw new InvalidOperationException("the remote stream table is closed");
            if (_entries.ContainsKey(streamId))
            {
                throw new DuplicateStreamException(streamId);
            }

            entry = new Entry(streamId);
            _entries[streamId] = entry;
        }

        return new RemoteStreamHandle(entry, this);
    }

    /// <summary>
    /// 投递一帧上行值。
    /// </summary>
    /// <param name="streamId">目标流。</param>
    /// <param name="valueJson">值的原样 JSON 文本。</param>
    /// <returns>这条流是否仍然存在（<see langword="false"/> 表示已被丢弃）。</returns>
    /// <remarks>
    /// <b>⚠️ 返回 <see langword="false"/> 是**正常路径**，不是错误。</b>
    /// 流结束后 Client 的在途帧还会到一会儿，那些帧按上游的规定**静默丢弃**。
    /// 只有重复 <c>open</c> 才升级成协议违规。
    /// </remarks>
    public bool DeliverUplink(string streamId, string valueJson)
    {
        ArgumentNullException.ThrowIfNull(streamId);
        ArgumentNullException.ThrowIfNull(valueJson);

        Entry? entry;
        lock (_gate)
        {
            _entries.TryGetValue(streamId, out entry);
        }

        return entry?.Push(valueJson) ?? false;
    }

    /// <summary>上行半关闭；流不在表里时静默丢弃。</summary>
    /// <param name="streamId">目标流。</param>
    /// <returns>这条流是否仍然存在。</returns>
    public bool EndUplink(string streamId)
    {
        ArgumentNullException.ThrowIfNull(streamId);

        Entry? entry;
        lock (_gate)
        {
            _entries.TryGetValue(streamId, out entry);
        }

        return entry?.EndUplink() ?? false;
    }

    /// <summary>取消一条流；流不在表里时静默丢弃。</summary>
    /// <param name="streamId">目标流。</param>
    /// <returns>这条流是否仍然存在（被取消到了）。</returns>
    public bool Cancel(string streamId)
    {
        ArgumentNullException.ThrowIfNull(streamId);

        Entry? entry;
        lock (_gate)
        {
            _entries.TryGetValue(streamId, out entry);
        }

        if (entry is null) return false;
        entry.Fail(new RemoteStreamCancelledException(streamId));
        return true;
    }

    /// <summary>一条流完成之后把它移出表（上游 <c>streams.delete</c>）。</summary>
    /// <param name="streamId">已完成的流。</param>
    internal void Retire(string streamId)
    {
        lock (_gate)
        {
            _entries.Remove(streamId);
        }
    }

    /// <summary>
    /// 关闭整张表：所有存活流立刻失败。
    /// </summary>
    /// <returns>关闭完成；所有流的完成信号都已落地。</returns>
    /// <remarks>
    /// <b>⚠️ 遍历拍快照、再逐条失败。</b> 上游 <c>run()</c> 的收尾先
    /// <c>[...this.streams.values()]</c> 再逐条 <c>stop</c>——边遍历边删会让某些流逃过清理。
    /// </remarks>
    public async ValueTask DisposeAsync()
    {
        Entry[] snapshot;
        lock (_gate)
        {
            if (_closed) return;
            _closed = true;
            snapshot = [.. _entries.Values];
            _entries.Clear();
        }

        foreach (var entry in snapshot)
        {
            entry.Fail(new ObjectDisposedException(nameof(RemoteStreamTable), "the remote connection closed"));
        }

        // 等每条流的收尾真的跑完，而不是只把信号置位。
        foreach (var entry in snapshot)
        {
            await entry.Completion.ConfigureAwait(false);
        }
    }

    /// <summary>一条存活流的内部状态。</summary>
    internal sealed class Entry(string streamId)
    {
        private readonly Queue<string> _uplink = new();
        private readonly TaskCompletionSource _completion =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private TaskCompletionSource<string>? _pendingRead;
        private Exception? _failure;
        private bool _uplinkEnded;
        private bool _retired;

        public string StreamId { get; } = streamId;

        /// <summary>这条流的完成信号（正常结束或失败都会落地）。</summary>
        public Task Completion => _completion.Task;

        /// <summary>推一帧上行值；返回流是否仍然存活。</summary>
        public bool Push(string valueJson)
        {
            lock (this)
            {
                if (_failure is not null || _uplinkEnded || _retired) return false;

                var waiter = _pendingRead;
                if (waiter is not null)
                {
                    _pendingRead = null;
                    // ⚠️ `RunContinuationsAsynchronously` 在 TCS 上设过了；直接 TrySetResult
                    //    会把等待者的续体丢到线程池，不会卡住投递方。
                    waiter.TrySetResult(valueJson);
                    return true;
                }

                // 没有等待者时排进队列——这正是"open 之后立刻到的 item"的落点。
                _uplink.Enqueue(valueJson);
                return true;
            }
        }

        /// <summary>上行半关闭；返回流是否仍然存活。</summary>
        public bool EndUplink()
        {
            lock (this)
            {
                if (_failure is not null || _uplinkEnded || _retired) return false;
                _uplinkEnded = true;
                _pendingRead?.TrySetException(new RemoteStreamUplinkEndedException(StreamId));
                _pendingRead = null;
                return true;
            }
        }

        /// <summary>读一帧上行值；队列空时等下一帧。</summary>
        public Task<string> ReadUplinkAsync(CancellationToken signal)
        {
            lock (this)
            {
                if (_failure is not null) return Task.FromException<string>(_failure);
                if (_uplink.Count > 0) return Task.FromResult(_uplink.Dequeue());
                if (_uplinkEnded) return Task.FromException<string>(new RemoteStreamUplinkEndedException(StreamId));

                var waiter = new TaskCompletionSource<string>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                _pendingRead = waiter;
                if (signal.CanBeCanceled)
                {
                    signal.Register(() => waiter.TrySetCanceled(signal));
                }

                return waiter.Task;
            }
        }

        /// <summary>让这条流失败；重复调用无副作用。</summary>
        public void Fail(Exception failure)
        {
            lock (this)
            {
                if (_failure is not null || _retired) return;
                _failure = failure;
                _pendingRead?.TrySetException(failure);
                _pendingRead = null;
                _completion.TrySetResult();
            }
        }

        /// <summary>标记这条流正常结束（由把手在消费方收尾时调用）。</summary>
        public void Complete()
        {
            lock (this)
            {
                if (_retired) return;
                _retired = true;
                _pendingRead?.TrySetException(new RemoteStreamUplinkEndedException(StreamId));
                _pendingRead = null;
                _completion.TrySetResult();
            }
        }
    }

    /// <summary>一条流的把手：消费方用它读上行、报告完成。</summary>
    public sealed class RemoteStreamHandle
    {
        private readonly Entry _entry;
        private readonly RemoteStreamTable _owner;

        /// <summary>由表创建；外部不该自己造把手。</summary>
        internal RemoteStreamHandle(Entry entry, RemoteStreamTable owner)
        {
            _entry = entry;
            _owner = owner;
        }

        /// <summary>这条流的身份。</summary>
        public string StreamId => _entry.StreamId;

        /// <summary>这条流的完成信号。</summary>
        public Task Completion => _entry.Completion;

        /// <summary>读一帧上行值。</summary>
        /// <param name="signal">取消。</param>
        /// <returns>值的原样 JSON 文本。</returns>
        public Task<string> ReadUplinkAsync(CancellationToken signal = default) =>
            _entry.ReadUplinkAsync(signal);

        /// <summary>报告这条流已结束（正常或失败），并从表里移除。</summary>
        public void Retire()
        {
            _owner.Retire(_entry.StreamId);
            _entry.Complete();
        }
    }
}

/// <summary>同一个 <c>streamId</c> 被开了两次（协议违规，上游会关连接）。</summary>
public sealed class DuplicateStreamException(string streamId)
    : Exception($"duplicate Remote stream id '{streamId}'")
{
    /// <summary>重复的流身份。</summary>
    public string StreamId { get; } = streamId;
}

/// <summary>一条流被取消（上游 <c>new Error('Remote stream cancelled')</c>）。</summary>
public sealed class RemoteStreamCancelledException(string streamId)
    : Exception($"Remote stream '{streamId}' was cancelled")
{
    /// <summary>被取消的流身份。</summary>
    public string StreamId { get; } = streamId;
}

/// <summary>上行已半关闭，再读就是错（对应上游 <c>UPLINK_DONE</c> 之后的读）。</summary>
public sealed class RemoteStreamUplinkEndedException(string streamId)
    : Exception($"Remote stream '{streamId}' has no more uplink items")
{
    /// <summary>已半关闭的流身份。</summary>
    public string StreamId { get; } = streamId;
}
