namespace Dsh.Acp;

using System.Collections.Concurrent;

/// <summary>
/// 每个会话至多一个在跑的 prompt 取消源；<c>session/cancel</c> 只作用于当前活跃记录。
/// </summary>
public sealed class AcpPromptCancellation
{
    private readonly object _activeGate = new();
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _active =
        new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Task> _running =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, AcpPromptSlot> _slots = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AcpPromptSlot.Lease> _slotLeases = new(StringComparer.Ordinal);
    private readonly HashSet<string> _retireAfterFinish = new(StringComparer.Ordinal);

    /// <summary>为一次 prompt 建立链接令牌；同会话的旧记录会被替换。</summary>
    public CancellationToken Start(string sessionId, CancellationToken requestToken)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        var source = CancellationTokenSource.CreateLinkedTokenSource(requestToken);
        lock (_activeGate)
        {
            _active[sessionId] = source;
            return source.Token;
        }
    }

    internal CancellationToken StartSingleFlight(
        string sessionId,
        CancellationToken requestToken,
        Task completion)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        ArgumentNullException.ThrowIfNull(completion);
        lock (_activeGate)
        {
            if (_active.ContainsKey(sessionId))
            {
                throw AcpProtocolError.InvalidParams("a prompt is already in flight for this session");
            }

            if (!_slots.TryGetValue(sessionId, out var slot))
            {
                slot = new AcpPromptSlot();
                _slots.Add(sessionId, slot);
            }

            var lease = slot.Enter();
            CancellationTokenSource? source = null;
            try
            {
                source = CancellationTokenSource.CreateLinkedTokenSource(requestToken);
                _active[sessionId] = source;
                _running[sessionId] = completion;
                _slotLeases[sessionId] = lease;
                _retireAfterFinish.Remove(sessionId);
                return source.Token;
            }
            catch
            {
                if (source is not null)
                {
                    _active.TryRemove(sessionId, out _);
                    _running.TryRemove(sessionId, out _);
                    _slotLeases.Remove(sessionId);
                    source.Dispose();
                }
                lease.Dispose();
                if (_retireAfterFinish.Remove(sessionId)) _slots.Remove(sessionId);
                throw;
            }
        }
    }

    /// <summary>登记这次 prompt 的完成信号，供 close drain 等待。</summary>
    public void Track(string sessionId, Task completion)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        ArgumentNullException.ThrowIfNull(completion);
        _running[sessionId] = completion;
    }

    /// <summary>当前在跑的 prompt 所属会话，按 id 排序。</summary>
    public IReadOnlyList<string> ActiveSessions
    {
        get
        {
            lock (_activeGate)
            {
                return _active.Keys.Order(StringComparer.Ordinal).ToArray();
            }
        }
    }

    /// <summary>桥卸载时取消所有会话的 prompt，并等它们退出。</summary>
    public async Task CancelAllAndWaitAsync()
    {
        KeyValuePair<string, Task>[] running;
        lock (_activeGate)
        {
            running = _running.ToArray();
        }

        foreach (var sessionId in ActiveSessions)
        {
            TryCancel(sessionId);
        }

        if (running.Length == 0) return;
        try
        {
            await Task.WhenAll(running.Select(entry => entry.Value))
                .WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // 与会话 close 一样：执行器不响应取消时不能把整座桥永久挂住。
        }
    }

    /// <summary>取消该会话的活跃 prompt，并等它退场后才让 close 继续。</summary>
    public async Task CancelAndWaitAsync(string sessionId)
    {
        Cancel(sessionId);
        if (_running.TryGetValue(sessionId, out var completion))
        {
            try
            {
                await completion.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // 执行器不响应取消时不能让 close 永久挂着。
            }
        }
    }

    /// <summary>取消该会话的活跃 prompt；没有活跃记录时什么都不做。</summary>
    public void Cancel(string sessionId)
    {
        TryCancel(sessionId);
    }

    /// <summary>取消该会话的活跃 prompt，并报告是否存在活跃记录。</summary>
    public bool TryCancel(string sessionId)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        lock (_activeGate)
        {
            if (!_active.TryGetValue(sessionId, out var source)) return false;
            source.Cancel();
            return true;
        }
    }

    /// <summary>prompt 结束时清掉记录并释放链接源。</summary>
    public void Finish(string sessionId)
    {
        _running.TryRemove(sessionId, out _);
        lock (_activeGate)
        {
            if (_active.TryRemove(sessionId, out var source)) source.Dispose();
            if (_slotLeases.Remove(sessionId, out var lease))
            {
                lease.Dispose();
                if (_retireAfterFinish.Remove(sessionId)) _slots.Remove(sessionId);
            }
        }
    }

    internal void RetireSessionSlot(string sessionId)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        lock (_activeGate)
        {
            if (!_slots.ContainsKey(sessionId)) return;
            if (_slotLeases.ContainsKey(sessionId))
            {
                _retireAfterFinish.Add(sessionId);
                return;
            }

            _retireAfterFinish.Remove(sessionId);
            _slots.Remove(sessionId);
        }
    }

    /// <summary>这个会话当前是否有在跑的 prompt。</summary>
    public bool IsActive(string sessionId)
    {
        lock (_activeGate) return _active.ContainsKey(sessionId);
    }
}
