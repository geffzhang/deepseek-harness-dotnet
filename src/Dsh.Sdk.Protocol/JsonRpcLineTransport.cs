using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Dsh.Sdk.Protocol;

/// <summary>
/// 上游 `packages/sdk/protocol/src/transport.ts` 的 `JsonRpcLineTransport`：
/// 按行分隔的 JSON-RPC 2.0 帧层。<c>id + method</c> 是请求、只有 <c>id</c> 是响应、
/// 只有 <c>method</c> 是通知；语法错误的行忽略，handler 失败变成错误帧。
/// </summary>
/// <remarks>
/// <para>
/// <c>start</c> 只挂监听器、<c>close</c> 只摘监听器并拒绝在途请求，**不销毁调用方给的流**。
/// 没装 request handler 时回 <c>-32601</c>，handler 抛错时回 <c>-32603</c>，
/// 没装 notification handler 的通知直接丢掉。
/// </para>
/// <para>
/// 形状差（登记在差异账）：Node 的 <c>Readable</c>/<c>Writable</c> 换成
/// <see cref="IJsonRpcInput"/>/<see cref="IJsonRpcOutput"/> 两个推模式接口；
/// <c>randomUUID</c> 换成 <c>Guid.NewGuid().ToString("N")</c>；<c>AbortSignal</c> 换成
/// <see cref="JsonRpcAbortSignal"/>。行为（帧形状、错误码、UTF-8 分块、在途请求的三种拒绝源）逐格照上游。
/// </para>
/// </remarks>
public sealed class JsonRpcLineTransport
{
    // `JSON.stringify` 不转义非 ASCII；STJ 默认会转成 \uXXXX。保持线上逐字一致。
    private static readonly JsonSerializerOptions WireOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly IJsonRpcInput _input;
    private readonly IJsonRpcOutput _output;
    private readonly Decoder _decoder = Encoding.UTF8.GetDecoder();
    private readonly Dictionary<string, PendingRequest> _pending = new(StringComparer.Ordinal);

    private string _buffer = string.Empty;
    private bool _started;
    private Func<string, JsonObject, Task<JsonNode?>>? _requestHandler;
    private Action<string, JsonObject>? _notificationHandler;

    /// <param name="input">调用方持有的输入流。</param>
    /// <param name="output">调用方持有的输出流。</param>
    public JsonRpcLineTransport(IJsonRpcInput input, IJsonRpcOutput output)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        _input = input;
        _output = output;
    }

    /// <summary>挂上输入监听、开始读帧。幂等。</summary>
    public void Start()
    {
        if (_started) return;
        _started = true;
        _input.Data += OnData;
        _input.Error += OnInputError;
        _input.End += OnInputEnd;
    }

    /// <summary>摘掉监听并拒绝所有在途请求。<c>Start</c> 之前调用也是安全的。</summary>
    public void Close()
    {
        _input.Data -= OnData;
        _input.Error -= OnInputError;
        _input.End -= OnInputEnd;
        FailPending(new JsonRpcAbortException("JSON-RPC transport closed"));
    }

    /// <summary>安装 request handler，覆盖前一个。</summary>
    public void OnRequest(Func<string, JsonObject, Task<JsonNode?>> handler) =>
        _requestHandler = handler;

    /// <summary>安装 notification handler，覆盖前一个。</summary>
    public void OnNotification(Action<string, JsonObject> handler) =>
        _notificationHandler = handler;

    /// <summary>
    /// 在途请求条数。上游 `transport.spec.ts:69/:82` 用 `(transport as any).pending.size`
    /// 直接读私有 Map 来判「没注册在途状态」／「放弃后条目被删」；本仓把它做成公开只读
    /// 诊断属性，避免为一条判据引入反射或测试专用后门（形状差见 `N015`）。
    /// </summary>
    public int PendingRequestCount => _pending.Count;

    /// <summary>
    /// 发一个请求并等它的响应。<paramref name="signal"/> 被放弃时把在途条目删掉
    /// （不为可能永远不来的响应留状态）并以 reason 拒绝。
    /// </summary>
    public Task<JsonNode?> RequestAsync(
        string method,
        JsonObject? parameters = null,
        JsonRpcAbortSignal? signal = null)
    {
        var id = "req_" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
        // 在途表的键必须和响应帧里 `id` 节点的线上文本逐字一致：裸字符串 "req_x" 与
        // JSON 字符串 "\"req_x\"" 不是同一个键，否则响应永远认领不到在途条目。
        var key = IdKey(JsonValue.Create(id)!);
        var frame = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["method"] = method,
        };
        if (parameters is not null) frame["params"] = parameters.DeepClone();

        var completion = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        IDisposable? subscription = null;

        if (signal is not null)
        {
            if (signal.Aborted) return Task.FromException<JsonNode?>(AbortError(signal.Reason));
            subscription = signal.Subscribe(() =>
            {
                _pending.Remove(key);
                completion.TrySetException(AbortError(signal.Reason));
            });
        }

        _pending[key] = new PendingRequest(
            value =>
            {
                subscription?.Dispose();
                completion.TrySetResult(value);
            },
            error =>
            {
                subscription?.Dispose();
                completion.TrySetException(error);
            });

        try
        {
            Write(frame);
        }
        catch (Exception error)
        {
            // 上游这里对非 Error 抛值做 `new Error(String(error))`；C# 只能抛 Exception，
            // 于是「字符串化非 Error 写失败」那一格在本仓没有对应物（差异账如实记）。
            _pending.Remove(key);
            subscription?.Dispose();
            completion.TrySetException(error);
        }

        return completion.Task;
    }

    /// <summary>发通知；<paramref name="parameters"/> 缺省时线上完全没有 <c>params</c> 键。</summary>
    public void Notify(string method, JsonObject? parameters = null)
    {
        var frame = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["method"] = method,
        };
        if (parameters is not null) frame["params"] = parameters.DeepClone();
        Write(frame);
    }

    /// <summary>
    /// 用一次空写当屏障，等此前所有帧的写回调结算。空写本身不产生字节。
    /// </summary>
    public Task FlushAsync()
    {
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            _output.Write(string.Empty, error =>
            {
                if (error is null) completion.TrySetResult(true);
                else completion.TrySetException(error);
            });
        }
        catch (Exception error)
        {
            completion.TrySetException(error);
        }
        return completion.Task;
    }

    private void OnData(ReadOnlyMemory<byte> chunk)
    {
        _buffer += Decode(chunk.Span, flush: false);
        DrainLines();
    }

    private void OnInputError(Exception error) => FailPending(error);

    private void OnInputEnd()
    {
        _buffer += Decode(ReadOnlySpan<byte>.Empty, flush: true);
        DrainLines();
        FailPending(new JsonRpcAbortException("JSON-RPC input closed"));
    }

    private string Decode(ReadOnlySpan<byte> bytes, bool flush)
    {
        var chars = new char[Encoding.UTF8.GetMaxCharCount(bytes.Length) + 1];
        var count = _decoder.GetChars(bytes, chars, flush);
        return new string(chars, 0, count);
    }

    private void DrainLines()
    {
        for (;;)
        {
            var newline = _buffer.IndexOf('\n');
            if (newline < 0) break;
            var line = _buffer[..newline].Trim();
            _buffer = _buffer[(newline + 1)..];
            if (line.Length == 0) continue;
            // 上游 `void this.handleLine(line)`：逐行互不等待，在途 handler 可以乱序结算。
            _ = HandleLineQuietlyAsync(line);
        }
    }

    private async Task HandleLineQuietlyAsync(string line)
    {
        try
        {
            await HandleLineAsync(line);
        }
        catch (Exception)
        {
            // 与上游的 void promise 一致：写回响应失败不冒泡到输入监听器。
        }
    }

    private async Task HandleLineAsync(string line)
    {
        JsonNode? message;
        try
        {
            message = JsonNode.Parse(line);
        }
        catch (JsonException)
        {
            // 只有 JSON 语法错误走到这里；对端发来的畸形行忽略。
            return;
        }

        if (message is not JsonObject frame) return;
        var id = frame["id"];
        var method = MethodText(frame["method"]);
        var hasId = IsId(id);

        if (hasId && method is not null)
        {
            await HandleIncomingRequestAsync(id!, method, ObjectParams(frame["params"]));
            return;
        }
        if (hasId)
        {
            HandleIncomingResponse(id!, frame);
            return;
        }
        if (method is not null)
        {
            _notificationHandler?.Invoke(method, ObjectParams(frame["params"]));
        }
    }

    private async Task HandleIncomingRequestAsync(JsonNode id, string method, JsonObject parameters)
    {
        var handler = _requestHandler;
        if (handler is null)
        {
            WriteError(id, -32601, "method not found: " + method);
            return;
        }

        JsonNode? result;
        try
        {
            result = await handler(method, parameters);
        }
        catch (Exception error)
        {
            WriteError(id, -32603, error.Message);
            return;
        }

        var response = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id.DeepClone(),
        };
        // 上游 `JSON.stringify` 会省掉值为 undefined 的 result 键。
        if (result is not null) response["result"] = result.DeepClone();
        Write(response);
    }

    private void HandleIncomingResponse(JsonNode id, JsonObject frame)
    {
        if (!_pending.Remove(IdKey(id), out var pending)) return;

        if (frame["error"] is JsonObject error)
        {
            pending.Reject(new JsonRpcResponseError(
                ErrorCode(error["code"]),
                ErrorMessage(error["message"]),
                error["data"]?.DeepClone()));
            return;
        }
        pending.Resolve(frame["result"]?.DeepClone());
    }

    private void WriteError(JsonNode id, int code, string message) =>
        Write(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id.DeepClone(),
            ["error"] = new JsonObject { ["code"] = code, ["message"] = message },
        });

    private void Write(JsonObject frame) =>
        _output.Write(frame.ToJsonString(WireOptions) + "\n");

    private void FailPending(Exception error)
    {
        var waiters = _pending.Values.ToArray();
        _pending.Clear();
        foreach (var waiter in waiters) waiter.Reject(error);
    }

    /// <summary>线上的 id 文本就是字典键；字符串与数值各按自己的 JSON 形状。</summary>
    private static string IdKey(JsonNode id) => id.ToJsonString(WireOptions);

    private static int? ErrorCode(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<int>(out var code) ? code : null;

    private static string ErrorMessage(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var message)
            ? message
            : "JSON-RPC error";

    private static bool IsId(JsonNode? node) =>
        node is JsonValue value
        && (value.TryGetValue<string>(out _)
            || value.TryGetValue<long>(out _)
            || value.TryGetValue<double>(out _));

    private static string? MethodText(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    /// <summary>上游 `objectParams`：数组与标量一律塌成空对象。</summary>
    private static JsonObject ObjectParams(JsonNode? parameters) =>
        parameters is JsonObject value ? value : new JsonObject();

    private static Exception AbortError(object? reason) =>
        reason is Exception error
            ? error
            : new JsonRpcAbortException(
                "JSON-RPC request aborted: " + (reason?.ToString() ?? "null"));

    private sealed record PendingRequest(Action<JsonNode?> Resolve, Action<Exception> Reject);
}
