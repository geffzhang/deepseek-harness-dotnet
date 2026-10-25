namespace Dsh.Session.Format.V2ToV3;

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Dsh.Cosmokit;
using Dsh.Session.Format;
using Dsh.Session.Format.V0ToV1;
using Dsh.Session.Format.V1ToV2;

/// <summary>v2 → v3：把系统提示词提升成表面事件，并把 PTC 词表换成新名字（上游 <c>migration.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>这一代新增的是"一条 v2 里没有的事件"。</b> v2 把系统提示词塞在
/// <c>request/header.data.header.system</c> 里——它是一份请求的快照，不是一条会话事件，
/// 所以模型看不到"提示词换过"。v3 把每次变化提成一条 <c>system/message</c> 表面事件，
/// 并把它固定在"受保护的头"这个位置上。
/// </para>
/// <para>
/// <b>于是它和前面两条边的性质不同：</b> v0→v1 恒等，v1→v2 合并（条数变少），
/// v2→v3 **插入**（条数变多）。插入的事件要拿一个目标序号，但**不占映射表的一格**
/// ——映射表是按源序号索引的，格数必须恒等于源事件条数。
/// </para>
/// <para>
/// <b>生成的 id 是确定性的：</b> `sha256(JSON.stringify([name, sessionId, anchorSeq, anchorType]))`。
/// 同一个源迁移多少次都得到同一个 id，否则"迁移后重新迁移"会漂。
/// </para>
/// </remarks>
public sealed class SessionFormatV2ToV3Migration : ISessionFormatMigration
{
    /// <summary>这条边的名字。</summary>
    public const string MigrationName = "@deepseek-ai/dsh-session-format-v2-to-v3";

    /// <inheritdoc />
    public string Name => MigrationName;

    /// <inheritdoc />
    public long FromVersion => 2;

    /// <inheritdoc />
    public long ToVersion => 3;

    /// <summary>唯一的一条边。</summary>
    public static SessionFormatV2ToV3Migration Instance { get; } = new();

    /// <inheritdoc />
    public SessionFormatHeader MigrateHeader(SessionFormatHeader header)
    {
        ArgumentNullException.ThrowIfNull(header);
        ReleasedV2Validation.AssertReleasedV2Header(header);
        var target = header.WithVersion(3);
        return (header.Get("agentPreset") as SessionJsonString)?.Value == "code"
            ? target.With("agentPreset", new SessionJsonString("ptc"))
            : target;
    }

    /// <inheritdoc />
    public ISessionFormatMigrationStage CreateStage(SessionFormatMigrationStageInput input) =>
        new ReleasedV2ToV3Stage(input);

    /// <inheritdoc />
    public void ValidateTargetHeader(SessionFormatHeader header) =>
        ReleasedV3Validation.AssertReleasedV3Header(header);
}

/// <summary>v2→v3 的正文阶段（上游 <c>ReleasedV2ToV3Stage</c>）。</summary>
internal sealed class ReleasedV2ToV3Stage : ISessionFormatMigrationStage
{
    private readonly SessionFormatMigrationStageInput _input;
    private readonly List<long> _mapping = [];
    private readonly HashSet<string> _originalIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _generatedIds = new(StringComparer.Ordinal);
    private long _targetSeq;
    private long? _sourceCut;
    private long? _targetCut;
    private long? _lastForeignDeliverySeq;
    private (long Turn, long Step)? _step;
    private long? _head;
    private string _prompt = string.Empty;

    internal ReleasedV2ToV3Stage(SessionFormatMigrationStageInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        ReleasedV2Validation.AssertReleasedV2Header(input.SourceHeader);
        _input = input;
        if (input.SourceHeader.Get("isSeeded") is SessionJsonBoolean { Value: false })
        {
            _sourceCut = 0;
            _targetCut = 0;
            HeaderInheritedEventCount = Optional<long>.Of(0);
        }
        else
        {
            HeaderInheritedEventCount = Optional<long>.Unset;
        }
    }

    /// <inheritdoc />
    /// <remarks>未播种时能在读正文之前就确定（0）；播种时必须读到那条标记——所以是可选项而不是常量。</remarks>
    public Optional<long> HeaderInheritedEventCount { get; }

    /// <inheritdoc />
    public void TransformEvent(SessionFormatEvent @event, ISessionFormatMigrationContext context)
    {
        ArgumentNullException.ThrowIfNull(@event);
        ArgumentNullException.ThrowIfNull(context);
        if (@event.Seq != _mapping.Count)
        {
            throw new SessionFormatException("format v2 source events must be dense");
        }

        V3Payload.AssertEvent(@event, 2);
        ObserveMessageIds(@event);
        var source = @event;
        var data = V3Payload.Record(@event.Data, @event.Type);
        if (@event.Type == "request/header")
        {
            var header = V3Payload.Record(data.Get("header"), "request header");
            var prompt = (header.Get("system") as SessionJsonString)?.Value ?? string.Empty;
            if (!string.Equals(prompt, _prompt, StringComparison.Ordinal))
            {
                EmitSystem(prompt, @event, context);
            }

            source = @event.WithData(data.With("header", Drop(header, "system")));
        }

        if (V3Payload.SurfaceTypes.Contains(@event.Type) && _head is null)
        {
            throw new SessionFormatUnsupportedMigrationException(
                "format v2 surface before first step cannot acquire a system head without changing chronology");
        }

        if (@event.Type == "session/end-seed" && data.Get("inherited") is SessionJsonBoolean { Value: true })
        {
            if (!IsSeeded)
            {
                throw new SessionFormatException("format v2 unseeded Session contains an inherited end-seed marker");
            }

            _sourceCut = @event.Seq;
            _targetCut = _targetSeq;
        }

        if (@event.Type == "session-log-deepseek/delivery-accepted")
        {
            if (data.Get("sessionFormatVersion") is SessionJsonNumber { Value: 3 })
            {
                throw new SessionFormatException("format v2 delivery marker claims target format v3");
            }

            if (data.Get("sessionFormatVersion") is SessionJsonNumber { Value: 2 }
                && !Equals(data.Get("sessionId"), new SessionJsonString(_input.SourceHeader.Id)))
            {
                _lastForeignDeliverySeq = @event.Seq;
            }
        }

        var target = V3References.RemapEvent(source, _targetSeq, _mapping);
        _mapping.Add(_targetSeq++);
        context.EmitEvent(V3Payload.CanonicalizeTransformedEvent(RenamePtcEvent(target)));
        if (@event.Type == "step/start")
        {
            _step = (
                SessionFormatJson.Count(data.Get("turn"), "step/start turn"),
                SessionFormatJson.Count(data.Get("step"), "step/start step"));
            if (_head is null)
            {
                EmitSystem(string.Empty, @event, context);
            }
        }
        else if (@event.Type is "step/end" or "turn/end")
        {
            _step = null;
        }
    }

    /// <inheritdoc />
    public void TransformRun(ISessionFormatEventRun run, ISessionFormatMigrationContext context)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(context);
        foreach (var @event in run.Expand())
        {
            TransformEvent(@event, context);
        }
    }

    /// <inheritdoc />
    public long Finish(ISessionFormatMigrationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var cut = SessionFormatJson.Count(
            _sourceCut is null ? null : SessionJsonNumber.Of(_sourceCut.Value),
            "format v2 inherited end-seed marker");
        if (_input.SourceInheritedEventCount.HasValue && _input.SourceInheritedEventCount.Value != cut)
        {
            throw new SessionFormatException("format v2 inherited end-seed marker disagrees with its source cut");
        }

        if (_lastForeignDeliverySeq is not null
            && (!_input.SourceHeader.ParentSession.HasValue || _lastForeignDeliverySeq >= cut))
        {
            throw new SessionFormatException("current-generation delivery marker names the wrong Session");
        }

        return SessionFormatJson.Count(
            _targetCut is null ? null : SessionJsonNumber.Of(_targetCut.Value),
            "format v3 inherited event count");
    }

    private bool IsSeeded => _input.SourceHeader.Get("isSeeded") is SessionJsonBoolean { Value: true };

    private void ObserveMessageIds(SessionFormatEvent @event)
    {
        var data = V3Payload.Record(@event.Data, @event.Type);
        IEnumerable<SessionJsonValue> messages = @event.Type switch
        {
            "user/message" => [data],
            "assistant/message" or "tool/result" => [V3Payload.Record(data.Get("message"), "message")],
            "agent/inbox/spliced" => data.Get("inserted") is SessionJsonArray inserted ? inserted.Items : [],
            "session/title-llm-request" => data.Get("messages") is SessionJsonArray requests ? requests.Items : [],
            _ => [],
        };

        // assertEvent 已经把每条自有消息判过一遍，这里只记身份。
        foreach (var message in messages)
        {
            var id = ((SessionJsonString)V3Payload.Record(message, "message").Get("id")!).Value;
            if (_generatedIds.Contains(id))
            {
                throw new SessionFormatUnsupportedMigrationException(
                    "source message id collides with a generated system message id");
            }

            _originalIds.Add(id);
        }
    }

    private void EmitSystem(string prompt, SessionFormatEvent anchor, ISessionFormatMigrationContext context)
    {
        if (_step is null)
        {
            throw new SessionFormatUnsupportedMigrationException(
                "format v2 changed request prompt outside an open step cannot retain source chronology");
        }

        var identity = "["
            + ReleasedV0Js.JsonString(new SessionJsonString("session-format-v2-to-v3")) + ","
            + ReleasedV0Js.JsonString(new SessionJsonString(_input.SourceHeader.Id)) + ","
            + anchor.Seq.ToString(CultureInfo.InvariantCulture) + ","
            + ReleasedV0Js.JsonString(new SessionJsonString(anchor.Type)) + "]";
        var id = "v2-to-v3-system-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        if (_originalIds.Contains(id) || _generatedIds.Contains(id))
        {
            throw new SessionFormatUnsupportedMigrationException(
                "generated system message id collides with an existing message id");
        }

        _generatedIds.Add(id);
        var seq = _targetSeq++;
        var message = new SessionJsonObject(
        [
            new("id", new SessionJsonString(id)),
            new("role", new SessionJsonString("system")),
            new("source", new SessionJsonObject(
            [
                new("kind", new SessionJsonString("plugin")),
                new("plugin", new SessionJsonString("@deepseek-ai/dsh-system-prompt")),
            ])),
            new("content", prompt.Length == 0
                ? new SessionJsonArray([])
                : new SessionJsonArray(
                [
                    new SessionJsonObject(
                    [
                        new("type", new SessionJsonString("text")),
                        new("text", new SessionJsonString(prompt)),
                    ]),
                ])),
        ]);
        var entries = new List<KeyValuePair<string, SessionJsonValue>>
        {
            new("type", new SessionJsonString("system/message")),
            new("seq", SessionJsonNumber.Of(seq)),
            new("time", SessionJsonNumber.Of(anchor.Time)),
            new("data", new SessionJsonObject(
            [
                new("turn", SessionJsonNumber.Of(_step.Value.Turn)),
                new("step", SessionJsonNumber.Of(_step.Value.Step)),
                new("message", message),
            ])),
        };
        if (_head is null)
        {
            entries.Add(new("surfaceOp", new SessionJsonString("append")));
        }
        else
        {
            entries.Add(new("surfaceOp", new SessionJsonObject(
            [
                new("op", new SessionJsonString("replace")),
                new("start", SessionJsonNumber.Of(_head.Value)),
                new("end", SessionJsonNumber.Of(_head.Value)),
            ])));
            entries.Add(new("sourceEventSeqs", new SessionJsonArray([SessionJsonNumber.Of(_head.Value)])));
        }

        context.EmitEvent(V3Payload.CanonicalizeTransformedEvent(new SessionFormatEvent(entries)));
        _head = seq;
        _prompt = prompt;
    }

    /// <summary>改 PTC 那一套名字（上游 <c>renamePtcEvent</c>）。</summary>
    /// <param name="event">已准入的源事件。</param>
    /// <returns>改名之后的事件。</returns>
    /// <remarks>
    /// <b>只改"插件归属槽"，不改内容。</b> 工具参数、消息 id、正文里的字都不是归属槽——
    /// 在它们上面做字符串替换会把用户数据改坏。
    /// </remarks>
    private static SessionFormatEvent RenamePtcEvent(SessionFormatEvent @event)
    {
        switch (@event.Type)
        {
            case "agent-preset/selected":
            {
                var data = V3Payload.Record(@event.Data, @event.Type);
                return (data.Get("agentPreset") as SessionJsonString)?.Value == "code"
                    ? @event.WithData(data.With("agentPreset", new SessionJsonString("ptc")))
                    : @event;
            }

            case "tool/code-dispatch-start":
                return @event.With("type", new SessionJsonString("tool/ptc-dispatch-start"));
            case "tool/code-dispatch":
                return @event.With("type", new SessionJsonString("tool/ptc-dispatch"));
            case "user/message":
            {
                var data = RenameMessageSource(V3Payload.Record(@event.Data, @event.Type));
                return ReferenceEquals(data, @event.Data) ? @event : @event.WithData(data);
            }

            case "agent/inbox/spliced":
            case "session/title-llm-request":
            {
                var data = V3Payload.Record(@event.Data, @event.Type);
                var key = @event.Type == "agent/inbox/spliced" ? "inserted" : "messages";
                var messages = ((SessionJsonArray)data.Get(key)!).Items;
                var renamed = new List<SessionJsonValue>(messages.Count);
                var changed = false;
                foreach (var message in messages)
                {
                    var before = V3Payload.Record(message, @event.Type + " " + key + " member");
                    var after = RenameMessageSource(before);
                    changed |= !ReferenceEquals(after, before);
                    renamed.Add(after);
                }

                return changed
                    ? @event.WithData(data.With(key, new SessionJsonArray(renamed)))
                    : @event;
            }

            default:
                // 正文、工具参数、消息 id 与其它载荷都不是插件归属槽。
                return @event;
        }
    }

    /// <summary>删掉一个键（JS 的对象解构 rest）。位置语义：其余键保持原顺序。</summary>
    private static SessionJsonObject Drop(SessionJsonObject source, string key) =>
        new([.. source.Entries.Where(entry => entry.Key != key)]);

    private static SessionJsonObject RenameMessageSource(SessionJsonObject message)
    {
        if (message.Get("source") is not SessionJsonObject source
            || (source.Get("kind") as SessionJsonString)?.Value != "plugin"
            || (source.Get("plugin") as SessionJsonString)?.Value != "tools-code-mode")
        {
            return message;
        }

        return message.With("source", source.With("plugin", new SessionJsonString("tools-ptc")));
    }
}
