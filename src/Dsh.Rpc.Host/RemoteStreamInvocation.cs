namespace Dsh.Rpc.Host;

using System.Runtime.CompilerServices;
using System.Text.Json;
using Dsh.Cordis;
using Dsh.RemoteAccess;
using Dsh.Rpc;

/// <summary>
/// 一条服务端流的完整 Host 侧出口（上游 <c>gateway.stream</c> 归一后的那段）。
/// </summary>
/// <remarks>
/// <b>准入与一元调用共用同一条门。</b> 上游的 10 步流水对 invoke 与 stream 都成立；
/// 这里先跑完 <see cref="RemoteInvocationGate"/> 与 <see cref="RemoteInvocationExecutor"/>，
/// 再按 <see cref="RemoteMethodDescriptor.IsStream"/> 决定要不要把返回值当序列写帧。
/// <para>
/// <b>失败经错误信封折成终点帧。</b> 业务流中途抛出的异常不是"流结束"，而是
/// <see cref="DownlinkErrorFrame"/>；码与一元错误同源，对端只需一套分支表。
/// </para>
/// </remarks>
public static class RemoteStreamInvocation
{
    /// <summary>跑一条流并返回下行帧序列（终点帧恰好一个）。</summary>
    /// <param name="ctx">提供服务的上下文。</param>
    /// <param name="peer">调用方。</param>
    /// <param name="catalog">方法契约目录。</param>
    /// <param name="lookups">lookup 注册表。</param>
    /// <param name="decide">访问判定。</param>
    /// <param name="streamId">这条流的连接内身份。</param>
    /// <param name="endpoint">端点名。</param>
    /// <param name="arguments">线上参数。</param>
    /// <param name="serialize">把一项写成 JSON 文本；省略时用附件 codec。</param>
    /// <param name="signal">取消。</param>
    /// <param name="uplink">这条流的上行序列；省略表示没有上行。</param>
    /// <param name="onUplinkClose">收尾时先关上行（上游 invocation.close 的那一步）。</param>
    /// <param name="onAttachment">每项结果里的附件包交给载具旁路；省略时附件只写占位符。</param>
    /// <returns>下行帧序列。</returns>
    public static async IAsyncEnumerable<RemoteFrame> StreamAsync(
        Context ctx,
        Peer peer,
        RemoteMethodCatalog catalog,
        ILookupRegistry lookups,
        Func<RemoteAccessRequest, RemoteAccessDecision> decide,
        string streamId,
        string endpoint,
        IReadOnlyDictionary<string, JsonElement> arguments,
        Func<object?, string>? serialize = null,
        [EnumeratorCancellation] CancellationToken signal = default,
        IAsyncEnumerable<string>? uplink = null,
        Func<CancellationToken, Task>? onUplinkClose = null,
        Action<RemoteAttachmentEnvelope>? onAttachment = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(streamId);
        var itemSerializer = serialize ?? AttachmentSerializer(onAttachment);

        var prepared = await RemoteInvocationGate.PrepareAsync(
            catalog, peer, endpoint, arguments, lookups, decide, signal).ConfigureAwait(false);

        if (!prepared.Descriptor.IsStream)
        {
            throw new RemoteInvocationException(
                endpoint,
                "gateway/signature-invalid",
                $"endpoint \"{endpoint}\" is not declared as a stream");
        }

        var result = await RemoteInvocationExecutor
            .InvokeAsync(ctx, prepared, signal, uplink)
            .ConfigureAwait(false);
        if (result is not IAsyncEnumerable<object?> source)
        {
            throw new RemoteInvocationException(
                endpoint,
                "gateway/signature-invalid",
                $"stream endpoint \"{endpoint}\" did not return an async sequence");
        }

        // ⚠️ 用 WriteTerminatedAsync 而不是 WriteAsync：上游把"已经开始后的业务异常"
        //    折成 error 帧（流的失败是流的内容），不冒给载具。
        await foreach (var frame in RemoteStreamWriter.WriteTerminatedAsync<object?>(
            streamId,
            source,
            itemSerializer,
            onUplinkClose,
            onFailure: error =>
            {
                var envelope = RemoteErrorEnvelope.Of(error);
                return (envelope.Code, envelope.Message);
            },
            signal: signal).ConfigureAwait(false))
        {
            yield return frame;
        }
    }

    private static Func<object?, string> AttachmentSerializer(
        Action<RemoteAttachmentEnvelope>? onAttachment) => value =>
    {
        var encoded = RemoteAttachmentCodec.Encode(value);
        if (onAttachment is not null)
        {
            foreach (var attachment in encoded.Attachments)
            {
                onAttachment(attachment);
            }
        }

        return encoded.ValueJson;
    };
}
