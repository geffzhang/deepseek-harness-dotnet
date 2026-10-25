namespace Dsh.Session.Format.V2ToV3;

using System.Collections.Frozen;
using Dsh.Session.Format.V0ToV1;
using Dsh.Session.Format.V1ToV2;

/// <summary>v2 到 v3 的载荷准入与 v3 的规范化载荷校验（上游 <c>payload.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>这里有两套"合格"的标准，方向相反。</b> 迁入侧（<see cref="AssertEvent"/> 传 2）问的是
/// "这条 v2 事件我敢不敢改写"——宁可拒绝也不猜，因为改写要动内容（拆 `header.system`、
/// 重命名 PTC 词表）。迁出侧（<see cref="AssertV3Event"/>）问的是"这条 v3 事件合不合规范"——
/// 它要能当"写出去的最后一关"用，所以对空 `tools`、`surfaceOp` 的字段名、错误结果的形状
/// 都有硬要求。
/// </para>
/// <para>
/// <b>`keys` 的文案是 v3 的，不是 v2 的。</b> 两个都是 `lacks required field` / `has unexpected field`
/// （v2 那本是 `lacks required member`、v1 那本是先查多）——三份不同的已发布诊断，别顺手统一。
/// </para>
/// </remarks>
public static class V3Payload
{
    /// <summary>能出现在"表面"上的事件类型；v3 把 <c>system/message</c> 加了进来。</summary>
    public static readonly FrozenSet<string> SurfaceTypes = new[]
    {
        "system/message", "user/message", "assistant/message", "tool/result",
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenSet<string> SourceKinds = new[]
    {
        "user", "plugin", "model", "tool", "agent-instructions", "session-reference", "team-message",
        "goal", "skill-invocation", "skill-catalog", "coordinator", "subagent-report", "subagent-settled",
        "webhook", "agent-message",
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenSet<string> ContentKinds = new[]
    {
        "text", "reasoning", "image", "file", "tool-call", "tool-result",
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly string[] EventRequired = ["type", "seq", "time", "data"];
    private static readonly string[] SurfaceOptional = ["ignorable", "sourceEventSeqs", "surfaceOp"];
    private static readonly string[] LogOptional = ["ignorable"];

    /// <summary>要求一个 JSON 对象（上游 <c>record</c>）。</summary>
    /// <param name="value">候选值。</param>
    /// <param name="label">诊断主语。</param>
    /// <returns>这个对象。</returns>
    /// <exception cref="SessionFormatException">不是对象。</exception>
    public static SessionJsonObject Record(SessionJsonValue? value, string label) =>
        value as SessionJsonObject ?? throw new SessionFormatException(label + " must be an object");

    /// <summary>名单校验：<b>先查少、再查多</b>（与 v2 同向，与 v1 相反）。</summary>
    /// <param name="value">候选对象。</param>
    /// <param name="required">必须存在的成员。</param>
    /// <param name="optional">额外允许的成员。</param>
    /// <param name="label">诊断主语。</param>
    /// <exception cref="SessionFormatException">少成员或多成员。</exception>
    public static void Keys(
        SessionJsonObject value,
        IReadOnlyList<string> required,
        IReadOnlyList<string> optional,
        string label)
    {
        ArgumentNullException.ThrowIfNull(value);
        foreach (var key in required)
        {
            if (!value.ContainsKey(key))
            {
                throw new SessionFormatException(label + " lacks required field " + key);
            }
        }

        foreach (var (key, _) in value.Entries)
        {
            if (!required.Contains(key, StringComparer.Ordinal) && !optional.Contains(key, StringComparer.Ordinal))
            {
                throw new SessionFormatException(label + " has unexpected field " + key);
            }
        }
    }

    /// <summary>按"迁入"或"迁出"那一代的口径校验一条事件。</summary>
    /// <param name="event">逻辑事件。</param>
    /// <param name="version">2 表示迁入侧，3 表示迁出侧。</param>
    /// <exception cref="SessionFormatException">形状或载荷不自洽。</exception>
    /// <exception cref="SessionFormatUnsupportedMigrationException">出现了不敢改写的形状。</exception>
    public static void AssertEvent(SessionFormatEvent @event, long version)
    {
        ArgumentNullException.ThrowIfNull(@event);
        if (version == 3)
        {
            AssertV3Event(@event);
            return;
        }

        var feedback = @event.Type is "feedback/message-put" or "feedback/message-delete";
        var admitted = ReleasedV2EventDispositions.All.TryGetValue(@event.Type, out var disposition)
            ? disposition
            : null;
        if (admitted is null && !feedback)
        {
            // 未知类型不许"当作不透明穿过去"：v3 要改内容（拆 header.system、改词表），
            // 一条读不懂的事件可能正是那些要改的东西。
            throw new SessionFormatUnsupportedMigrationException(
                "format v2 to v3 cannot safely transform unclassified event " + @event.Type);
        }

        var surface = SurfaceTypes.Contains(@event.Type);
        Keys(@event, EventRequired, surface ? SurfaceOptional : LogOptional, @event.Type);
        SessionFormatJson.Count(SessionJsonNumber.Of(@event.Seq), "event seq");
        SessionFormatJson.SafeInteger(SessionJsonNumber.Of(@event.Time), "event time");
        if (@event.Get("ignorable") is not null && @event.Get("ignorable") is not SessionJsonBoolean { Value: true })
        {
            throw new SessionFormatException("ignorable must be true");
        }

        if (surface)
        {
            ReleasedV0Validation.AssertReleasedSurfaceMetadata(
                @event, @event.Seq, @event.Type, allowEmptyAssistantSources: false);
            if (@event.Get("surfaceOp") is null)
            {
                throw new SessionFormatException(@event.Type + " requires surfaceOp");
            }
        }

        var data = Record(@event.Data, @event.Type + " data");
        if (feedback)
        {
            AssertFeedback(@event.Type, data);
            return;
        }

        Keys(data, admitted!.Required, admitted.Optional, @event.Type + " data");
        AssertOwnedContent(@event, data);
        // v0 那本语义分派没有 `assistant/attempt` 这个类型（它是 v2 才引进来的）。
        if (@event.Type != "assistant/attempt")
        {
            ReleasedV0PayloadValidation.AssertReleasedPayloadSemantics(@event, version);
        }

        if (@event.Type is "assistant/message" or "assistant/attempt")
        {
            foreach (var coordinate in (string[])["turn", "step"])
            {
                if (SessionFormatJson.Count(data.Get(coordinate), coordinate) == 0)
                {
                    throw new SessionFormatException(coordinate + " must be positive");
                }
            }
        }

        if (@event.Type == "session/end-seed"
            && data.Get("inherited") is not null
            && data.Get("inherited") is not SessionJsonBoolean { Value: true })
        {
            throw new SessionFormatException("session/end-seed inherited must be true");
        }

        // 来源分类只管 Harness 的消息，不管团队投递信封。
        if (@event.Type == "user/message")
        {
            AssertSource(data);
        }

        if (@event.Type is "assistant/message" or "tool/result")
        {
            AssertSource(Record(data.Get("message"), "message"));
        }

        if (@event.Type == "tool/result"
            && data.Get("error") is SessionJsonObject error
            && (error.Get("code") as SessionJsonString)?.Value == "TOOL_NOT_STARTED")
        {
            var message = Record(data.Get("message"), "tool result message");
            var source = Record(message.Get("source"), "tool result source");
            if (!IsRepairIdentity(message.Get("id"), source.Get("callId")))
            {
                throw new SessionFormatException("TOOL_NOT_STARTED repair requires its canonical historical message id");
            }
        }

        if (@event.Type is "agent/inbox/spliced" or "session/title-llm-request")
        {
            var key = @event.Type == "agent/inbox/spliced" ? "inserted" : "messages";
            foreach (var message in ContentArray(data.Get(key), @event.Type + " data " + key))
            {
                AssertSource(Record(message, @event.Type + " data " + key + " member"));
            }
        }
    }

    /// <summary>认"消息 id 是修复工具结果的规范历史形态"（上游 <c>isRepairIdentity</c>）。</summary>
    /// <param name="id">持久消息标识。</param>
    /// <param name="callId">被广告的工具标识。</param>
    /// <returns>是否是规范修复形态。</returns>
    /// <remarks>
    /// 判的是**形态**，不是"当前这一代算出来的值"：历史日志里的后缀是当年的序号，
    /// 按今天的坐标去重算会把合法的旧日志判成坏的。
    /// </remarks>
    public static bool IsRepairIdentity(SessionJsonValue? id, SessionJsonValue? callId)
    {
        if (callId is not SessionJsonString { Value: var call })
        {
            return false;
        }

        var prefix = "interrupted-tool-result-" + call + "-";
        if (id is not SessionJsonString { Value: var text } || !text.StartsWith(prefix, StringComparison.Ordinal))
        {
            return false;
        }

        return TryParseCanonicalSuffix(text[prefix.Length..]);
    }

    private static bool TryParseCanonicalSuffix(string suffix)
    {
        if (suffix.Length == 0 || (suffix.Length > 1 && suffix[0] == '0'))
        {
            return false;
        }

        foreach (var character in suffix)
        {
            if (character is < '0' or > '9')
            {
                return false;
            }
        }

        return long.TryParse(suffix, out var value) && value <= SessionFormatJson.MaxSafeInteger;
    }

    /// <summary>v3 的逐事件规范化校验（上游 <c>assertV3Event</c>）。</summary>
    /// <param name="event">解码出来的逻辑事件。</param>
    /// <param name="knownEventTypes">已安装的额外事件类型。</param>
    /// <exception cref="SessionFormatException">不合法。</exception>
    /// <remarks>
    /// <b>未知类型在 v3 里是"不透明"而不是"不认识"。</b> 只要信封合规就放过去，
    /// 由认识它的那一层去解释——这一条与迁入侧的"未知一律拒绝"是两件事，别混。
    /// 两个已经退役的 PTC 词（<c>tool/code-dispatch*</c>）例外：它们**必须**带 `ignorable`。
    /// </remarks>
    public static void AssertV3Event(SessionFormatEvent @event, IReadOnlySet<string>? knownEventTypes = null)
    {
        ArgumentNullException.ThrowIfNull(@event);
        var subject = $"format v3 {@event.Type} at seq {@event.Seq}";
        var obsolete = @event.Type is "tool/code-dispatch-start" or "tool/code-dispatch";
        var known = !obsolete
            && (SurfaceTypes.Contains(@event.Type)
                || ReleasedV2EventDispositions.All.ContainsKey(@event.Type)
                || @event.Type is "tool/ptc-dispatch-start" or "tool/ptc-dispatch"
                || @event.Type is "feedback/message-put" or "feedback/message-delete"
                || knownEventTypes?.Contains(@event.Type) == true);
        var opaque = !known;
        Keys(
            @event,
            EventRequired,
            SurfaceTypes.Contains(@event.Type) || opaque ? SurfaceOptional : LogOptional,
            subject);
        SessionFormatJson.Count(SessionJsonNumber.Of(@event.Seq), subject + " seq");
        SessionFormatJson.SafeInteger(SessionJsonNumber.Of(@event.Time), subject + " time");
        if (@event.Get("ignorable") is not null && @event.Get("ignorable") is not SessionJsonBoolean { Value: true })
        {
            throw new SessionFormatException(subject + " ignorable must be true when present");
        }

        if (SurfaceTypes.Contains(@event.Type))
        {
            AssertSurfaceOperation(@event, subject);
        }

        AssertV3StructuralRow(@event);
        AssertCanonicalPayload(@event);
    }

    private static void AssertSurfaceOperation(SessionFormatEvent @event, string subject)
    {
        var operation = @event.Get("surfaceOp");
        if (operation is null)
        {
            throw new SessionFormatException(subject + " requires a surfaceOp marker");
        }

        if (operation is not SessionJsonString { Value: "append" })
        {
            var replace = Record(operation, subject + " surfaceOp");
            // `op/startSeq/endSeq` 三件齐全且不能多——v3 把 v2 的 `start/end` 改了名，
            // 留着旧名字的日志要在这一层被挡住，否则下游会按"没有替换"处理。
            if (replace.Entries.Count != 3
                || (replace.Get("op") as SessionJsonString)?.Value != "replace"
                || !replace.ContainsKey("startSeq")
                || !replace.ContainsKey("endSeq"))
            {
                throw new SessionFormatException(subject + " requires exact replace fields op/startSeq/endSeq");
            }

            foreach (var key in (string[])["startSeq", "endSeq"])
            {
                if (SessionFormatJson.Count(replace.Get(key), subject + " surfaceOp " + key) >= @event.Seq)
                {
                    throw new SessionFormatException(subject + " replacement endpoints must reference earlier events");
                }
            }
        }

        var sources = @event.Get("sourceEventSeqs");
        if (@event.Type == "assistant/message" && sources is not null)
        {
            throw new SessionFormatException(subject + " embeds its stream and cannot carry sourceEventSeqs");
        }

        if (sources is null)
        {
            return;
        }

        if (sources is not SessionJsonArray array || array.Items.Count == 0)
        {
            throw new SessionFormatException(subject + " sourceEventSeqs must be a non-empty array");
        }

        var seen = new HashSet<long>();
        foreach (var source in array.Items)
        {
            var seq = SessionFormatJson.Count(source, subject + " sourceEventSeqs member");
            if (seq >= @event.Seq || !seen.Add(seq))
            {
                throw new SessionFormatException(subject + " sourceEventSeqs must be unique earlier seqs");
            }
        }
    }

    /// <summary>拒绝 v3 结构性违规（即使那一行正处在可恢复的尾部失败之后）。</summary>
    /// <param name="value">原始物理行或逻辑事件。</param>
    /// <exception cref="SessionFormatUnsupportedMigrationException">出现了已退役的字段。</exception>
    public static void AssertV3StructuralRow(SessionJsonValue? value)
    {
        if (value is not SessionJsonObject row)
        {
            return;
        }

        var type = (row.Get("type") as SessionJsonString)?.Value;
        if (type == "request/header")
        {
            var data = Record(row.Get("data"), "request/header data");
            if (Record(data.Get("header"), "request header").ContainsKey("system"))
            {
                throw new SessionFormatUnsupportedMigrationException(
                    "format v3 request/header rejects retired header.system");
            }
        }
        else if (type == "system/message")
        {
            var data = Record(row.Get("data"), "system/message data");
            AssertSystem(data);
        }
    }

    private static void AssertSystem(SessionJsonObject data)
    {
        Keys(data, ["turn", "step", "message"], [], "system/message data");
        foreach (var coordinate in (string[])["turn", "step"])
        {
            if (SessionFormatJson.Count(data.Get(coordinate), coordinate) == 0)
            {
                throw new SessionFormatException(coordinate + " must be positive");
            }
        }

        var message = Record(data.Get("message"), "system message");
        Keys(message, ["id", "role", "source", "content"], [], "system message");
        if (message.Get("id") is not SessionJsonString { Value.Length: > 0 }
            || (message.Get("role") as SessionJsonString)?.Value != "system")
        {
            throw new SessionFormatException("system message requires an id and system role");
        }

        var source = Record(message.Get("source"), "system source");
        if ((source.Get("kind") as SessionJsonString)?.Value != "plugin"
            || source.Get("plugin") is not SessionJsonString { Value.Length: > 0 })
        {
            throw new SessionFormatException("system message requires plugin source");
        }

        // 复用 v0 那本"消息内容"的字段规则：把系统消息投影成一条用户消息再判，
        // 除了 role 之外两者形状相同。
        ReleasedV0PayloadValidation.AssertReleasedPayloadSemantics(
            new SessionFormatEvent(
            [
                new("type", new SessionJsonString("user/message")),
                new("seq", SessionJsonNumber.Of(0)),
                new("time", SessionJsonNumber.Of(0)),
                new("data", message.With("role", new SessionJsonString("user"))),
            ]),
            3);
    }

    private static void AssertFeedback(string type, SessionJsonObject data)
    {
        Keys(
            data,
            type == "feedback/message-put" ? ["sessionId", "item"] : ["sessionId", "messageId"],
            [],
            type);
        if (data.Get("sessionId") is not SessionJsonString)
        {
            throw new SessionFormatException("feedback sessionId must be a string");
        }

        if (type == "feedback/message-delete")
        {
            if (data.Get("messageId") is not SessionJsonString)
            {
                throw new SessionFormatException("feedback messageId must be a string");
            }

            return;
        }

        var item = Record(data.Get("item"), "feedback item");
        Keys(item, ["messageId", "rating", "version", "createdAt", "updatedAt"], ["note"], "feedback item");
        foreach (var key in (string[])["messageId", "version"])
        {
            if (item.Get(key) is not SessionJsonString)
            {
                throw new SessionFormatException("feedback " + key + " must be a string");
            }
        }

        if (item.Get("rating") is not SessionJsonString { Value: "positive" or "negative" })
        {
            throw new SessionFormatException("invalid feedback rating");
        }

        if (item.Get("note") is not null and not SessionJsonString)
        {
            throw new SessionFormatException("feedback note must be a string");
        }

        SessionFormatJson.Count(item.Get("createdAt"), "feedback createdAt");
        SessionFormatJson.Count(item.Get("updatedAt"), "feedback updatedAt");
    }

    private static void AssertSource(SessionJsonObject message)
    {
        var source = Record(message.Get("source"), "message source");
        if (source.Get("kind") is not SessionJsonString { Value: var kind } || !SourceKinds.Contains(kind))
        {
            throw new SessionFormatUnsupportedMigrationException("cannot safely transform unclassified message source");
        }

        if (kind != "agent-message")
        {
            return;
        }

        Keys(source, ["kind", "form", "senderSessionId"], [], "agent-message source");
        if ((source.Get("form") as SessionJsonString)?.Value != "relay"
            || source.Get("senderSessionId") is not SessionJsonString { Value.Length: > 0 })
        {
            throw new SessionFormatException("agent-message source requires relay form and senderSessionId");
        }
    }

    private static List<SessionJsonValue> ContentArray(SessionJsonValue? value, string label) =>
        value is SessionJsonArray array
            ? array.Items.ToList()
            : throw new SessionFormatException(label + ": content must be an array");

    private static void AssertOwnedContent(SessionFormatEvent @event, SessionJsonObject data)
    {
        var label = "format v2 " + @event.Type + " at seq " + @event.Seq + " data";
        switch (@event.Type)
        {
            case "user/message":
            case "tool/code-dispatch":
                AssertContentKinds(data.Get("content"), label + ".content");
                break;
            case "assistant/message":
            case "tool/result":
            case "team/message/queued":
                AssertContentKinds(
                    Record(data.Get("message"), label + ".message").Get("content"),
                    label + ".message.content");
                break;
            case "agent/inbox/spliced":
            case "session/title-llm-request":
            {
                var field = @event.Type == "agent/inbox/spliced" ? "inserted" : "messages";
                var messages = ContentArray(data.Get(field), label + "." + field);
                for (var index = 0; index < messages.Count; index++)
                {
                    var path = label + "." + field + "[" + index + "]";
                    AssertContentKinds(Record(messages[index], path).Get("content"), path + ".content");
                }

                break;
            }

            case "compaction/summary":
                AssertContentKinds(data.Get("summary"), label + ".summary");
                if (data.Get("rawOutput") is not null)
                {
                    AssertContentKinds(data.Get("rawOutput"), label + ".rawOutput");
                }

                break;
        }

        if (@event.Type is not ("assistant/message" or "assistant/attempt"))
        {
            return;
        }

        var stream = ContentArray(data.Get("stream"), label + ".stream");
        for (var index = 0; index < stream.Count; index++)
        {
            var path = label + ".stream[" + index + "]";
            var entry = Record(stream[index], path);
            // 只有原文 chunk 带块；压缩的 delta 与其它 chunk 载荷保持不透明。
            if ((entry.Get("type") as SessionJsonString)?.Value != "chunk")
            {
                continue;
            }

            var chunk = Record(entry.Get("chunk"), path + ".chunk");
            switch ((chunk.Get("type") as SessionJsonString)?.Value)
            {
                case "block-end":
                    AssertContentBlock(chunk.Get("block"), path + ".chunk.block");
                    break;
                case "block-start":
                    AssertContentKind(chunk.Get("blockType"), path + ".chunk.blockType");
                    break;
            }
        }
    }

    private static void AssertContentKind(SessionJsonValue? kind, string label)
    {
        if (kind is not SessionJsonString { Value: var value } || !ContentKinds.Contains(value))
        {
            throw new SessionFormatUnsupportedMigrationException(
                label + ": cannot safely transform unclassified message content kind "
                + ReleasedV0Js.JsonString(kind ?? SessionJsonNull.Instance));
        }
    }

    private static void AssertContentKinds(SessionJsonValue? content, string label)
    {
        var blocks = ContentArray(content, label);
        for (var index = 0; index < blocks.Count; index++)
        {
            AssertContentBlock(blocks[index], label + "[" + index + "]");
        }
    }

    private static void AssertContentBlock(SessionJsonValue? value, string label)
    {
        var block = Record(value, label);
        AssertContentKind(block.Get("type"), label);
        if ((block.Get("type") as SessionJsonString)?.Value == "tool-result")
        {
            if (block.Get("content") is not SessionJsonArray)
            {
                throw new SessionFormatException(
                    label + ".content: invalid message content kind \"tool-result\": content must be an array");
            }

            AssertContentKinds(block.Get("content"), label + ".content");
        }

        if ((block.Get("type") as SessionJsonString)?.Value == "file")
        {
            Keys(block, ["type", "attachment"], [], label + " kind \"file\"");
            var attachment = Record(block.Get("attachment"), label + " kind \"file\" attachment");
            Keys(attachment, ["attachmentId", "name", "bytes"], [], label + " kind \"file\" attachment");
            if (attachment.Get("attachmentId") is not SessionJsonString { Value.Length: > 0 }
                || attachment.Get("name") is not SessionJsonString)
            {
                throw new SessionFormatException(
                    label + " kind \"file\": file attachment requires attachmentId and name");
            }

            SessionFormatJson.Count(attachment.Get("bytes"), label + " kind \"file\" attachment bytes");
            return;
        }

        // 复用 v0 的字段规则，但**不再递归** `tool-result` 的子块，也不解释不透明 JSON。
        var leaf = (block.Get("type") as SessionJsonString)?.Value == "tool-result"
            ? block.With("content", new SessionJsonArray([]))
            : block;
        var probe = new SessionFormatEvent(
        [
            new("type", new SessionJsonString("user/message")),
            new("seq", SessionJsonNumber.Of(0)),
            new("time", SessionJsonNumber.Of(0)),
            new("data", new SessionJsonObject(
            [
                new("id", new SessionJsonString("content-admission")),
                new("role", new SessionJsonString("user")),
                new("source", new SessionJsonObject([new("kind", new SessionJsonString("user"))])),
                new("content", new SessionJsonArray([leaf])),
            ])),
        ]);
        try
        {
            ReleasedV0PayloadValidation.AssertReleasedPayloadSemantics(probe, 2);
        }
        catch (SessionFormatException failure)
        {
            // 上游这里 `String(error)` 会带上 `SessionFormatError: ` 前缀；本仓只带消息体。
            // 诊断差别记在 `C134`，不改变判定。
            throw new SessionFormatException(
                label + ": invalid message content kind "
                + ReleasedV0Js.JsonString(block.Get("type") ?? SessionJsonNull.Instance)
                + ": " + failure.Message);
        }
    }

    private static void AssertCanonicalPayload(SessionFormatEvent @event)
    {
        var subject = $"format v3 {@event.Type} at seq {@event.Seq}";
        if (@event.Type == "request/header")
        {
            var data = Record(@event.Data, subject + " data");
            var header = Record(data.Get("header"), subject + " header");
            if (header.Get("tools") is SessionJsonArray { Items.Count: 0 }
                || header.Get("adapterDefaults") is SessionJsonObject { Entries.Count: 0 })
            {
                throw new SessionFormatException(subject + " empty optional header fields must be omitted");
            }
        }

        if (@event.Type != "tool/result")
        {
            return;
        }

        var result = Record(@event.Data, subject + " data");
        if (result.Get("error") is null)
        {
            return;
        }

        var message = Record(result.Get("message"), subject + " message");
        var content = message.Get("content");
        if (content is not SessionJsonArray { Items.Count: 1 } blocks
            || blocks.Items[0] is not SessionJsonObject block
            || (block.Get("type") as SessionJsonString)?.Value != "tool-result"
            || block.Get("isError") is not SessionJsonBoolean { Value: true })
        {
            throw new SessionFormatException(subject + " carries error metadata for a non-error tool result");
        }
    }

    /// <summary>把"结构改写过"的事件规范化，但不改它的目标坐标。</summary>
    /// <param name="event">已用目标坐标与替换后的名字改写的事件。</param>
    /// <returns>v3 形状的事件。</returns>
    /// <exception cref="SessionFormatException">规范化不了。</exception>
    /// <remarks>
    /// <b>这一层同时负责 v2→v3 的两处换名：</b> `surfaceOp` 的 `start/end` → `startSeq/endSeq`，
    /// 以及丢掉 `request/header` 里空的 `tools` / `adapterDefaults`（v3 用"缺席"表示"没有"，
    /// 空数组与空对象是两种不同的谎话）。改完立刻按 v3 判一遍——所以它是"改写即校验"。
    /// </remarks>
    public static SessionFormatEvent CanonicalizeTransformedEvent(SessionFormatEvent @event)
    {
        ArgumentNullException.ThrowIfNull(@event);
        var target = @event;
        var operation = @event.Get("surfaceOp");
        if (operation is not null && operation is not SessionJsonString { Value: "append" })
        {
            var replace = Record(operation, $"format v2 {@event.Type} at seq {@event.Seq} surfaceOp");
            if (replace.Entries.Count != 3
                || (replace.Get("op") as SessionJsonString)?.Value != "replace"
                || !replace.ContainsKey("start")
                || !replace.ContainsKey("end"))
            {
                throw new SessionFormatException(
                    $"format v2 {@event.Type} at seq {@event.Seq} requires exact replace fields op/start/end");
            }

            target = @event.With("surfaceOp", new SessionJsonObject(
            [
                new("op", new SessionJsonString("replace")),
                new("startSeq", SessionJsonNumber.Of(SessionFormatJson.Count(
                    replace.Get("start"), $"format v2 {@event.Type} at seq {@event.Seq} replace start"))),
                new("endSeq", SessionJsonNumber.Of(SessionFormatJson.Count(
                    replace.Get("end"), $"format v2 {@event.Type} at seq {@event.Seq} replace end"))),
            ]));
        }

        if (@event.Type == "request/header")
        {
            var data = Record(@event.Data, $"format v2 request/header at seq {@event.Seq} data");
            var header = Record(data.Get("header"), $"format v2 request/header at seq {@event.Seq} header");
            var empty = header.Entries
                .Where(entry => (entry.Key == "tools" && entry.Value is SessionJsonArray { Items.Count: 0 })
                    || (entry.Key == "adapterDefaults" && entry.Value is SessionJsonObject { Entries.Count: 0 }))
                .Select(entry => entry.Key)
                .ToHashSet(StringComparer.Ordinal);
            if (empty.Count > 0)
            {
                target = target.WithData(data.With(
                    "header",
                    new SessionJsonObject([.. header.Entries.Where(entry => !empty.Contains(entry.Key))])));
            }
        }

        AssertV3Event(target);
        return target;
    }
}
