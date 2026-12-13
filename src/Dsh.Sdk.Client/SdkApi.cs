namespace Dsh.Sdk.Client;


using System.Text.Json.Nodes;

/// <summary><see cref="SdkDeepSeekHarness"/> 的会话路由与输出上限配置。</summary>
/// <remarks>
/// 上游 `DeepSeekHarnessOptions` 同时携带启动选项；本仓 launch 解析（含 manifest / env）是
/// 调用方先用 <see cref="SdkLaunchRules"/> 算好 <see cref="SdkRuntimeLaunch"/> 再传入的接缝，
/// 所以这里只留 wire 握手需要的路由字段，不假装整棵 options 树等价。
/// </remarks>
public sealed record SdkHarnessOptions(
    string? Cwd = null,
    string? Provider = null,
    string? Model = null,
    string? ReasoningEffort = null,
    long? MaxTokens = null);

/// <summary>一次 prompt 的输入：文本或逐字送达的 content blocks。</summary>
public sealed class SdkPromptInput
{
    private SdkPromptInput(string? text, JsonArray? blocks)
    {
        Text = text;
        Blocks = blocks;
    }

    public string? Text { get; }
    public JsonArray? Blocks { get; }

    public static SdkPromptInput FromText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return new SdkPromptInput(text, null);
    }

    public static SdkPromptInput FromBlocks(JsonArray blocks)
    {
        ArgumentNullException.ThrowIfNull(blocks);
        return new SdkPromptInput(null, blocks);
    }

    /// <summary>字符串包成单个 text block，blocks 原样逐字透传。</summary>
    public JsonArray ToContentBlocks()
    {
        if (Blocks is not null) return Blocks;
        return [new JsonObject { ["type"] = "text", ["text"] = Text }];
    }
}

/// <summary>一次 run 的 owned activity interval：入队收据到下一次 idle。</summary>
public sealed record SdkRunResult(
    string SessionId,
    string FinalResponse,
    IReadOnlyList<JsonNode> Events,
    IReadOnlyList<SdkHarnessNotification> Notifications);

/// <summary>一次 run 的选项：目标 session 与按通知观察器。</summary>
public sealed record SdkRunOptions(
    string? SessionId = null,
    Action<SdkHarnessNotification>? OnNotification = null);

/// <summary>
/// 高层 run API：一个 <see cref="SdkDeepSeekHarness"/> 拥有同一个运行时子进程跨多个会话，
/// <see cref="SdkHarnessSession.RunAsync"/> 发 prompt 并在整棵会话树下一次 idle 时收口。
/// </summary>
public sealed class SdkDeepSeekHarness : IAsyncDisposable
{
    private readonly Func<SdkHarnessClient> _clientFactory;
    private readonly string _cwd;
    private readonly string _provider;
    private readonly string _model;
    private readonly string? _reasoningEffort;
    private readonly long? _maxTokens;
    private Task? _initialized;
    private bool _closed;
    private SdkHarnessClient _client;

    public SdkDeepSeekHarness(
        SdkRuntimeLaunch runtime,
        SdkHarnessOptions? options = null,
        Func<SdkHarnessClient>? clientFactory = null)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        options ??= new SdkHarnessOptions();
        _clientFactory = clientFactory ?? (() => new SdkHarnessClient(runtime));
        _client = _clientFactory();
        // 握手前绝对化：子进程按本进程 cwd spawn，wire cwd 在子进程里还会再解析一次；
        // 相对值会被双重解析（worker → worker/worker）。
        _cwd = Path.GetFullPath(options.Cwd ?? runtime.WorkingDirectory ?? Directory.GetCurrentDirectory());
        _provider = options.Provider ?? "deepseek-official";
        _model = options.Model ?? "deepseek-v4-flash";
        _reasoningEffort = options.ReasoningEffort;
        _maxTokens = options.MaxTokens;
    }

    /// <summary>当前拥有运行时的底层 client。握手失败且 SDK 自清理成功后会换新实例。</summary>
    public SdkHarnessClient Client => _client;

    /// <summary>启动运行时并只握手一次（幂等）。</summary>
    public Task StartAsync()
    {
        var existing = _initialized;
        if (existing is not null) return existing;
        var started = StartCoreAsync();
        _initialized = started;
        return started;
    }

    private async Task StartCoreAsync()
    {
        // 保证外层把本 Task 记进 _initialized 之后才可能重置它（同步抛错也一样）。
        await Task.Yield();
        try
        {
            _client.Start();
            await _client.InitializeAsync(new SdkInitializeParams(
                _cwd, _provider, _model, _reasoningEffort, _maxTokens)).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            _initialized = null;
            try
            {
                await _client.CloseAsync().ConfigureAwait(false);
            }
            catch (Exception cleanupError)
            {
                throw new AggregateException(
                    "DeepSeek Harness initialization and cleanup failed", error, cleanupError);
            }
            // HarnessClient.close 是终态：清理成功后换一台新子进程供下次重试。
            if (!_closed) _client = _clientFactory();
            throw;
        }
    }

    /// <summary>开一个会话句柄；不发 wire 流量，运行时在首次 prompt 时才建会话。</summary>
    public SdkHarnessSession Session(string? sessionId = null) =>
        new(this, sessionId ?? $"session-{Guid.NewGuid():N}");

    /// <summary>启动运行时并恢复持久化会话，不发输入；失败原样上抛。</summary>
    public async Task<SdkHarnessSession> ResumeSessionAsync(string sessionId)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        await StartAsync().ConfigureAwait(false);
        await _client.ResumeSessionAsync(sessionId).ConfigureAwait(false);
        return Session(sessionId);
    }

    /// <summary>在新（或指定）会话上跑一次 prompt。</summary>
    public Task<SdkRunResult> RunAsync(SdkPromptInput input, SdkRunOptions? options = null) =>
        Session(options?.SessionId).RunAsync(input, options?.OnNotification);

    /// <summary>关闭并回收运行时；幂等终态，close 之后失败握手不再重试。</summary>
    public Task CloseAsync()
    {
        _closed = true;
        return _client.CloseAsync();
    }

    public ValueTask DisposeAsync() => new(CloseAsync());
}

/// <summary>一个 SDK 会话：稳定 id 加上它拥有的 activity interval。</summary>
public sealed class SdkHarnessSession(SdkDeepSeekHarness harness, string id)
{
    public SdkDeepSeekHarness Harness { get; } = harness;
    public string Id { get; } = id;

    /// <summary>读有效目录（缺失时恢复到 Session origin）。</summary>
    public async Task<string> GetWorkingDirectoryAsync()
    {
        await Harness.StartAsync().ConfigureAwait(false);
        return await Harness.Client.GetWorkingDirectoryAsync(Id).ConfigureAwait(false);
    }

    /// <summary>改有效目录，不动既有进程与权限。</summary>
    public async Task<string> SetWorkingDirectoryAsync(string path)
    {
        await Harness.StartAsync().ConfigureAwait(false);
        return await Harness.Client.SetWorkingDirectoryAsync(Id, path).ConfigureAwait(false);
    }

    /// <summary>
    /// 入队一条 prompt，然后观察整棵会话树到下一次 idle。只等本会话的 durable 入队收据
    /// 出现才开始收事件；收据之前的通知仍按 wire 顺序交给 observer，但不进 RunResult.events。
    /// </summary>
    public async Task<SdkRunResult> RunAsync(
        SdkPromptInput input,
        Action<SdkHarnessNotification>? onNotification = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        await Harness.StartAsync().ConfigureAwait(false);
        var client = Harness.Client;
        var contentBlocks = input.ToContentBlocks();
        var events = new List<JsonNode>();
        var notifications = new List<SdkHarnessNotification>();

        var subscription = client.SubscribeSessionTree(Id);
        try
        {
            var messageId = await client.PromptAsync(Id, contentBlocks).ConfigureAwait(false);
            var received = false;
            while (true)
            {
                var notification = await subscription.NextAsync().ConfigureAwait(false);
                if (!received)
                {
                    if (notification.Method != "session.event"
                        || notification.Parameters["sessionId"] is not JsonValue sid
                        || !sid.TryGetValue<string>(out var owner)
                        || owner != Id
                        || notification.Parameters["event"] is not JsonNode raw
                        || !SdkRunProjection.IsInboxReceipt(raw, messageId))
                    {
                        continue;
                    }
                    received = true;
                }
                Collect(notification);
                if (notification.Method == "session.status"
                    && notification.Parameters["sessionId"] is JsonValue statusSid
                    && statusSid.TryGetValue<string>(out var statusOwner)
                    && statusOwner == Id
                    && notification.Parameters["status"] is JsonValue status
                    && status.TryGetValue<string>(out var statusText)
                    && statusText == "idle")
                {
                    break;
                }
            }
        }
        finally
        {
            subscription.Close();
        }

        return new SdkRunResult(Id, SdkRunProjection.FinalResponse(events), events, notifications);

        void Collect(SdkHarnessNotification notification)
        {
            JsonNode? validated = null;
            if (notification.Method == "session.event"
                && notification.Parameters["sessionId"] is JsonValue value
                && value.TryGetValue<string>(out var owner)
                && owner == Id
                && notification.Parameters["event"] is JsonNode raw)
            {
                // wire 边界：畸形 envelope 必须在进入 observer 之前变成协议错误。
                validated = SdkRunProjection.ValidatedSessionEvent(raw);
            }
            notifications.Add(notification);
            onNotification?.Invoke(notification);
            if (validated is not null) events.Add(validated);
        }
    }
}

/// <summary>raw session.event envelope 的读侧校验；畸形字段抛协议错误而非TypeError。</summary>
public static class SdkRunProjection
{
    public static JsonNode ValidatedSessionEvent(JsonNode? value)
    {
        if (value is not JsonObject envelope
            || envelope["type"] is not JsonValue typeValue
            || !typeValue.TryGetValue<string>(out var type))
        {
            throw new SdkProtocolException("session.event carried no event envelope: " + WireText(value));
        }
        if (type == "assistant/message")
        {
            var content = (envelope["data"] as JsonObject)?["message"] is JsonObject message
                ? message["content"]
                : null;
            if (content is not JsonArray blocks
                || !blocks.All(block => block is JsonObject item
                    && item["type"] is JsonValue blockType
                    && blockType.TryGetValue<string>(out _)))
            {
                throw new SdkProtocolException("assistant/message event carried malformed content: " + WireText(value));
            }
        }
        if (type == "turn/end")
        {
            if (envelope["data"] is not JsonObject data)
            {
                throw new SdkProtocolException("turn/end event carried malformed data: " + WireText(value));
            }
            ValidatedTurnEndReason(data["reason"]);
        }
        return envelope;
    }

    private static void ValidatedTurnEndReason(JsonNode? value)
    {
        if (value is not JsonObject reason
            || reason["kind"] is not JsonValue kindValue
            || !kindValue.TryGetValue<string>(out var kind))
        {
            throw new SdkProtocolException("turn/end carried no reason envelope: " + WireText(value));
        }
        if (kind != "aborted") return;
        if (reason["reason"] is not JsonObject cause
            || cause["kind"] is not JsonValue causeKindValue
            || !causeKindValue.TryGetValue<string>(out var causeKind))
        {
            throw new SdkProtocolException("turn/end carried a malformed aborted reason: " + WireText(value));
        }
        switch (causeKind)
        {
            case "user":
            case "parent":
            case "disposed":
            case "legacy":
                return;
            case "hook":
                if (cause["reason"] is not JsonValue hookReason
                    || !hookReason.TryGetValue<string>(out _))
                {
                    throw new SdkProtocolException("turn/end carried a malformed hook abort reason: " + WireText(value));
                }
                return;
            default:
                throw new SdkProtocolException("turn/end carried an unknown abort reason: " + WireText(value));
        }
    }

    /// <summary>raw event 是否是 messageId 的 durable 入队收据。</summary>
    public static bool IsInboxReceipt(JsonNode value, string messageId)
    {
        if (value is not JsonObject envelope
            || envelope["type"] is not JsonValue type
            || !type.TryGetValue<string>(out var typeText)
            || typeText != "agent/inbox/spliced"
            || envelope["data"] is not JsonObject data
            || data["inserted"] is not JsonArray inserted)
        {
            return false;
        }
        return inserted.Any(message => message is JsonObject item
            && item["id"] is JsonValue id
            && id.TryGetValue<string>(out var text)
            && text == messageId);
    }

    /// <summary>最后一条 assistant message 的 text blocks 串接；没有则空串。</summary>
    public static string FinalResponse(IReadOnlyList<JsonNode> events)
    {
        for (var index = events.Count - 1; index >= 0; index--)
        {
            if (events[index] is not JsonObject envelope
                || envelope["type"] is not JsonValue type
                || !type.TryGetValue<string>(out var typeText)
                || typeText != "assistant/message")
            {
                continue;
            }
            if ((envelope["data"] as JsonObject)?["message"] is not JsonObject message
                || message["content"] is not JsonArray blocks)
            {
                return string.Empty;
            }
            return string.Concat(blocks
                .OfType<JsonObject>()
                .Where(block => block["type"] is JsonValue blockType
                    && blockType.TryGetValue<string>(out var blockTypeName)
                    && blockTypeName == "text"
                    && block["text"] is JsonValue text
                    && text.TryGetValue<string>(out _))
                .Select(block => (string?)block["text"] ?? string.Empty));
        }
        return string.Empty;
    }

    private static string WireText(JsonNode? node) => node is null ? "null" : node.ToJsonString();

}
