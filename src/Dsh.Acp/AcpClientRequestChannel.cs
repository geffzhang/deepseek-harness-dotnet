namespace Dsh.Acp;

using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dsh.Sdk.Protocol;

/// <summary>
/// ACP 桥向客户端发 request、并按 id 收回 response 的关联通道。
/// </summary>
/// <remarks>
/// <para>
/// 上游 <c>conn.request(methods.client.session.requestPermission, params)</c> 由 SDK 维护
/// 请求 id → Promise 的关联表；本仓的 <see cref="AcpJsonRpcDispatcher"/> 原本只处理
/// 入站调用，对响应形状的单帧一律静默忽略。这里补上那一格：<see cref="RequestAsync"/>
/// 写出带 id 的 request 并登记等待者，<see cref="TryHandleResponse"/> 被分派器在收到响应帧时
/// 按同一个 id 结算。
/// </para>
/// <para>
/// <b>只发本桥确实声明过的客户端方法。</b> 这个通道本身不是"任意 RPC 客户端"，
/// 调用点目前只有 <c>session/request_permission</c>；不提供重试、不推断应答内容。
/// </para>
/// <para>
/// <b>卸载时失败关闭。</b> <see cref="CancelAll"/> 把所有仍在等的请求结算成
/// <see cref="AcpProtocolError.InternalErrorCode"/>；调用方收到异常后按上游语义
/// 归一成 <c>unavailable</c>，不会把一个无人应答的提问当成放行。
/// </para>
/// </remarks>
public sealed class AcpClientRequestChannel
{
    /// <summary>与帧层一致：不做 ASCII 转义，否则非 ASCII 文案与 JSON.stringify 不同。</summary>
    private static readonly JsonSerializerOptions WireOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly IJsonRpcOutput _output;
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonNode?>> _pending =
        new(StringComparer.Ordinal);
    private long _nextId;

    /// <summary>创建一座关联通道；写端由宿主给出。</summary>
    public AcpClientRequestChannel(IJsonRpcOutput output)
    {
        ArgumentNullException.ThrowIfNull(output);
        _output = output;
    }

    /// <summary>写出一条带 id 的客户端 request，等待同 id 的响应。</summary>
    /// <param name="method">上游 methods.client.* 的字面量。</param>
    /// <param name="parameters">请求参数。</param>
    /// <returns>响应的 <c>result</c> 节点；服务端回 <c>error</c> 时抛 <see cref="AcpRequestException"/>。</returns>
    public Task<JsonNode?> RequestAsync(string method, JsonObject parameters)
    {
        ArgumentNullException.ThrowIfNull(method);
        ArgumentNullException.ThrowIfNull(parameters);

        var id = "acp-req-" + Interlocked.Increment(ref _nextId).ToString(CultureInfo.InvariantCulture);
        var completion = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = completion;

        var frame = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["method"] = method,
            ["params"] = parameters.DeepClone(),
        };

        try
        {
            _output.Write(frame.ToJsonString(WireOptions) + "\n");
        }
        catch
        {
            _pending.TryRemove(id, out _);
            throw;
        }

        return completion.Task;
    }

    /// <summary>
    /// 尝试把一条入站响应帧结算给等待者。
    /// </summary>
    /// <returns>这个 id 属于本通道时为真；无关响应仍交回分派器按原规则处理。</returns>
    /// <remarks>
    /// <b>没有 id 或 id 类型不对时直接不认。</b> JSON-RPC 的 id 只允许 string/number；
    /// 分派器已经先做过这道分类，但这里是唯一按 id 取人的地方，仍自己判一次。
    /// </remarks>
    public bool TryHandleResponse(JsonObject frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (frame["id"] is not JsonValue idValue || !TryIdKey(idValue, out var key)) return false;
        if (!_pending.TryRemove(key, out var completion)) return false;

        if (frame["error"] is JsonObject error)
        {
            var code = error["code"] is JsonValue codeValue
                && codeValue.TryGetValue<int>(out var parsedCode)
                ? parsedCode
                : AcpProtocolError.InternalErrorCode;
            var message = error["message"] is JsonValue messageValue
                && messageValue.GetValueKind() == JsonValueKind.String
                ? messageValue.GetValue<string>()
                : "request failed";
            completion.TrySetException(new AcpRequestException(code, message));
            return true;
        }

        completion.TrySetResult(frame["result"]?.DeepClone());
        return true;
    }

    /// <summary>卸载时把所有未答请求失败关闭。</summary>
    public void CancelAll()
    {
        foreach (var id in _pending.Keys.ToArray())
        {
            if (_pending.TryRemove(id, out var completion))
            {
                completion.TrySetException(
                    AcpProtocolError.Internal(AcpBridgeLifecycle.DisposedMessage));
            }
        }
    }

    private static bool TryIdKey(JsonValue id, out string key)
    {
        if (id.GetValueKind() == JsonValueKind.String)
        {
            key = id.GetValue<string>();
            return true;
        }

        if (id.GetValueKind() == JsonValueKind.Number && id.TryGetValue<long>(out var number))
        {
            key = number.ToString(CultureInfo.InvariantCulture);
            return true;
        }

        key = string.Empty;
        return false;
    }
}
