namespace Dsh.Acp;

using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dsh.Sdk.Protocol;

/// <summary>
/// ACP 入站 JSON-RPC 帧的分派端：把 <see cref="AcpHandlerTable"/> 接到 NDJSON 写端。
/// </summary>
/// <remarks>
/// 复用 B5 已有的 <see cref="IJsonRpcOutput"/>，不另造输出接口。响应帧只在 request 上产生；
/// notification 即便抛错也不回帧。上游的错误分界照旧：ACP 自己抛的
/// <see cref="AcpRequestException"/> 带原码，别的异常收敛成 <c>-32603</c>。
/// </remarks>
public sealed class AcpJsonRpcDispatcher(AcpHandlerTable handlers, IJsonRpcOutput output)
{
    /// <summary>与 B5 帧层一致：不做 ASCII 转义，否则非 ASCII 文案与 JSON.stringify 不同。</summary>
    private static readonly JsonSerializerOptions WireOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>处理一行入站 JSON-RPC。</summary>
    public async Task HandleLineAsync(string line, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(line);
        if (JsonNode.Parse(line) is not JsonObject frame)
        {
            return;
        }

        if (frame["method"] is not JsonValue methodNode)
        {
            return;
        }

        var method = methodNode.GetValue<string>();
        var id = frame["id"];
        AcpMessageKind kind;
        try
        {
            kind = AcpMethodRouter.Classify(method);
        }
        catch (AcpRequestException error)
        {
            if (id is not null) WriteError(id, error.Code, error.Message);
            return;
        }

        var parameters = frame["params"] as JsonObject ?? new JsonObject();

        if (kind == AcpMessageKind.Notification)
        {
            await handlers.DispatchAsync(method, parameters, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (id is null)
        {
            return;
        }

        try
        {
            var result = await handlers.DispatchAsync(method, parameters, cancellationToken).ConfigureAwait(false);
            var response = new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id.DeepClone(),
            };
            if (result is not null)
            {
                response["result"] = result.DeepClone();
            }

            Write(response);
        }
        catch (AcpRequestException error)
        {
            WriteError(id, error.Code, error.Message);
        }
        catch (Exception error)
        {
            WriteError(id, AcpProtocolError.InternalErrorCode, error.Message);
        }
    }

    private void Write(JsonObject frame) => output.Write(frame.ToJsonString(WireOptions) + "\n");

    private void WriteError(JsonNode id, int code, string message) => Write(new JsonObject
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id.DeepClone(),
        ["error"] = new JsonObject
        {
            ["code"] = code,
            ["message"] = message,
        },
    });
}
