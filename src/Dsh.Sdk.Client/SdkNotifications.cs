namespace Dsh.Sdk.Client;


using System.Text.Json.Nodes;

/// <summary>从 wire 收到的一条服务端通知（method + 原样 params）。</summary>
public sealed record SdkHarnessNotification(string Method, JsonObject Parameters);

/// <summary>决定某条通知是否进入某个订阅的谓词。</summary>
public delegate bool SdkNotificationFilter(SdkHarnessNotification notification);

/// <summary>
/// 客户端通知流的一条订阅：<see cref="NextAsync"/> 等待下一条匹配通知，
/// <see cref="TryNext"/> 只取已到达的一条，<see cref="Close"/> 退订并丢弃队列。
/// </summary>
/// <remarks>
/// 上游 `NotificationSubscriptionImpl` 的等价物。运行时死亡走 <c>Fail</c>：先让等待者失败，
/// 但已经送达的队列仍可经 <see cref="NextAsync"/>/<see cref="TryNext"/> 排空；显式
/// <see cref="Close"/> 才会丢队列。抛异常的过滤器只弄死自己这一条订阅，不扰兄弟订阅与读循环。
/// </remarks>
public sealed class SdkNotificationSubscription
{
    private sealed class Waiter
    {
        private readonly TaskCompletionSource<SdkHarnessNotification> _source =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<SdkHarnessNotification> Task => _source.Task;

        public void Complete(SdkHarnessNotification notification) => _source.TrySetResult(notification);

        public void Fail(Exception error) => _source.TrySetException(error);
    }

    private readonly object _gate = new();
    private readonly SdkNotificationFilter? _filter;
    private readonly Action _unsubscribe;
    private readonly Queue<SdkHarnessNotification> _queue = new();
    private readonly List<Waiter> _waiters = [];
    private Exception? _failure;

    internal SdkNotificationSubscription(SdkNotificationFilter? filter, Action unsubscribe)
    {
        _filter = filter;
        _unsubscribe = unsubscribe;
    }

    /// <summary>等待下一条匹配通知；已排空且终态在场时立即失败。</summary>
    public Task<SdkHarnessNotification> NextAsync()
    {
        lock (_gate)
        {
            if (_queue.Count > 0) return Task.FromResult(_queue.Dequeue());
            if (_failure is not null) return Task.FromException<SdkHarnessNotification>(_failure);
            var waiter = new Waiter();
            _waiters.Add(waiter);
            return waiter.Task;
        }
    }

    /// <summary>取一条已到达的通知；没有就返回 null，不等待。</summary>
    public SdkHarnessNotification? TryNext()
    {
        lock (_gate) return _queue.Count > 0 ? _queue.Dequeue() : null;
    }

    /// <summary>退订、丢弃队列、拒绝所有等待者与未来等待。</summary>
    public void Close()
    {
        _unsubscribe();
        lock (_gate)
        {
            _queue.Clear();
            FailLocked(new SdkTransportClosedException("notification subscription closed"));
        }
    }

    internal void Fail(Exception error)
    {
        lock (_gate) FailLocked(error);
    }

    internal void Push(SdkHarnessNotification notification)
    {
        var matches = true;
        if (_filter is not null)
        {
            try
            {
                matches = _filter(notification);
            }
            catch (Exception error)
            {
                // 过滤器抛错只_detach自己：先退订再把异常当成本订阅的终态。
                _unsubscribe();
                Fail(error);
                return;
            }
        }
        if (!matches) return;

        Waiter? waiter;
        lock (_gate)
        {
            if (_failure is not null) return;
            if (_waiters.Count > 0)
            {
                waiter = _waiters[0];
                _waiters.RemoveAt(0);
            }
            else
            {
                waiter = null;
                _queue.Enqueue(notification);
            }
        }
        waiter?.Complete(notification);
    }

    private void FailLocked(Exception error)
    {
        _failure ??= error;
        foreach (var waiter in _waiters) waiter.Fail(_failure);
        _waiters.Clear();
    }
}
