namespace Dsh.Session.Format.V0ToV1;

using Dsh.Cosmokit;

/// <summary>把已发布 v0 提升为已发布 v1 的恒等迁移边（上游 <c>session-format-v0-to-v1</c>）。</summary>
/// <remarks>
/// <para>
/// <b>"恒等"指的是头，不是正文。</b> <see cref="MigrateHeader"/> 只改版本号；
/// 正文那一侧要做的事多得多：四类 <c>compact/*</c> 改名、<c>steering/message</c> 折进
/// <c>user/message</c>、旧的 <c>turn/start</c> 丢掉 <c>trigger</c>、<c>request/header</c> 丢掉
/// <c>messagePrefix</c>、没有 id 的消息补一个确定性 id、没有 <c>retryId</c> 的重试补一个
/// 可跨行复用的 <c>retryId</c>、没有 <c>compactionId</c> 的压缩事务补一个。
/// </para>
/// <para>
/// <b>补出来的 id 必须是确定性的，而且必须能跨行复用。</b> 上游用
/// <c>legacy-message:{sessionId}:{seq}</c> 这类形式：同一份日志迁移两次得到同一串字节，
/// 而"跨行复用"靠的是这次迁移过程里的两个 <see cref="LegacyNormalizationState"/> 表——
/// 一条 <c>tool/result</c> 的替换操作要引用被它遮住的那条消息，而那条消息可能自己也没有 id。
/// </para>
/// <para>
/// <b>两个"这个构建读不懂"的拒收点。</b> <c>request/header-delta</c>、<c>mode/set</c>
/// 与 <c>request/header</c> 的 <c>fallback</c> 原因被明确判成"不支持"而不是"损坏"：
/// 它们是**曾经存在过、后来被删掉**的语义，坦白说"这个构建不带这条路"比谎称日志坏了有用。
/// </para>
/// </remarks>
public sealed class SessionFormatV0ToV1Migration : ISessionFormatMigration
{
    /// <summary>这条边的名字。</summary>
    public const string MigrationName = "@deepseek-ai/dsh-session-format-v0-to-v1";

    /// <inheritdoc />
    public string Name => MigrationName;

    /// <inheritdoc />
    public long FromVersion => 0;

    /// <inheritdoc />
    public long ToVersion => 1;

    /// <summary>唯一的一条边。</summary>
    public static SessionFormatV0ToV1Migration Instance { get; } = new();

    /// <inheritdoc />
    public SessionFormatHeader MigrateHeader(SessionFormatHeader header)
    {
        ArgumentNullException.ThrowIfNull(header);
        AssertHeaderVersion(header, 0);
        return header.WithVersion(1);
    }

    /// <inheritdoc />
    public ISessionFormatMigrationStage CreateStage(SessionFormatMigrationStageInput input) =>
        new ReleasedV0ToV1Stage(input);

    /// <inheritdoc />
    public void ValidateTargetHeader(SessionFormatHeader header) =>
        ReleasedV0Validation.AssertReleasedV1Header(header);

    private static void AssertHeaderVersion(SessionFormatHeader header, long version)
    {
        if (header.Version != version)
        {
            throw new SessionFormatException($"expected format v{version} header");
        }
    }
}

/// <summary>v0→v1 的正文阶段（上游 <c>ReleasedV0ToV1Stage</c>）。</summary>
/// <remarks>
/// <b>它有状态，而且状态跨行。</b> 补出来的 <c>retryId</c> 与 <c>compactionId</c>
/// 要在同一份日志内被后续行认出来，所以它们存在阶段实例上而不是每次调用重建。
/// 这正是"迁移边不能是无状态函数"的地方——也是继承切点必须能提前声明的原因：
/// 这一代不改变事件条数（除了展开压缩串），于是切点直接等于源切点。
/// </remarks>
internal sealed class ReleasedV0ToV1Stage : ISessionFormatMigrationStage
{
    private readonly SessionFormatMigrationStageInput _input;
    private readonly LegacyNormalizationState _state = new();
    private readonly long _inheritedEventCount;

    internal ReleasedV0ToV1Stage(SessionFormatMigrationStageInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.SourceHeader.Version != 0)
        {
            throw new SessionFormatException("expected format v0 header");
        }

        if (!input.SourceInheritedEventCount.HasValue)
        {
            throw new SessionFormatException("format v0 inherited event count must be a non-negative safe integer");
        }

        _input = input;
        _inheritedEventCount = input.SourceInheritedEventCount.Value;
        HeaderInheritedEventCount = Optional<long>.Of(_inheritedEventCount);
    }

    /// <inheritdoc />
    public Optional<long> HeaderInheritedEventCount { get; }

    /// <inheritdoc />
    public void TransformEvent(SessionFormatEvent @event, ISessionFormatMigrationContext context)
    {
        ArgumentNullException.ThrowIfNull(@event);
        ArgumentNullException.ThrowIfNull(context);
        var normalized = Normalize(@event);
        AssertSourceDeliveryMarker(normalized);
        context.EmitEvent(normalized);
    }

    /// <inheritdoc />
    public void TransformRun(ISessionFormatEventRun run, ISessionFormatMigrationContext context)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(context);

        // 已发布的压缩行原样交给下一版——它马上要在 v1→v2 里被重新压成 v1 的形状，
        // 现在展开纯属白做功，而那是 N 倍内存。
        if (run is ReleasedAssistantChunkRun released)
        {
            context.EmitRun(released);
            return;
        }

        foreach (var @event in run.Expand())
        {
            TransformEvent(@event, context);
        }
    }

    /// <inheritdoc />
    public long Finish(ISessionFormatMigrationContext context) => _inheritedEventCount;

    private SessionFormatEvent Normalize(SessionFormatEvent @event)
    {
        var named = NormalizeCompactionType(@event);
        AssertSupportedLegacyType(named);
        var start = NormalizeTurnStart(named);
        var end = NormalizeTurnEnd(start);
        var header = NormalizeRequestHeader(end);
        var steering = NormalizeSteering(header);
        var retry = NormalizeRetry(steering);
        var compaction = NormalizeCompaction(retry);
        var message = NormalizeMessage(compaction);

        // 压缩串本身不在这里校验：它要等到被展开成 assistant/chunk 之后才是一条完整事件。
        if (message.Type != ReleasedV0Codecs.AssistantChunkType)
        {
            ReleasedV0Validation.AssertReleasedEventPayload(message, 0);
        }

        var messageId = EventMessageId(message);
        if (messageId is not null)
        {
            _state.MessageIds[message.Seq] = messageId;
        }

        return message;
    }

    private string SessionId => _input.SourceHeader.Id;

    private static SessionFormatEvent NormalizeCompactionType(SessionFormatEvent @event) => @event.Type switch
    {
        "compact/start" => @event.WithType("compaction/start"),
        "compact/summary" => @event.WithType("compaction/summary"),
        "compact/end" => @event.WithType("compaction/end"),
        "compact/prune" => @event.WithType("compaction/prune"),
        _ => @event,
    };

    private void AssertSupportedLegacyType(SessionFormatEvent @event)
    {
        if (@event.Type is "request/header-delta" or "mode/set")
        {
            throw new SessionFormatUnsupportedMigrationException(
                $"session {Quote(SessionId)} contains unsupported legacy {@event.Type} event at seq {@event.Seq}");
        }

        if (@event.Type == "request/header")
        {
            var data = ReleasedV0Keys.Record(@event.Data, $"request/header {@event.Seq} data");
            if (data.Get("reason") is SessionJsonString { Value: "fallback" })
            {
                throw new SessionFormatUnsupportedMigrationException(
                    $"session {Quote(SessionId)} contains unsupported request/header reason \"fallback\" at seq {@event.Seq}");
            }
        }
    }

    private SessionFormatEvent NormalizeTurnStart(SessionFormatEvent @event)
    {
        if (@event.Type != "turn/start")
        {
            return @event;
        }

        var data = ReleasedV0Keys.Record(@event.Data, $"turn/start {@event.Seq} data");
        if (!data.ContainsKey("trigger"))
        {
            return @event;
        }

        ReleasedV0Keys.Assert(data, ["turn", "trigger"], [], $"turn/start {@event.Seq} data");
        var turn = SessionFormatJson.Count(data.Get("turn"), $"turn/start {@event.Seq} turn");
        var trigger = ReleasedV0Keys.Record(data.Get("trigger"), $"turn/start {@event.Seq} trigger");
        if (turn < 1
            || trigger.Get("kind") is not SessionJsonString { Value.Length: > 0 })
        {
            throw MalformedLegacy("turn/start", @event.Seq);
        }

        return @event.WithData(new SessionJsonObject([new("turn", SessionJsonNumber.Of(turn))]));
    }

    private SessionFormatEvent NormalizeTurnEnd(SessionFormatEvent @event)
    {
        if (@event.Type != "turn/end")
        {
            return @event;
        }

        var data = ReleasedV0Keys.Record(@event.Data, $"turn/end {@event.Seq} data");
        ReleasedV0Keys.Assert(data, ["turn", "reason"], [], $"turn/end {@event.Seq} data");
        var turn = SessionFormatJson.Count(data.Get("turn"), $"turn/end {@event.Seq} turn");
        if (turn < 1)
        {
            throw MalformedLegacy("turn/end", @event.Seq);
        }

        var reason = ReleasedV0Keys.Record(data.Get("reason"), $"turn/end {@event.Seq} reason");
        if (reason.Get("kind") is not SessionJsonString kind)
        {
            throw MalformedLegacy("turn/end", @event.Seq);
        }

        SessionJsonObject replacement;
        switch (kind.Value)
        {
            case "completed":
            case "blocked":
            case "max-tokens":
            case "interrupted":
                ReleasedV0Keys.Assert(reason, ["kind"], [], $"turn/end {@event.Seq} reason");
                return @event;
            case "aborted":
                if (reason.ContainsKey("reason"))
                {
                    return @event;
                }

                ReleasedV0Keys.Assert(reason, ["kind"], [], $"turn/end {@event.Seq} reason");
                replacement = ReleasedV0Codecs.Of(
                    ("kind", new SessionJsonString("aborted")),
                    ("reason", ReleasedV0Codecs.Of(("kind", new SessionJsonString("legacy")))));
                break;
            case "disposed":
                ReleasedV0Keys.Assert(reason, ["kind"], [], $"turn/end {@event.Seq} reason");
                replacement = ReleasedV0Codecs.Of(
                    ("kind", new SessionJsonString("aborted")),
                    ("reason", ReleasedV0Codecs.Of(("kind", new SessionJsonString("disposed")))));
                break;
            case "error":
                if (reason.ContainsKey("error"))
                {
                    return @event;
                }

                replacement = NormalizeErrorReason(reason, @event.Seq);
                break;
            default:
                return @event;
        }

        return @event.WithData(data.With("reason", replacement));
    }

    private SessionJsonObject NormalizeErrorReason(SessionJsonObject reason, long seq)
    {
        SessionFormatJson.Count(reason.Get("step"), $"turn/end {seq} error step");
        var failure = reason.Get("failure");
        if (failure is not null)
        {
            ReleasedV0Keys.Assert(reason, ["kind", "step", "failure"], [], $"turn/end {seq} reason");
            var record = ReleasedV0Keys.Record(failure, $"turn/end {seq} failure");
            ReleasedV0Keys.Assert(
                record,
                ["message", "code"],
                ["status", "providerRetryAfterMs", "requestId"],
                $"turn/end {seq} failure");
            if (record.Get("message") is not SessionJsonString || record.Get("code") is not SessionJsonString)
            {
                throw MalformedLegacy("turn/end", seq);
            }

            return ReleasedV0Codecs.Of(
                ("kind", new SessionJsonString("error")),
                ("error", record));
        }

        ReleasedV0Keys.Assert(reason, ["kind", "step", "message"], ["code"], $"turn/end {seq} reason");
        if (reason.Get("message") is not SessionJsonString message
            || (reason.Get("code") is not null && reason.Get("code") is not SessionJsonString))
        {
            throw MalformedLegacy("turn/end", seq);
        }

        var code = (reason.Get("code") as SessionJsonString)?.Value ?? "UNKNOWN";
        return ReleasedV0Codecs.Of(
            ("kind", new SessionJsonString("error")),
            ("error", ReleasedV0Codecs.Of(
                ("message", message),
                ("code", new SessionJsonString(code)))));
    }

    private SessionFormatEvent NormalizeRequestHeader(SessionFormatEvent @event)
    {
        if (@event.Type != "request/header")
        {
            return @event;
        }

        var data = ReleasedV0Keys.Record(@event.Data, $"request/header {@event.Seq} data");
        var header = ReleasedV0Keys.Record(data.Get("header"), $"request/header {@event.Seq} header");
        if (!header.ContainsKey("messagePrefix"))
        {
            return @event;
        }

        if (header.Get("messagePrefix") is not SessionJsonArray)
        {
            throw new SessionFormatException(
                $"session {Quote(SessionId)} contains malformed request/header messagePrefix at seq {@event.Seq}");
        }

        return @event.WithData(data.With("header", ReleasedV0Js.Without(header, "messagePrefix")));
    }

    private SessionFormatEvent NormalizeSteering(SessionFormatEvent @event)
    {
        if (@event.Type != "steering/message")
        {
            return @event;
        }

        var data = ReleasedV0Keys.Record(@event.Data, $"steering/message {@event.Seq} data");
        if (data.ContainsKey("message"))
        {
            ReleasedV0Keys.Assert(data, ["turn", "message"], [], $"steering/message {@event.Seq} data");
            SessionFormatJson.Count(data.Get("turn"), $"steering/message {@event.Seq} turn");

            // 这一版把消息体整个搬进 data，连 role 都信载荷里的那个。
            return @event.WithType("user/message").WithData(data.Get("message")!);
        }

        ReleasedV0Keys.Assert(data, ["turn", "content", "source"], [], $"steering/message {@event.Seq} data");
        SessionFormatJson.Count(data.Get("turn"), $"steering/message {@event.Seq} turn");
        var message = ReleasedV0Js.Without(data, "turn");
        var entries = new List<KeyValuePair<string, SessionJsonValue>>(message.Entries)
        {
            new("id", new SessionJsonString(LegacyMessageId(@event.Seq))),
            new("role", new SessionJsonString("user")),
        };
        return @event.WithType("user/message").WithData(new SessionJsonObject(entries));
    }

    private SessionFormatEvent NormalizeRetry(SessionFormatEvent @event)
    {
        if (@event.Type != "llm/retry")
        {
            return @event;
        }

        var data = ReleasedV0Keys.Record(@event.Data, $"llm/retry {@event.Seq} data");
        var chain = string.Join(
            "\0",
            new SessionJsonValue?[] { data.Get("turn"), data.Get("step"), data.Get("provider"), data.Get("policyKey") }
                .Select(ReleasedV0Js.JsonStringify));
        if (data.Get("retryId") is SessionJsonString retryId && retryId.Value.Length > 0)
        {
            _state.RetryIds[chain] = retryId.Value;
            return @event;
        }

        if (data.ContainsKey("retryId"))
        {
            return @event;
        }

        var migrated = _state.RetryIds.TryGetValue(chain, out var known)
            ? known
            : $"legacy-retry:{SessionId}:{@event.Seq}";
        _state.RetryIds[chain] = migrated;
        return @event.WithData(data.With("retryId", new SessionJsonString(migrated)));
    }

    private SessionFormatEvent NormalizeCompaction(SessionFormatEvent @event)
    {
        if (@event.Type == "session/end-seed")
        {
            _state.CompactionId = null;
            return @event;
        }

        if (@event.Type == "compaction/start")
        {
            var startData = ReleasedV0Keys.Record(@event.Data, $"compaction/start {@event.Seq} data");
            if (startData.Get("compactionId") is SessionJsonString existing && existing.Value.Length > 0)
            {
                _state.CompactionId = existing.Value;
                return @event;
            }

            if (startData.ContainsKey("compactionId"))
            {
                return @event;
            }

            var id = $"legacy-compaction:{SessionId}:{@event.Seq}";
            _state.CompactionId = id;
            return @event.WithData(startData.With("compactionId", new SessionJsonString(id)));
        }

        var openId = _state.CompactionId;
        if (openId is null)
        {
            return @event;
        }

        if (@event.Type is "compaction/summary" or "compaction/end")
        {
            var normalized = AddCompactionId(@event, openId);
            if (@event.Type == "compaction/end")
            {
                _state.CompactionId = null;
            }

            return normalized;
        }

        if (@event.Type != "user/message")
        {
            return @event;
        }

        var data = ReleasedV0Keys.Record(@event.Data, $"user/message {@event.Seq} data");
        if (data.Get("source") is not SessionJsonObject source
            || source.Get("kind") is not SessionJsonString { Value: "plugin" }
            || source.Get("plugin") is not SessionJsonString { Value: "compact" }
            || source.ContainsKey("compactionId"))
        {
            return @event;
        }

        var withId = new List<KeyValuePair<string, SessionJsonValue>>(source.Entries)
        {
            new("compactionId", new SessionJsonString(openId)),
        };
        return @event.WithData(data.With("source", new SessionJsonObject(withId)));
    }

    private static SessionFormatEvent AddCompactionId(SessionFormatEvent @event, string compactionId)
    {
        var data = ReleasedV0Keys.Record(@event.Data, $"{@event.Type} {@event.Seq} data");
        if (data.ContainsKey("compactionId"))
        {
            return @event;
        }

        return @event.WithData(data.With("compactionId", new SessionJsonString(compactionId)));
    }

    private SessionFormatEvent NormalizeMessage(SessionFormatEvent @event)
    {
        var data = ReleasedV0Keys.Record(@event.Data, $"{@event.Type} {@event.Seq} data");
        switch (@event.Type)
        {
            case "user/message":
                if (data.ContainsKey("id")
                    || data.ContainsKey("role")
                    || data.ContainsKey("message")
                    || !data.ContainsKey("content")
                    || !data.ContainsKey("source"))
                {
                    return @event;
                }

                var identified = new List<KeyValuePair<string, SessionJsonValue>>(data.Entries)
                {
                    new("id", new SessionJsonString(LegacyMessageId(@event.Seq))),
                    new("role", new SessionJsonString("user")),
                };
                return @event.WithData(new SessionJsonObject(identified));

            case "assistant/message":
            {
                if (data.ContainsKey("message")
                    || !data.ContainsKey("content")
                    || !data.ContainsKey(AssistantSourceKey))
                {
                    return @event;
                }

                var content = data.Get("content")!;
                var eventData = ReleasedV0Js.Without(data, "content");
                var source = ReleasedV0Keys.Record(
                    eventData.Get(AssistantSourceKey),
                    $"assistant/message {@event.Seq} legacy source");
                eventData = ReleasedV0Js.Without(eventData, AssistantSourceKey);
                var entries = new List<KeyValuePair<string, SessionJsonValue>>(eventData.Entries)
                {
                    new("message", ReleasedV0Codecs.Of(
                        ("id", new SessionJsonString(LegacyMessageId(@event.Seq))),
                        ("role", new SessionJsonString("assistant")),
                        ("content", content),
                        ("source", source.With("kind", new SessionJsonString("model"))))),
                };
                return @event.WithData(new SessionJsonObject(entries));
            }

            case "tool/result":
            {
                if (data.ContainsKey("message")
                    || !data.ContainsKey("callId")
                    || !data.ContainsKey("content")
                    || !data.ContainsKey("isError"))
                {
                    return @event;
                }

                if (data.Get("callId") is not SessionJsonString callId
                    || data.Get("isError") is not SessionJsonBoolean isError)
                {
                    return @event;
                }

                var inheritedId = ReplaceStart(@event);
                string? messageId;
                if (inheritedId is null)
                {
                    messageId = LegacyMessageId(@event.Seq);
                }
                else
                {
                    messageId = _state.MessageIds.TryGetValue(inheritedId.Value, out var known) ? known : null;
                }

                if (messageId is null)
                {
                    throw new SessionFormatException(
                        $"tool/result {@event.Seq} replacement cites a message without identity");
                }

                var eventData = ReleasedV0Js.Without(ReleasedV0Js.Without(ReleasedV0Js.Without(data, "callId"), "content"), "isError");
                var entries = new List<KeyValuePair<string, SessionJsonValue>>(eventData.Entries)
                {
                    new("message", ReleasedV0Codecs.Of(
                        ("id", new SessionJsonString(messageId)),
                        ("role", new SessionJsonString("user")),
                        ("content", new SessionJsonArray(
                        [
                            ReleasedV0Codecs.Of(
                                ("type", new SessionJsonString("tool-result")),
                                ("toolCallId", new SessionJsonString(callId.Value)),
                                ("content", data.Get("content")!),
                                ("isError", isError)),
                        ])),
                        ("source", ReleasedV0Codecs.Of(
                            ("kind", new SessionJsonString("tool")),
                            ("callId", new SessionJsonString(callId.Value)))))),
                };
                return @event.WithData(new SessionJsonObject(entries));
            }

            default:
                return @event;
        }
    }

    private void AssertSourceDeliveryMarker(SessionFormatEvent @event)
    {
        if (@event.Type != "session-log-deepseek/delivery-accepted")
        {
            return;
        }

        var data = ReleasedV0Keys.Record(@event.Data, $"{@event.Type} {@event.Seq} data");
        var acceptedValue = data.Get("sessionFormatVersion");
        var acceptedVersionZero = acceptedValue is null or SessionJsonNull
            || (acceptedValue is SessionJsonNumber number && number.Value == 0);
        var inherited = _input.SourceHeader.ParentSession.HasValue
            && @event.Seq < _inheritedEventCount;
        if (acceptedVersionZero
            && !inherited
            && !Equals(data.Get("sessionId"), new SessionJsonString(_input.SourceHeader.Id)))
        {
            throw new SessionFormatException("current-generation delivery marker names the wrong Session");
        }
    }

    private static long? ReplaceStart(SessionFormatEvent @event)
    {
        if (@event.Get("surfaceOp") is not SessionJsonObject operation
            || operation.Get("op") is not SessionJsonString { Value: "replace" })
        {
            return null;
        }

        // 源信封校验只接受非负的安全替换端点，所以这里可以直接取。
        return operation.Get("start") is SessionJsonNumber start ? (long)start.Value : null;
    }

    private static string? EventMessageId(SessionFormatEvent @event)
    {
        var data = ReleasedV0Keys.Record(@event.Data, $"{@event.Type} {@event.Seq} data");
        var message = @event.Type == "user/message"
            ? data
            : data.Get("message") as SessionJsonObject;
        return (message?.Get("id") as SessionJsonString)?.Value;
    }

    private string LegacyMessageId(long seq) => $"legacy-message:{SessionId}:{seq}";

    private SessionFormatException MalformedLegacy(string type, long seq) =>
        new($"session {Quote(SessionId)} contains malformed pre-react-loop {type} at seq {seq}");

    private static string Quote(string value) => SessionJsonText.Render(new SessionJsonString(value));

    /// <summary>上游 <c>['pro', 'venance'].join('')</c>：v0 里那个后来被 <c>message.source</c> 取代的键。</summary>
    private const string AssistantSourceKey = "provenance";
}

/// <summary>一次迁移过程里要跨行复用的三张表（上游 <c>LegacyNormalizationState</c>）。</summary>
internal sealed class LegacyNormalizationState
{
    /// <summary>消息序号 → 补出来的消息 id。替换操作靠它找回被遮住的那条消息。</summary>
    internal Dictionary<long, string> MessageIds { get; } = [];

    /// <summary>策略键 → 重试 id。同一条链上的多次重试共用同一个 id。</summary>
    internal Dictionary<string, string> RetryIds { get; } = new(StringComparer.Ordinal);

    /// <summary>当前打开的压缩事务 id；没有打开的时为空。</summary>
    internal string? CompactionId { get; set; }
}
