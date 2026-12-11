namespace Dsh.Desktop.Host;

using System.Runtime.CompilerServices;
using System.Threading.Channels;

/// <summary>一条带会话内序号的实时时间线事件。</summary>
/// <param name="Sequence">从 1 开始、按发布序递增；用来发现丢事件与重事件。</param>
/// <param name="Event">桌面视图事件。</param>
public sealed record DesktopStreamEvent(long Sequence, DesktopTurnEvent Event);

/// <summary>
/// 单个桌面会话的事件流：保留可重放的历史快照，同时向多个订阅者按序扇出实时事件。
/// </summary>
/// <remarks>
/// <b>每会话一个实例。</b> 流不共享静态状态，因此另一个会话的事件从物理上进不来；
/// 订阅者拿到的序号只在本会话内有意义。
/// <para>
/// <b>历史与实时共用一条队列。</b> 订阅时先把快照排进该订阅者的队列，再接实时发布；
/// 两者都在同一个锁下入队，所以"先订阅再发"不会漏，"先发再订阅"也不会重复。
/// </para>
/// <para>
/// <b>订阅者异常只结束它自己。</b> 抛异常的订阅者收到一次 onError 后被摘掉，
/// 其它订阅者与发布方继续工作；取消令牌结束订阅时收到一次 onCompleted。
/// </para>
/// </remarks>
public sealed class DesktopEventStream
{
    private readonly object _gate = new();
    private readonly List<DesktopStreamEvent> _history = [];
    private readonly List<Subscription> _subscribers = [];
    private long _sequence;
    private bool _completed;
    private Exception? _fault;

    /// <summary>到现在为止的历史快照（带序号）。</summary>
    public IReadOnlyList<DesktopStreamEvent> Snapshot()
    {
        lock (_gate)
        {
            return _history.ToArray();
        }
    }

    /// <summary>订阅事件流。</summary>
    /// <param name="onNext">每条事件的回调。</param>
    /// <param name="onError">订阅者或流异常时的结束回调；至多一次。</param>
    /// <param name="onCompleted">正常结束时的回调；至多一次。</param>
    /// <param name="replayHistory">是否先把当前历史快照投递给这个订阅者。</param>
    /// <param name="cancellationToken">取消后结束订阅并触发 onCompleted。</param>
    /// <returns>退订句柄。</returns>
    public IDisposable Subscribe(
        Action<DesktopStreamEvent> onNext,
        Action<Exception>? onError = null,
        Action? onCompleted = null,
        bool replayHistory = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(onNext);

        var subscription = new Subscription(this, onNext, onError, onCompleted);
        DesktopStreamEvent[] snapshot;
        Exception? fault;
        bool completed;
        lock (_gate)
        {
            _subscribers.Add(subscription);
            snapshot = replayHistory ? _history.ToArray() : [];
            fault = _fault;
            completed = _completed;
        }

        subscription.RegisterCancellation(cancellationToken);
        subscription.Enqueue(snapshot);
        if (fault is not null) subscription.Fail(fault);
        else if (completed) subscription.Finish();
        return subscription;
    }

    /// <summary>异步枚举事件流；退出枚举即退订。</summary>
    /// <param name="replayHistory">是否先投递历史快照。</param>
    /// <param name="cancellationToken">取消枚举。</param>
    public async IAsyncEnumerable<DesktopStreamEvent> StreamAsync(
        bool replayHistory = true,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var channel = Channel.CreateUnbounded<DesktopStreamEvent>();
        using var subscription = Subscribe(
            evt => channel.Writer.TryWrite(evt),
            error => channel.Writer.TryComplete(error),
            () => channel.Writer.TryComplete(),
            replayHistory,
            cancellationToken);

        await foreach (var evt in channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            yield return evt;
        }
    }

    /// <summary>发布一条事件，并把同一条投递给当前所有订阅者。</summary>
    /// <param name="evt">桌面视图事件。</param>
    public void Publish(DesktopTurnEvent evt)
    {
        DesktopStreamEvent envelope;
        Subscription[] listeners;
        lock (_gate)
        {
            if (_completed || _fault is not null) return;
            envelope = new DesktopStreamEvent(++_sequence, evt);
            _history.Add(envelope);
            listeners = [.. _subscribers];
        }

        foreach (var listener in listeners) listener.Enqueue(envelope);
    }

    /// <summary>正常收束流：排空已入队事件后结束所有订阅。</summary>
    public void Complete()
    {
        Subscription[] listeners;
        lock (_gate)
        {
            if (_completed || _fault is not null) return;
            _completed = true;
            listeners = [.. _subscribers];
        }

        foreach (var listener in listeners) listener.Finish();
    }

    /// <summary>异常收束流：排空已入队事件后给所有订阅者一次错误结束。</summary>
    /// <param name="error">结束原因。</param>
    public void Fault(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        Subscription[] listeners;
        lock (_gate)
        {
            if (_completed || _fault is not null) return;
            _fault = error;
            listeners = [.. _subscribers];
        }

        foreach (var listener in listeners) listener.Fail(error);
    }

    private sealed class Subscription(
        DesktopEventStream owner,
        Action<DesktopStreamEvent> onNext,
        Action<Exception>? onError,
        Action? onCompleted) : IDisposable
    {
        private readonly object _gate = new();
        private readonly Queue<DesktopStreamEvent> _queue = new();
        private Action<DesktopStreamEvent>? _next = onNext;
        private Action<Exception>? _error = onError;
        private Action? _completed = onCompleted;
        private CancellationTokenRegistration _registration;
        private Exception? _failure;
        private bool _finishing;
        private bool _pumping;
        private bool _disposed;

        internal void RegisterCancellation(CancellationToken token)
        {
            if (!token.CanBeCanceled) return;
            var registration = token.Register(
                static state => ((Subscription)state!).Finish(),
                this,
                useSynchronizationContext: false);
            var disposeImmediately = false;
            lock (_gate)
            {
                if (_disposed) disposeImmediately = true;
                else _registration = registration;
            }

            if (disposeImmediately) registration.Dispose();
        }

        internal void Enqueue(DesktopStreamEvent envelope)
        {
            lock (_gate)
            {
                if (_disposed || _finishing) return;
                _queue.Enqueue(envelope);
                if (_pumping) return;
                _pumping = true;
            }

            Pump();
        }

        internal void Enqueue(IEnumerable<DesktopStreamEvent> envelopes)
        {
            lock (_gate)
            {
                if (_disposed || _finishing) return;
                foreach (var envelope in envelopes) _queue.Enqueue(envelope);
                if (_pumping) return;
                _pumping = true;
            }

            Pump();
        }

        internal void Fail(Exception error)
        {
            lock (_gate)
            {
                if (_disposed || _finishing) return;
                _failure = error;
                _finishing = true;
                if (_pumping) return;
                _pumping = true;
            }

            Pump();
        }

        internal void Finish()
        {
            lock (_gate)
            {
                if (_disposed || _finishing) return;
                _finishing = true;
                if (_pumping) return;
                _pumping = true;
            }

            Pump();
        }

        public void Dispose()
        {
            Action<Exception>? error;
            Action? completed;
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                _queue.Clear();
                _failure = null;
                error = _error;
                completed = _completed;
                _next = null;
                _error = null;
                _completed = null;
            }

            _registration.Dispose();
            lock (owner._gate)
            {
                _ = owner._subscribers.Remove(this);
            }

            // 显式 Dispose 是调用方自己收口，不触发 onCompleted；取消走 Finish。
            _ = error;
            _ = completed;
        }

        private void Pump()
        {
            while (true)
            {
                DesktopStreamEvent? envelope = null;
                Exception? failure = null;
                Action<Exception>? onError = null;
                Action? onCompleted = null;
                lock (_gate)
                {
                    if (_disposed)
                    {
                        _pumping = false;
                        return;
                    }

                    if (_queue.Count > 0)
                    {
                        envelope = _queue.Dequeue();
                    }
                    else if (_failure is not null)
                    {
                        failure = _failure;
                        onError = _error;
                        _failure = null;
                    }
                    else if (_finishing)
                    {
                        onCompleted = _completed;
                    }
                    else
                    {
                        _pumping = false;
                        return;
                    }
                }

                if (envelope is not null)
                {
                    try
                    {
                        _next?.Invoke(envelope);
                        continue;
                    }
                    catch (Exception error)
                    {
                        Terminate(error, null);
                        return;
                    }
                }

                Terminate(failure, onCompleted);
                return;
            }
        }

        private void Terminate(Exception? failure, Action? onCompleted)
        {
            Action<Exception>? error;
            Action? completed;
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                _queue.Clear();
                error = failure is null ? null : _error;
                completed = failure is null ? (onCompleted ?? _completed) : null;
                _next = null;
                _error = null;
                _completed = null;
            }

            _registration.Dispose();
            lock (owner._gate)
            {
                _ = owner._subscribers.Remove(this);
            }

            if (failure is not null) error?.Invoke(failure);
            else completed?.Invoke();
        }
    }
}
