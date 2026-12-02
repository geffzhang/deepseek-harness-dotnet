namespace Dsh.Acp;

using System.Collections.Concurrent;

/// <summary>
/// 每个会话一把锁：标准配置变更按进入桥的顺序串行执行。
/// </summary>
public sealed class AcpConfigSerializer
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates =
        new(StringComparer.Ordinal);

    /// <summary>在同一会话里串行执行一段异步工作。</summary>
    public async Task<T> RunAsync<T>(string sessionId, Func<Task<T>> work)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        ArgumentNullException.ThrowIfNull(work);
        var gate = _gates.GetOrAdd(sessionId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            return await work().ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }
}
