namespace Dsh.Acp;

/// <summary>ACP 入站消息按方法分类后的形态。</summary>
public enum AcpMessageKind
{
    /// <summary>带 id 的 request，必须有响应。</summary>
    Request,

    /// <summary>不带 id 的 notification，不能回响应。</summary>
    Notification,
}

/// <summary>
/// 按桥实际注册的方法面分类入站消息（上游 <c>index.ts:383-394</c>）。
/// </summary>
public static class AcpMethodRouter
{
    /// <summary>
    /// 分类一个入站方法。
    /// </summary>
    /// <returns>这条路该走 request 还是 notification。</returns>
    /// <exception cref="AcpRequestException">方法没注册：<c>-32601</c>。</exception>
    public static AcpMessageKind Classify(string method)
    {
        ArgumentNullException.ThrowIfNull(method);

        if (AcpMethodSurface.IsServerRequest(method))
        {
            return AcpMessageKind.Request;
        }

        if (AcpMethodSurface.IsServerNotification(method))
        {
            return AcpMessageKind.Notification;
        }

        throw AcpProtocolError.MethodNotFound($"method not found: {method}");
    }
}
