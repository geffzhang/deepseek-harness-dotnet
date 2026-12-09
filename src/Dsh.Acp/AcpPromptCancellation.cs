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

    /// <summary>登记这次 prompt 的完成信号，供 close drain 等待。</summary>
    public void Track(string sessionId, Task completion)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        ArgumentNullException.ThrowIfNull(completion);
        _running[sessionId] = completion;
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
        }
    }

    /// <summary>这个会话当前是否有在跑的 prompt。</summary>
    public bool IsActive(string sessionId)
    {
        lock (_activeGate) return _active.ContainsKey(sessionId);
    }
}
