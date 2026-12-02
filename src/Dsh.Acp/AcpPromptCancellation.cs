namespace Dsh.Acp;

using System.Collections.Concurrent;

/// <summary>
/// 每个会话至多一个在跑的 prompt 取消源；<c>session/cancel</c> 只作用于当前活跃记录。
/// </summary>
public sealed class AcpPromptCancellation
{
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _active =
        new(StringComparer.Ordinal);

    /// <summary>为一次 prompt 建立链接令牌；同会话的旧记录会被替换。</summary>
    public CancellationToken Start(string sessionId, CancellationToken requestToken)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        var source = CancellationTokenSource.CreateLinkedTokenSource(requestToken);
        _active[sessionId] = source;
        return source.Token;
    }

    /// <summary>取消该会话的活跃 prompt；没有活跃记录时什么都不做。</summary>
    public void Cancel(string sessionId)
    {
        if (_active.TryGetValue(sessionId, out var source)) source.Cancel();
    }

    /// <summary>prompt 结束时清掉记录并释放链接源。</summary>
    public void Finish(string sessionId)
    {
        if (_active.TryRemove(sessionId, out var source)) source.Dispose();
    }

    /// <summary>这个会话当前是否有在跑的 prompt。</summary>
    public bool IsActive(string sessionId) => _active.ContainsKey(sessionId);
}
