namespace Dsh.Ai.DeepSeek.Tests;

using System.Net;
using System.Text;
using System.Text.Json;

/// <summary>测试夹具：连接事实、请求、消息与一个可录制的假 HTTP 处理器。</summary>
internal static class Fixtures
{
    public const string Flash = "deepseek-flash";
    public const string Pro = "deepseek-v4-pro";

    public static DeepSeekConnectionOptions Connection(
        RequestDefaults? defaults = null,
        int maxTokens = 1000,
        int streamIdleTimeoutMs = 300_000,
        IReadOnlyList<DeepSeekCatalogModel>? models = null,
        string baseUrl = "https://api.example.com") => new()
        {
            BaseUrl = baseUrl,
            Defaults = defaults ?? new RequestDefaults(),
            MaxTokens = maxTokens,
            DefaultContextWindow = 64_000,
            Models = models ?? DeepSeekModels.Default,
            StreamIdleTimeoutMs = streamIdleTimeoutMs,
            RetryPolicy = new ResolvedNormalRetryPolicy
            {
                Backoff = new ResolvedRetryBackoff(500, 10_000, 0.1),
                MaxRetries = 5,
                RetryableCodes = RetryPolicies.DefaultRetryableCodes,
            },
        };

    public static GenerateOptions Options(
        string model = Flash,
        IReadOnlyList<IRequestMessage>? messages = null,
        string? system = null,
        int? maxTokens = null,
        double? temperature = null,
        IReadOnlyList<string>? stop = null,
        IReadOnlyList<ToolSchema>? tools = null,
        string? reasoningEffort = null,
        string? sessionId = null,
        RequestPurpose? purpose = null,
        CancellationToken signal = default) => new()
        {
            Provider = "deepseek",
            Model = model,
            Messages = messages ?? [Msg.User("hi")],
            System = system,
            MaxTokens = maxTokens,
            Temperature = temperature,
            Stop = stop,
            Tools = tools,
            ReasoningEffort = reasoningEffort is null ? null : new ReasoningEffortId(reasoningEffort),
            SessionId = sessionId,
            Purpose = purpose,
            Signal = signal,
        };

    public static DeepSeekRequestAuth Auth(string key = "sk-test") =>
        new(new Dictionary<string, string>(StringComparer.Ordinal) { ["x-api-key"] = key });

    public static ToolSchema Tool(
        string name = "get_weather",
        string description = "Look up the weather",
        bool deferLoading = false) => new(
        name,
        description,
        new Dictionary<string, object?>
        {
            ["type"] = "object",
            ["properties"] = new Dictionary<string, object?>
            {
                ["city"] = new Dictionary<string, object?> { ["type"] = "string" },
            },
        },
        deferLoading);

    /// <summary>把 SSE 帧体读成一个字符串，供假处理器使用。</summary>
    public static string Json(DeepSeekWireRequest request) => DeepSeekWireJson.ToJson(request);
}

/// <summary>消息的构造捷径。</summary>
internal static class Msg
{
    public static SystemMessage SystemPrompt(string text) => Dsh.Ai.Messages.CreateSystemMessage(text);

    public static UserMessage User(string text) =>
        Dsh.Ai.Messages.CreateUserMessage([new TextBlock(text)]);

    public static UserMessage User(params ContentBlock[] blocks) =>
        Dsh.Ai.Messages.CreateUserMessage(blocks);

    public static AssistantMessage Assistant(params ContentBlock[] blocks) =>
        Dsh.Ai.Messages.CreateAssistantMessage(blocks, "deepseek", Fixtures.Flash);

    public static AssistantMessage Assistant(
        string model,
        object? replayState,
        params ContentBlock[] blocks) =>
        Dsh.Ai.Messages.CreateAssistantMessage(blocks, "deepseek", model, replayState);

    public static ToolResultMessage ToolResult(string callId, string text, bool isError = false) =>
        Dsh.Ai.Messages.CreateToolResultMessage(
            new ToolCallId(callId),
            text.Length == 0 ? [] : [new TextBlock(text)],
            isError);

    public static DeveloperMessage Developer(params ContentBlock[] blocks) =>
        Dsh.Ai.Messages.CreateDeveloperMessage(blocks);
}

/// <summary>SSE 帧与响应体的构造。</summary>
internal static class Sse
{
    /// <summary>把若干 JSON 事件拼成一段 SSE 帧体。</summary>
    /// <param name="events">各事件的 JSON 文本；<c>event:</c> 行按 <c>type</c> 字段自动补齐。</param>
    public static string Body(params string[] events)
    {
        var builder = new StringBuilder();
        foreach (var json in events)
        {
            using var document = JsonDocument.Parse(json);
            var type = document.RootElement.TryGetProperty("type", out var element)
                ? element.GetString()
                : null;
            if (type is not null)
            {
                builder.Append("event: ").Append(type).Append('\n');
            }

            builder.Append("data: ").Append(json).Append("\n\n");
        }

        return builder.ToString();
    }

    public static HttpResponseMessage Stream(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "text/event-stream"),
    };

    public static HttpResponseMessage StreamOf(params string[] events) => Stream(Body(events));

    public static HttpResponseMessage StreamWithHeaders(string body, params (string Name, string Value)[] headers)
    {
        var response = Stream(body);
        foreach (var (name, value) in headers)
        {
            response.Headers.TryAddWithoutValidation(name, value);
        }

        return response;
    }

    public static HttpResponseMessage Failure(HttpStatusCode status, string body) => new(status)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
    };
}

/// <summary>一次被录制下来的请求（不持 <see cref="HttpRequestMessage"/>，避免处置后读不到头）。</summary>
/// <param name="Method">HTTP 方法。</param>
/// <param name="Url">完整地址。</param>
/// <param name="Headers">请求头的快照（同名多值以 <c>, </c> 连接）。</param>
/// <param name="Body">请求体文本。</param>
internal sealed record Captured(
    string Method,
    string Url,
    IReadOnlyDictionary<string, string> Headers,
    string Body);

/// <summary>按序号产出响应的假处理器。</summary>
internal sealed class Handler : HttpMessageHandler
{
    private readonly Func<Captured, int, HttpResponseMessage> _respond;

    public Handler(Func<Captured, int, HttpResponseMessage> respond) => _respond = respond;

    public Handler(HttpResponseMessage response)
        : this((_, _) => response)
    {
    }

    public List<Captured> Requests { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var body = request.Content is null
            ? string.Empty
            : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in request.Headers)
        {
            headers[header.Key] = string.Join(", ", header.Value);
        }

        if (request.Content is not null)
        {
            foreach (var header in request.Content.Headers)
            {
                headers[header.Key] = string.Join(", ", header.Value);
            }
        }

        var captured = new Captured(
            request.Method.Method,
            request.RequestUri?.ToString() ?? string.Empty,
            headers,
            body);
        Requests.Add(captured);
        return _respond(captured, Requests.Count - 1);
    }
}

/// <summary>读一条流的所有 chunk。</summary>
internal static class Collect
{
    public static async Task<List<StreamChunk>> AllAsync(IAsyncEnumerable<StreamChunk> stream)
    {
        var chunks = new List<StreamChunk>();
        await foreach (var chunk in stream.ConfigureAwait(false))
        {
            chunks.Add(chunk);
        }

        return chunks;
    }
}

/// <summary>把若干 JSON 文本当成事件序列喂给翻译器。</summary>
internal static class Events
{
    public static IAsyncEnumerable<JsonElement> Of(params string[] events)
    {
        var parsed = new List<JsonElement>(events.Length);
        foreach (var json in events)
        {
            using var document = JsonDocument.Parse(json);
            parsed.Add(document.RootElement.Clone());
        }

        return Enumerate(parsed);
    }

    private static async IAsyncEnumerable<JsonElement> Enumerate(IEnumerable<JsonElement> items)
    {
        foreach (var item in items)
        {
            yield return item;
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }
}

/// <summary>每次只返回 <c>n</c> 个字节的流，用来把 UTF-8 与行边界切开。</summary>
internal sealed class ChunkedStream(byte[] payload, int chunkSize) : Stream
{
    private int _offset;

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => payload.Length;

    public override long Position
    {
        get => _offset;
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        var take = Math.Min(Math.Min(chunkSize, count), payload.Length - _offset);
        if (take <= 0)
        {
            return 0;
        }

        Array.Copy(payload, _offset, buffer, offset, take);
        _offset += take;
        return take;
    }

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

