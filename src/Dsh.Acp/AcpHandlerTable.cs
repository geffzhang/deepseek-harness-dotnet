namespace Dsh.Acp;

using System.Text.Json.Nodes;

/// <summary>
/// ACP 入站方法的处理器表（上游 <c>index.ts:383-394</c> 的
/// <c>onRequest</c> / <c>onNotification</c> 注册点）。
/// </summary>
/// <remarks>
/// 这里不碰 stdio 传输，也不替 handler 做业务；它只保证三件事：
/// 注册的方法必须和路由分类一致、notification 不回值、没注册的 handler 不静默成功。
/// </remarks>
public sealed class AcpHandlerTable
{
    private readonly Dictionary<string, Func<JsonObject, CancellationToken, Task<JsonNode?>>> _requests =
        new(StringComparer.Ordinal);

    private readonly Dictionary<string, Action<JsonObject>> _notifications =
        new(StringComparer.Ordinal);

    /// <summary>注册一个 request handler。</summary>
    /// <exception cref="AcpRequestException">方法不是已注册的 request。</exception>
    public void OnRequest(string method, Func<JsonObject, CancellationToken, Task<JsonNode?>> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        if (AcpMethodRouter.Classify(method) != AcpMessageKind.Request)
        {
            throw AcpProtocolError.MethodNotFound($"method not found: {method}");
        }

        _requests[method] = handler;
    }

    /// <summary>注册一个 notification handler。</summary>
    /// <exception cref="AcpRequestException">方法不是已注册的 notification。</exception>
    public void OnNotification(string method, Action<JsonObject> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        if (AcpMethodRouter.Classify(method) != AcpMessageKind.Notification)
        {
            throw AcpProtocolError.MethodNotFound($"method not found: {method}");
        }

        _notifications[method] = handler;
    }

    /// <summary>这个 request 是否已经有 handler。</summary>
    public bool ContainsRequest(string method) => _requests.ContainsKey(method);

    /// <summary>这个 notification 是否已经有 handler。</summary>
    public bool ContainsNotification(string method) => _notifications.ContainsKey(method);

    /// <summary>
    /// 分派一条入站消息。
    /// </summary>
    /// <returns>request 的响应节点；notification 恒为 <see langword="null"/>。</returns>
    /// <exception cref="AcpRequestException">方法未知，或这个方法的 handler 没注册。</exception>
    public async Task<JsonNode?> DispatchAsync(
        string method,
        JsonObject parameters,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        var kind = AcpMethodRouter.Classify(method);
        if (kind == AcpMessageKind.Request)
        {
            if (!_requests.TryGetValue(method, out var handler))
            {
                throw AcpProtocolError.MethodNotFound($"method not found: {method}");
            }

            return await handler(parameters, cancellationToken).ConfigureAwait(false);
        }

        if (!_notifications.TryGetValue(method, out var notify))
        {
            throw AcpProtocolError.MethodNotFound($"method not found: {method}");
        }

        notify(parameters);
        return null;
    }
}
