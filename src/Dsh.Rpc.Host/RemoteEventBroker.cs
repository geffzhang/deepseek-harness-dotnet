namespace Dsh.Rpc.Host;

using System.Runtime.CompilerServices;
using Dsh.Cordis;

/// <summary>转发事件的 Host 帧（上游 <c>ready/emit/waterfall/cancel</c>）。</summary>
public abstract record RemoteEventFrame;

/// <summary>事件流的第一帧。</summary>
public sealed record RemoteEventReadyFrame(string ClientId, string Home) : RemoteEventFrame;

/// <summary>广播一帧；<see cref="ArgsJson"/> 是原样 JSON 数组文本。</summary>
public sealed record RemoteEventEmitFrame(string Event, string ArgsJson) : RemoteEventFrame;

/// <summary>一次需要 Client 回答的 scoped waterfall。</summary>
public sealed record RemoteEventWaterfallFrame(
    string Event,
    string EventId,
    string AgentId,
    string RequestJson) : RemoteEventFrame;

/// <summary>通知 Client 这个 eventId 已结算，撤下本地 listener。</summary>
public sealed record RemoteEventCancelFrame(string EventId) : RemoteEventFrame;

/// <summary>Client 的三态回执。</summary>
public sealed record RemoteEventAnswer(
    string Kind,
    string? ValueJson = null,
    string? Error = null)
{
    /// <summary>让路给 Host 链。</summary>
    public static RemoteEventAnswer Next { get; } = new("next");

    /// <summary>返回一个结果。</summary>
    public static RemoteEventAnswer Result(string? valueJson) => new("result", valueJson);

    /// <summary>listener 抛错。</summary>
    public static RemoteEventAnswer Rejected(string error) => new("rejected", Error: error);
}

/// <summary>源侧投递：广播，或一次等着回执的 waterfall。</summary>
public abstract record RemoteEventDispatch;

/// <summary>广播投递。</summary>
public sealed record RemoteEventBroadcast(string Event, string ArgsJson) : RemoteEventDispatch;

/// <summary>scoped waterfall 投递。</summary>
public sealed record RemoteEventWaterfall(
    string Event,
    string AgentId,
    string RequestJson,
    TaskCompletionSource<RemoteEventAnswer> Completion) : RemoteEventDispatch;

/// <summary>每条事件流自己的有界外发队列（上游 <c>RemoteEventQueue</c>）。</summary>
public sealed class RemoteEventQueue
{
    private readonly Lock _gate = new();
    private readonly Queue<RemoteEventFrame> _frames = new();
    private TaskCompletionSource<bool>? _waiter;
    private bool _closed;

    /// <summary>投递一帧；队列已结束时是 no-op。</summary>
    public void Push(RemoteEventFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        TaskCompletionSource<bool>? waiter;
        lock (_gate)
        {
            if (_closed)
            {
                return;
            }

            _frames.Enqueue(frame);
            waiter = _waiter;
            _waiter = null;
        }

        waiter?.TrySetResult(true);
    }

    /// <summary>关闭队列；幂等。</summary>
    public void End()
    {
        TaskCompletionSource<bool>? waiter;
        lock (_gate)
        {
            _closed = true;
            waiter = _waiter;
            _waiter = null;
        }

        waiter?.TrySetResult(true);
    }

    /// <summary>逐帧消费；取消后不再 yield 仍缓冲的帧。</summary>
    public async IAsyncEnumerable<RemoteEventFrame> Iterate(
        [EnumeratorCancellation] CancellationToken signal = default)
    {
        while (true)
        {
            RemoteEventFrame? frame = null;
            var done = false;
            TaskCompletionSource<bool>? waiter = null;
            lock (_gate)
            {
                if (!signal.IsCancellationRequested && _frames.Count > 0)
                {
                    frame = _frames.Dequeue();
                }
                else if (_closed || signal.IsCancellationRequested)
                {
                    done = true;
                }
                else
                {
                    waiter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    _waiter = waiter;
                }
            }

            if (frame is not null)
            {
                yield return frame;
                continue;
            }

            if (done)
            {
                yield break;
            }

            var registration = signal.Register(
                static state => ((TaskCompletionSource<bool>)state!).TrySetResult(true), waiter!);
            try
            {
                await waiter!.Task.ConfigureAwait(false);
            }
            finally
            {
                registration.Dispose();
                lock (_gate)
                {
                    if (ReferenceEquals(_waiter, waiter))
                    {
                        _waiter = null;
                    }
                }
            }
        }
    }
}

/// <summary>
/// 转发事件代理（上游 <c>registerRemoteEvents</c> + <c>openRemoteEvents</c> + 三态回执）。
/// </summary>
/// <remarks>
/// <b>只有一个源。</b> 上游注册第二个会抛；本仓照办。源的生命周期与全部客户端、
/// 全部 pending 都绑在同一条取消链上，撤销时逐个结算并推 cancel 帧。
/// </remarks>
public sealed class RemoteEventBroker
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Client> _clients = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Pending> _pending = new(StringComparer.Ordinal);
    private CancellationTokenSource? _lifetime;
    private string? _home;
    private Task? _consumer;

    private sealed class Client(string id, bool answers, RemoteEventQueue queue)
    {
        public string Id { get; } = id;

        public bool Answers { get; } = answers;

        public RemoteEventQueue Queue { get; } = queue;
    }

    private sealed class Pending(
        string id,
        RemoteEventWaterfallFrame frame,
        TaskCompletionSource<RemoteEventAnswer> completion)
    {
        public string Id { get; } = id;

        public RemoteEventWaterfallFrame Frame { get; } = frame;

        public TaskCompletionSource<RemoteEventAnswer> Completion { get; } = completion;

        public HashSet<string> Deliveries { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>已注册源的 home；没有源时为 null。</summary>
    public string? Home
    {
        get
        {
            lock (_gate)
            {
                return _home;
            }
        }
    }

    /// <summary>有没有能回答 waterfall 的 owner 客户端。</summary>
    public bool HasLiveClient
    {
        get
        {
            lock (_gate)
            {
                return _clients.Values.Any(c => c.Answers);
            }
        }
    }

    /// <summary>注册唯一事件源。</summary>
    public IDisposable Register(
        string home,
        Func<CancellationToken, IAsyncEnumerable<RemoteEventDispatch>> source)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(home);
        ArgumentNullException.ThrowIfNull(source);

        CancellationTokenSource lifetime;
        lock (_gate)
        {
            if (_home is not null)
            {
                throw new InvalidOperationException(
                    "typert gateway: forwarded Remote event source is already registered");
            }

            lifetime = new CancellationTokenSource();
            _home = home;
            _lifetime = lifetime;
        }

        _consumer = ConsumeAsync(source(lifetime.Token), lifetime.Token);
        return new Registration(this, lifetime);
    }

    /// <summary>开一条事件流；第一帧永远是 ready。</summary>
    public async IAsyncEnumerable<RemoteEventFrame> Open(
        string clientId,
        bool answers,
        [EnumeratorCancellation] CancellationToken signal = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientId);

        string home;
        CancellationTokenSource lifetime;
        var queue = new RemoteEventQueue();
        var client = new Client(clientId, answers, queue);
        lock (_gate)
        {
            if (_home is null || _lifetime is null)
            {
                throw new InvalidOperationException("no forwarded Remote event source is registered");
            }

            home = _home;
            lifetime = _lifetime;
            _clients.Add(clientId, client);

            if (answers)
            {
                foreach (var pending in _pending.Values)
                {
                    queue.Push(pending.Frame);
                    pending.Deliveries.Add(clientId);
                }
            }
        }

        queue.Push(new RemoteEventReadyFrame(clientId, home));
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(signal, lifetime.Token);
            await foreach (var frame in queue.Iterate(linked.Token).ConfigureAwait(false))
            {
                yield return frame;
            }
        }
        finally
        {
            lock (_gate)
            {
                _clients.Remove(clientId);
            }

            queue.End();
        }
    }

    /// <summary>广播一帧给所有当前客户端。</summary>
    public void Broadcast(string eventName, string argsJson)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventName);
        ArgumentNullException.ThrowIfNull(argsJson);

        Client[] clients;
        lock (_gate)
        {
            clients = [.. _clients.Values];
        }

        var frame = new RemoteEventEmitFrame(eventName, argsJson);
        foreach (var client in clients)
        {
            client.Queue.Push(frame);
        }
    }

    /// <summary>发布一次 waterfall；无 owner 在线时保留到 owner 连上后重放。</summary>
    public Task<RemoteEventAnswer> WaterfallAsync(
        string eventName,
        string agentId,
        string requestJson,
        CancellationToken signal = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventName);
        ArgumentException.ThrowIfNullOrWhiteSpace(agentId);
        ArgumentNullException.ThrowIfNull(requestJson);

        string id;
        Pending pending;
        lock (_gate)
        {
            do
            {
                id = Guid.NewGuid().ToString("N");
            }
            while (_pending.ContainsKey(id));

            var frame = new RemoteEventWaterfallFrame(eventName, id, agentId, requestJson);
            var completion = new TaskCompletionSource<RemoteEventAnswer>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            pending = new Pending(id, frame, completion);
            _pending.Add(id, pending);

            foreach (var client in _clients.Values.Where(c => c.Answers))
            {
                pending.Deliveries.Add(client.Id);
                client.Queue.Push(frame);
            }
        }

        _ = signal.Register(() => Cancel(id, "Remote event was cancelled"));
        return pending.Completion.Task;
    }

    /// <summary>结算一次回执。</summary>
    public void Answer(string clientId, string eventId, RemoteEventAnswer answer)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientId);
        ArgumentException.ThrowIfNullOrWhiteSpace(eventId);
        ArgumentNullException.ThrowIfNull(answer);

        lock (_gate)
        {
            if (!_pending.TryGetValue(eventId, out var pending) || !pending.Deliveries.Contains(clientId))
            {
                return; // 迟到、重复、已结算的回执都是 no-op。
            }

            pending.Deliveries.Remove(clientId);
            if (answer.Kind == "result")
            {
                Settle(pending, answer);
                return;
            }

            if (answer.Kind == "rejected")
            {
                Settle(pending, answer);
                return;
            }

            if (answer.Kind == "next" && pending.Deliveries.Count == 0)
            {
                Settle(pending, RemoteEventAnswer.Next);
            }
        }
    }

    /// <summary>取消一个 pending，并通知所有仍持有它的客户端。</summary>
    public void Cancel(string eventId, string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventId);
        ArgumentNullException.ThrowIfNull(reason);

        lock (_gate)
        {
            if (_pending.TryGetValue(eventId, out var pending))
            {
                Settle(pending, RemoteEventAnswer.Rejected(reason));
            }
        }
    }

    /// <summary>撤销源：结算全部 pending 并关闭全部客户端队列。</summary>
    public void Close()
    {
        Client[] clients;
        Pending[] pendings;
        lock (_gate)
        {
            clients = [.. _clients.Values];
            pendings = [.. _pending.Values];
        }

        foreach (var pending in pendings)
        {
            Cancel(pending.Id, "Remote event source was withdrawn");
        }

        foreach (var client in clients)
        {
            client.Queue.End();
        }
    }

    private void Settle(Pending pending, RemoteEventAnswer answer)
    {
        if (!_pending.Remove(pending.Id))
        {
            return;
        }

        foreach (var id in pending.Deliveries)
        {
            if (_clients.TryGetValue(id, out var client))
            {
                client.Queue.Push(new RemoteEventCancelFrame(pending.Id));
            }
        }

        pending.Deliveries.Clear();
        pending.Completion.TrySetResult(answer);
    }

    private async Task ConsumeAsync(
        IAsyncEnumerable<RemoteEventDispatch> source,
        CancellationToken signal)
    {
        try
        {
            await foreach (var dispatch in source.WithCancellation(signal).ConfigureAwait(false))
            {
                switch (dispatch)
                {
                    case RemoteEventBroadcast broadcast:
                        Broadcast(broadcast.Event, broadcast.ArgsJson);
                        break;
                    case RemoteEventWaterfall waterfall:
                        _ = WaterfallAsync(
                            waterfall.Event, waterfall.AgentId, waterfall.RequestJson, signal)
                            .ContinueWith(
                                task => waterfall.Completion.TrySetResult(task.Result),
                                CancellationToken.None,
                                TaskContinuationOptions.ExecuteSynchronously,
                                TaskScheduler.Default);
                        break;
                }
            }
        }
        catch (OperationCanceledException) when (signal.IsCancellationRequested)
        {
        }
        finally
        {
            Close();
        }
    }

    private sealed class Registration(RemoteEventBroker owner, CancellationTokenSource lifetime) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            lock (owner._gate)
            {
                if (ReferenceEquals(owner._lifetime, lifetime))
                {
                    owner._home = null;
                    owner._lifetime = null;
                }
            }

            lifetime.Cancel();
            owner.Close();
        }
    }
}
