namespace Dsh.Acp;

using System.Collections.Concurrent;

/// <summary>
/// 同一会话的 close 操作合并成一次 drain；drain 期间会话仍可见但视为 closing。
/// </summary>
public sealed class AcpCloseCoordinator(AcpSessionRegistry registry)
{
    private readonly ConcurrentDictionary<string, Lazy<Task>> _closing = new(StringComparer.Ordinal);

    /// <summary>这个会话是否正在 drain。</summary>
    public bool IsClosing(string sessionId) => _closing.ContainsKey(sessionId);

    /// <summary>共享同一个 close task；已关闭的会话直接完成。</summary>
    public Task CloseAsync(string sessionId, Func<string, Task>? flusher)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        if (!registry.Contains(sessionId)) return Task.CompletedTask;

        var lazy = _closing.GetOrAdd(
            sessionId,
            id => new Lazy<Task>(() => RunAsync(id, flusher), LazyThreadSafetyMode.ExecutionAndPublication));
        return lazy.Value;
    }

    private async Task RunAsync(string sessionId, Func<string, Task>? flusher)
    {
        Exception? failure = null;
        try
        {
            if (flusher is not null) await flusher(sessionId).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            failure = error;
        }

        registry.Close(sessionId);
        _closing.TryRemove(sessionId, out _);
        if (failure is not null)
        {
            throw AcpProtocolError.Internal($"session close failed: {failure.Message}");
        }
    }
}
