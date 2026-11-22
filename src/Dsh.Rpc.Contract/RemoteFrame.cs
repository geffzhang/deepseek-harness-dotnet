namespace Dsh.Rpc;

/// <summary>
/// 载具上跑的消息（上游 <c>api/gateway/src/stream-protocol.ts</c> 的帧类型的本仓投影）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这不是 JSON-RPC。</b> 上游的载具是自定义帧协议（实测 <c>api/gateway</c> 与
/// <c>typert/protocol</c> 里 <c>jsonrpc</c> 零命中），跑在**一条 WebSocket 上多路复用的逻辑流**
/// 之上。所以这里没有 <c>jsonrpc</c> 字段、没有 <c>params</c> 信封——
/// 帧本身就是全部语义。详见 <c>porting/18-rpc-carrier-assessment.md</c>。
/// </para>
/// <para>
/// <b>⚠️ 上行与下行是两套不对称的帧。</b> 上行（Client→Host）四型：
/// <c>open</c> / <c>item</c> / <c>end</c> / <c>cancel</c>；下行（Host→Client）三型：
/// <c>next</c> / <c>end</c> / <c>error</c>。不对称是刻意的——上行要能"开一条流"，
/// 下行不需要（流是上行开的）；下行要能"带错误结束"，上行不需要（取消就是取消）。
/// </para>
/// <para>
/// <b>⚠️ 这是异步迭代器在线上的映射。</b> 上行 <c>item</c>/<c>end</c> 对应生成器的输入，
/// 下行 <c>next</c>/<c>end</c>/<c>error</c> 对应它的产出。<b>Capastrum 完全没有这个形态</b>
/// （它只有单次请求/响应），这是本仓必须自己长出来的那部分。
/// </para>
/// </remarks>
public abstract record RemoteFrame
{
    /// <summary>这条帧属于哪条逻辑流（上游 <c>streamId</c>）。</summary>
    /// <remarks>
    /// <b>⚠️ <c>streamId</c> 由 Client 生成，在**连接内**唯一。</b> 上游不要求它全局唯一——
    /// 流表按连接隔离（<c>RemoteStreamMuxConnection.streams</c>），跨连接不共享。
    /// </remarks>
    public required string StreamId { get; init; }
}

// ── 上行：Client → Host ───────────────────────────────────────────────────

/// <summary>
/// 开一条逻辑流（上游 <c>{ type: 'open', streamId, endpoint, payload }</c>）。
/// </summary>
/// <remarks>
/// <b>⚠️ 重复 <c>open</c> 是唯一会关掉连接的协议违规。</b> 上游
/// <c>RemoteStreamMuxConnection.openStream</c> 在流表里已有该 id 时抛错，
/// 上层把 socket 以 <c>1008</c> 关掉。其余三种上行帧对"流已不在表里"都是**静默丢弃**——
/// 网络在途的帧撤不回，"流刚结束、item 刚好到"是常态而不是故障。
/// </remarks>
public sealed record OpenStreamFrame : RemoteFrame
{
    /// <summary>端点名（<c>&lt;namespace&gt;/&lt;method&gt;</c> 或 Gateway 自有端点）。</summary>
    public required string Endpoint { get; init; }

    /// <summary>调用载荷的原样 JSON 文本（上游是 <c>unknown</c>，本仓保持未解析）。</summary>
    /// <remarks>
    /// <b>⚠️ 保持未解析是刻意的。</b> 载荷要交给 descriptor 的 codec 校验，
    /// 在那之前任何"先反序列化成某个类型"的尝试都会把一个本该被拒绝的值变成异常。
    /// </remarks>
    public required string PayloadJson { get; init; }
}

/// <summary>一帧上行值（上游 <c>{ type: 'item', streamId, value }</c>）。</summary>
public sealed record UplinkItemFrame : RemoteFrame
{
    /// <summary>值的原样 JSON 文本。</summary>
    public required string ValueJson { get; init; }
}

/// <summary>上行半关闭（上游 <c>{ type: 'end', streamId }</c>）。</summary>
/// <remarks>
/// <b>⚠️ 半关闭不是取消。</b> 关掉上行之后方法仍可以继续往下产出——
/// 这与"取消"（<see cref="CancelStreamFrame"/>）是两件事。
/// </remarks>
public sealed record UplinkEndFrame : RemoteFrame;

/// <summary>取消整条逻辑流（上游 <c>{ type: 'cancel', streamId }</c>）。</summary>
public sealed record CancelStreamFrame : RemoteFrame;

// ── 下行：Host → Client ───────────────────────────────────────────────────

/// <summary>一帧下行值（上游 <c>{ type: 'next', streamId, … }</c>）。</summary>
public sealed record DownlinkItemFrame : RemoteFrame
{
    /// <summary>值的原样 JSON 文本。</summary>
    public required string ValueJson { get; init; }
}

/// <summary>下行结束（上游 <c>{ type: 'end', streamId }</c>）。</summary>
public sealed record DownlinkEndFrame : RemoteFrame;

/// <summary>下行以失败结束（上游 <c>{ type: 'error', streamId, error }</c>）。</summary>
public sealed record DownlinkErrorFrame : RemoteFrame
{
    /// <summary>稳定错误码（上游 <c>RemoteStreamFailure.code</c>）。</summary>
    public required string Code { get; init; }

    /// <summary>人类可读摘要。</summary>
    public required string Message { get; init; }
}
