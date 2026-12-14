namespace Dsh.Acp;

using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dsh.Sdk.Protocol;

/// <summary>
/// ACP 入站 JSON-RPC 帧的分派端：把 <see cref="AcpHandlerTable"/> 接到 NDJSON 写端。
/// </summary>
/// <remarks>
/// 复用 B5 已有的 <see cref="IJsonRpcOutput"/>，不另造输出接口。单帧与非空 batch 都按上游
/// <c>jsonrpc.test.js</c> 的 wire 面处理：request 回帧、notification 不回帧、畸形成员回
/// <c>-32600</c>（id=null），同一批的响应聚成一个 JSON 数组帧。
/// </remarks>
public sealed class AcpJsonRpcDispatcher(
    AcpHandlerTable handlers,
    IJsonRpcOutput output,
    AcpBridgeLifecycle? lifecycle = null,
    AcpClientRequestChannel? clientRequests = null)
{
    /// <summary>与 B5 帧层一致：不做 ASCII 转义，否则非 ASCII 文案与 JSON.stringify 不同。</summary>
    private static readonly JsonSerializerOptions WireOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>处理一行入站 JSON-RPC（单帧或 batch）。</summary>
    public async Task HandleLineAsync(string line, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(line);
        JsonNode? parsed;
        try
        {
            parsed = JsonNode.Parse(line);
        }
        catch (JsonException)
        {
            Write(InvalidRequest());
            return;
        }

        if (parsed is JsonArray batch)
        {
            var replies = await DispatchBatchAsync(batch, cancellationToken).ConfigureAwait(false);
            if (replies.Count > 0) Write(new JsonArray(replies.Cast<JsonNode?>().ToArray()));
            return;
        }

        var single = await DispatchNodeAsync(parsed, allowResponseShaped: true, cancellationToken)
            .ConfigureAwait(false);
        if (single.Count > 0) Write(single[0]);
    }

    private async Task<List<JsonObject>> DispatchBatchAsync(
        JsonArray batch,
        CancellationToken cancellationToken)
    {
        var replies = new List<JsonObject>();
        if (batch.Count == 0)
        {
            replies.Add(InvalidRequest());
            return replies;
        }

        foreach (var member in batch)
        {
            replies.AddRange(await DispatchNodeAsync(member, false, cancellationToken).ConfigureAwait(false));
        }

        return replies;
    }

    private async Task<List<JsonObject>> DispatchNodeAsync(
        JsonNode? node,
        bool allowResponseShaped,
        CancellationToken cancellationToken)
    {
        if (node is not JsonObject frame) return [InvalidRequest()];

        var methodNode = frame["method"];
        var id = frame["id"];
        var versionOk = frame["jsonrpc"] is JsonValue version
            && version.GetValueKind() == JsonValueKind.String
            && string.Equals(version.GetValue<string>(), "2.0", StringComparison.Ordinal);

        if (methodNode is null)
        {
            // 单帧响应不是入站调用；batch 里的响应成员是劫持，必须拒绝。
            if (allowResponseShaped
                && versionOk
                && IsValidId(id)
                && (frame["result"] is not null || frame["error"] is not null))
            {
                // §1059：这是桥向客户端发 request 后收回的那条 response。交给关联通道按 id
                // 结算；无关响应仍按上游 SDK 的客户端侧行为静默忽略，不回帧、不报错。
                _ = clientRequests?.TryHandleResponse(frame);
                return [];
            }

            return [InvalidRequest()];
        }

        if (!versionOk
            || methodNode is not JsonValue named
            || named.GetValueKind() != JsonValueKind.String
            || (id is not null && !IsValidId(id)))
        {
            return [InvalidRequest()];
        }

        var method = named.GetValue<string>();
        // 卸载中的桥不能再接新活；notification 没有 id，只能静默丢弃，
        // request 则用统一消息回一个内部错误，避免先建会话再发现无人拥有。
        if (lifecycle?.IsDisposed == true)
        {
            return id is null
                ? []
                : [Error(id, AcpProtocolError.InternalErrorCode, AcpBridgeLifecycle.DisposedMessage)];
        }

        AcpMessageKind kind;
        try
        {
            kind = AcpMethodRouter.Classify(method);
        }
        catch (AcpRequestException error)
        {
            return id is null
                ? [InvalidRequest()]
                : [Error(id, error.Code, error.Message)];
        }

        var parameters = frame["params"] as JsonObject ?? new JsonObject();
        if (kind == AcpMessageKind.Notification)
        {
            await handlers.DispatchAsync(method, parameters, cancellationToken).ConfigureAwait(false);
            return [];
        }

        if (id is null) return [InvalidRequest()];

        try
        {
            var result = await handlers.DispatchAsync(method, parameters, cancellationToken).ConfigureAwait(false);
            var response = new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id.DeepClone(),
            };
            if (result is not null) response["result"] = result.DeepClone();
            return [response];
        }
        catch (AcpRequestException error)
        {
            return [Error(id, error.Code, error.Message)];
        }
        catch (Exception error)
        {
            return [Error(id, AcpProtocolError.InternalErrorCode, error.Message)];
        }
    }

    private static bool IsValidId(JsonNode? id) =>
        id is JsonValue value
        && value.GetValueKind() is JsonValueKind.String or JsonValueKind.Number;

    private static JsonObject InvalidRequest() =>
        Error(null, AcpProtocolError.InvalidRequestCode, "invalid request");

    private static JsonObject Error(JsonNode? id, int code, string message) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id?.DeepClone() ?? JsonValue.Create((string?)null)!,
        ["error"] = new JsonObject
        {
            ["code"] = code,
            ["message"] = message,
        },
    };

    private void Write(JsonNode frame) => output.Write(frame.ToJsonString(WireOptions) + "\n");
}
