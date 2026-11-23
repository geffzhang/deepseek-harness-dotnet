namespace Dsh.Rpc.Host;

using Dsh.Rpc;

/// <summary>
/// 连接层与网关之间的**流适配器**（上游 <c>TypertGatewayService.wireStream</c>，两个成员：
/// <c>open</c> 与 <c>failure</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这是连接层的入口，不是帧的编解码。</b> WebSocket 多路复用器与本地 Host 传输共用它：
/// 上游注释 *"Carrier adapter shared by the WebSocket mux and local Host transports."*
/// 也就是说，一条流从"载具收到一次 open 请求"到"网关开始处理"之间，只经过这一个对象。
/// </para>
/// <para>
/// <b>⚠️ 本仓落了什么、没落什么，先说清。</b>
/// </para>
/// <list type="bullet">
/// <item><b>落了</b>：两条端点路由的分派、入口的三道守卫（Peer 活着 / 允许转发事件 / 端点可解析）、
/// 以及失败折叠。**这些都不需要真连接、不需要事件订阅表**，判据可以自立。</item>
/// <item><b>没落</b>：<c>openRemoteEvents</c>（要转发事件订阅表与四种事件帧）、<c>openStream</c>
/// （要完整准入编排 + 上行窗口 + 接收方方法调用）。**它们都要一个真的连接在跑**。</item>
/// </list>
/// <para>
/// 这个切法与 §554／§572／§574 一致：**同一个包里"判据自立"与"要真宿主"两半的比重决定切法。**
/// </para>
/// </remarks>
public static class WireStream
{
    /// <summary>转发事件流的端点名（上游 <c>REMOTE_EVENT_STREAM_ENDPOINT = '$events'</c>）。</summary>
    /// <remarks>
    /// <b>⚠️ 它是**网关自己拥有**的端点，不来自任何 descriptor。</b> 上游注释：
    /// *"A Gateway-owned stream reads no uplink"*——所以它连上行都不读，
    /// 而且要在入口处就把上行放掉（否则那些项会占住一个有界收件箱）。
    /// </remarks>
    public const string EventStreamEndpoint = "$events";

    /// <summary>
    /// 判定一次 open 请求走哪条路，并跑完两条路都必须过的守卫。
    /// </summary>
    /// <param name="endpoint">端点名。</param>
    /// <param name="peer">调用方 Peer。</param>
    /// <returns>路由结果：要么是事件流，要么是普通流。</returns>
    /// <exception cref="WireStreamException">入口守卫没过。</exception>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 守卫顺序有意：先"Peer 还活着"，再"允许转发事件"。</b>
    /// 反过来的话，一个已经断开的 Peer 会先收到"你不允许转发事件"——
    /// 那是个**误导性诊断**：它的问题不是权限，是它已经走了。
    /// </para>
    /// <para>
    /// <b>⚠️ 事件流的守卫比普通流多一道。</b> 普通流的准入在 <see cref="RemoteReceiverResolver"/> 那条链上；
    /// 事件流绕开了那个链（它连服务都没有），所以"允许转发事件"这一条必须在这里判。
    /// 上游把这两道守卫直接写在 <c>openWireStream</c> 的事件流分支里，本仓照办。
    /// </para>
    /// </remarks>
    public static WireStreamRoute Route(string endpoint, Peer peer)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(peer);

        // 两道守卫对两条路都成立，所以先跑——顺序见 remarks。
        AssertPeerLive(peer, endpoint);

        if (string.Equals(endpoint, EventStreamEndpoint, StringComparison.Ordinal))
        {
            // 事件流多一道：它绕开了服务准入，所以在这里判"能不能收转发事件"。
            RequireInteractions(peer, endpoint);
            return WireStreamRoute.EventStream;
        }

        return WireStreamRoute.Call;
    }

    /// <summary>
    /// 守卫：Peer 必须还活着（上游 <c>assertPeerLive</c>）。
    /// </summary>
    /// <param name="peer">调用方 Peer。</param>
    /// <param name="endpoint">端点名，用于诊断。</param>
    /// <exception cref="WireStreamException">Peer 已释放。</exception>
    /// <remarks>
    /// <b>⚠️ 它读的是 <c>peer.Signal</c> 而不是一个 <c>IsDisposed</c> 标志。</b>
    /// 上游同样读 <c>peer.signal.aborted</c>——理由是**信号是连接的真相**：
    /// 释放流程可能正在进行（标志已置位、注册还没撤完），而信号一旦取消就不可逆。
    /// 判"连接还能不能用"要问信号，不要问一个可能领先或落后于它的标志位。
    /// </remarks>
    public static void AssertPeerLive(Peer peer, string endpoint)
    {
        ArgumentNullException.ThrowIfNull(peer);
        ArgumentNullException.ThrowIfNull(endpoint);

        if (peer.Signal.IsCancellationRequested)
        {
            throw new WireStreamException(
                endpoint, WireStreamFailure.PeerDisposed, "the calling Peer has been disposed");
        }
    }

    /// <summary>
    /// 守卫：这个 Peer 必须被允许收转发事件（上游 <c>requireInteractions</c>）。
    /// </summary>
    /// <param name="peer">调用方 Peer。</param>
    /// <param name="endpoint">端点名，用于诊断。</param>
    /// <exception cref="WireStreamException">不允许转发事件。</exception>
    /// <remarks>
    /// <b>⚠️ 这与业务权限是两件事。</b> 上游注释：<c>interactions</c> 说的是
    /// *"Whether the Peer may open a forwarded-event stream; this does not grant business permissions."*
    /// 所以这里的拒绝理由是"载具不给它这条通道"，不是"它没权限看这些事件"——
    /// 后者由 <c>RemoteAccessDecider</c> 在逐个事件上判。
    /// </remarks>
    public static void RequireInteractions(Peer peer, string endpoint)
    {
        ArgumentNullException.ThrowIfNull(peer);
        ArgumentNullException.ThrowIfNull(endpoint);

        if (peer.Interactions != PeerInteractions.Answer)
        {
            throw new WireStreamException(
                endpoint,
                WireStreamFailure.InteractionsForbidden,
                "forwarded Remote events require interactions=answer");
        }
    }

    /// <summary>
    /// 把加载具上的任何异常折成线上错误（上游 <c>wireStream.failure</c> → <c>rpcError</c>）。
    /// </summary>
    /// <param name="error">抛出的异常。</param>
    /// <returns>可上线的错误。</returns>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 两道分叉，顺序不能换：</b>
    /// </para>
    /// <list type="number">
    /// <item>**已经是可上线的错误**（<see cref="WireStreamException"/>）⇒ 原样透传它的码。
    /// 这些码是协议的一部分，调用方按它分支。</item>
    /// <item>**其余一切** ⇒ <c>gateway/internal</c> + 异常消息。
    /// 上游在这里刻意**不**透传任意异常的 <c>Message</c> 之外的任何东西——
    /// 内部异常的类型名、栈、字段都是本地诊断信息，跨到线上等于泄漏实现细节。</item>
    /// </list>
    /// <para>
    /// <b>⚠️ 与 <c>RemoteStreamWriter.DefaultFailure</c> 的分工。</b> 那个折的是**流开始之后**
    /// 业务方法抛的异常（结局是 <c>stream/failed</c> 帧）；这个折的是**加载具层**的任何异常
    /// （结局是一条错误应答）。两者都在"把异常变成协议值"，但**层级不同**——
    /// 流的失败是流的内容，载具的失败是这次请求的答复。
    /// </para>
    /// </remarks>
    public static WireStreamError Failure(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);

        if (error is WireStreamException known)
        {
            return new WireStreamError(known.Code, known.Message, known.Details);
        }

        return new WireStreamError(InternalCode, error.Message, EmptyDetails);
    }

    /// <summary>非协议异常的稳定码（上游 <c>gateway/internal</c>）。</summary>
    public const string InternalCode = "gateway/internal";

    private static readonly IReadOnlyDictionary<string, string> EmptyDetails =
        new Dictionary<string, string>(StringComparer.Ordinal);
}

/// <summary>一次 open 请求走哪条路。</summary>
public enum WireStreamRoute
{
    /// <summary>普通远程调用流（走完整准入流水）。</summary>
    Call,

    /// <summary>网关自己拥有的转发事件流（<c>$events</c>）。</summary>
    EventStream,
}

/// <summary>载具层的失败形态（上游 <c>gateway/*</c> 里与连接相关的那几个）。</summary>
public enum WireStreamFailure
{
    /// <summary>调用方 Peer 已释放（上游 <c>gateway/peer-disposed</c>）。</summary>
    PeerDisposed,

    /// <summary>这个 Peer 不允许收转发事件（上游 <c>gateway/interactions-forbidden</c>）。</summary>
    InteractionsForbidden,
}

/// <summary>一条可上线的错误（上游 <c>RemoteStreamFailure</c> / <c>ConnectionRpcError</c>）。</summary>
/// <param name="Code">稳定错误码。</param>
/// <param name="Message">给人看的消息。</param>
/// <param name="Details">附加字段（可为空）。</param>
public sealed record WireStreamError(
    string Code,
    string Message,
    IReadOnlyDictionary<string, string> Details);

/// <summary>载具层拒绝这次 open（上游 <c>TypertGatewayError</c> 的连接相关那几个）。</summary>
public sealed class WireStreamException : Exception
{
    /// <summary>建一个载具层失败。</summary>
    /// <param name="endpoint">端点名。</param>
    /// <param name="failure">失败形态。</param>
    /// <param name="problem">具体问题。</param>
    public WireStreamException(string endpoint, WireStreamFailure failure, string problem)
        : base($"Remote endpoint \"{endpoint}\" was refused by the carrier: {problem}")
    {
        Endpoint = endpoint;
        Failure = failure;
        Problem = problem;
    }

    /// <summary>端点名。</summary>
    public string Endpoint { get; }

    /// <summary>失败形态。</summary>
    public WireStreamFailure Failure { get; }

    /// <summary>具体问题。</summary>
    public string Problem { get; }

    /// <summary>这个失败对应的线上码。</summary>
    public string Code => Failure switch
    {
        WireStreamFailure.PeerDisposed => "gateway/peer-disposed",
        WireStreamFailure.InteractionsForbidden => "gateway/interactions-forbidden",
        _ => throw new InvalidOperationException($"unreachable carrier failure {Failure}"),
    };

    /// <summary>可上线的附加字段。</summary>
    public IReadOnlyDictionary<string, string> Details =>
        new Dictionary<string, string>(StringComparer.Ordinal) { ["endpoint"] = Endpoint };
}
