namespace Dsh.Acp;

/// <summary>
/// 本仓 ACP 桥真正注册的方法面（上游 <c>index.ts:383-394</c> 的注册顺序）。
/// </summary>
/// <remarks>
/// 上游 SDK 的 <c>AGENT_METHODS</c> 有 20 多个名字，但桥只注册其中 8 个 request
/// 与 1 个 notification。<b>方法面要多一个就是编造能力，少一个就是漏注册</b>；
/// <c>session/cancel</c> 走 <c>onNotification</c>，线上消息没有 id，
/// 不能按 request 回响应。
/// </remarks>
public static class AcpMethodSurface
{
    /// <summary>本桥注册的 request 方法，按上游注册顺序。</summary>
    public static readonly string[] ServerRequests =
    [
        "initialize",
        "authenticate",
        "session/new",
        "session/list",
        "session/resume",
        "session/close",
        "session/set_config_option",
        "session/prompt",
    ];

    /// <summary>本桥注册的 notification 方法。</summary>
    public static readonly string[] ServerNotifications = ["session/cancel"];

    /// <summary>本桥会发给客户端的 notification。</summary>
    public static readonly string[] ClientNotifications =
    [
        "session/update",
        "session/request_permission",
    ];

    /// <summary>这个方法是否注册为 request。</summary>
    public static bool IsServerRequest(string method) =>
        Array.Exists(ServerRequests, candidate => string.Equals(candidate, method, StringComparison.Ordinal));

    /// <summary>这个方法是否注册为 notification。</summary>
    public static bool IsServerNotification(string method) =>
        Array.Exists(ServerNotifications, candidate => string.Equals(candidate, method, StringComparison.Ordinal));
}
