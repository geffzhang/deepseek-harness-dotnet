namespace Dsh.Session.Format.V3ToV4;

using Dsh.Session.Format;
using Dsh.Session.Format.V0ToV1;

/// <summary>v4 强制要求的跨事件关系（上游 <c>relationships.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>这是本仓第二份关系状态机，不是 v2 那份的复用。</b> v2 的校验器在
/// <c>Dsh.Session.Format.V1ToV2</c> 里冻结着，认的是当时的事件名与当时的关系；
/// v4 这一代换了名字（<c>tool/ptc-dispatch*</c>、一等 tool 角色、<c>developer/message</c>），
/// 还多出一条 v2 没有的规则（受保护的系统头）。上游同样是两份实现——所以这里照办，
/// 而不是去改那份冻结的。
/// </para>
/// <para>
/// <b>三条口径贯穿全文件：</b>
/// </para>
/// <list type="number">
/// <item><description>
/// <b>不认识的事件一条都不碰。</b> <c>knownEventTypes</c> 之外的类型直接跳过——
/// 这是"读者不认识的东西，读者就不该替它担保"。
/// </description></item>
/// <item><description>
/// <b>未完成的尾部保留。</b> 断在半路的事务（开着的轮次、开着的压缩、没结算的派发）
/// 一律不报错；只有"闭合"这个动作才要求前面的东西齐全。日志是流式写的，
/// 崩溃时最后一条不完整是常态。
/// </description></item>
/// <item><description>
/// <b>继承前缀里的压缩是孤儿，不是错误。</b> 一份被 fork 的日志可能在别人那里就断在
/// 压缩中间，<c>session/end-seed</c> 之后本代不知道它怎么结束的——所以那个
/// <c>compaction/start</c> 记进"孤儿"集合，不再要求它闭合。
/// </description></item>
/// </list>
/// </remarks>
internal sealed class V4Relationships
{
    private static readonly HashSet<string> SurfaceTypes = new(StringComparer.Ordinal)
    {
        "system/message", "user/message", "developer/message", "assistant/message", "tool/result",
    };

    private static readonly HashSet<string> StepEventTypes = new(StringComparer.Ordinal)
    {
        "system/message", "developer/message", "assistant/attempt",
    };

    private static readonly HashSet<string> RelationshipTypes = new(StringComparer.Ordinal)
    {
        "system/message", "user/message", "developer/message", "assistant/message", "tool/result",
        "developer/message", "assistant/attempt",
        "turn/start", "turn/end", "step/start", "step/end",
        "tool/call", "request/header", "request/context", "tool/ptc-dispatch-start", "tool/ptc-dispatch",
        "llm/retry", "llm/retry-started", "session/title", "session/title-llm-request", "command/run",
        "command/done", "compaction/start", "compaction/summary", "compaction/end", "compaction/prune",
        "session/end-seed",
    };

    private readonly SessionFormatArtifact _artifact;
    private readonly IReadOnlySet<string> _known;
    private readonly List<long> _surface = [];
    private readonly Dictionary<string, ToolState> _tools = new(StringComparer.Ordinal);
    private readonly List<string> _toolOrder = [];
    private readonly Dictionary<string, DispatchState> _dispatches = new(StringComparer.Ordinal);
    private readonly List<SessionJsonObject> _retries = [];
    private readonly HashSet<(string Id, long Attempt)> _startedRetries = [];
    private readonly HashSet<string> _commands = new(StringComparer.Ordinal);
    private readonly HashSet<long> _orphanCompactions = [];
    private long? _turn;
    private long? _step;
    private long _nextTurn = 1;
    private long _nextStep = 1;
    private SessionJsonValue? _provider;
    private long? _protectedHead;
    private Compaction? _compaction;

    /// <summary>为一份产物建立一次性的关系状态。</summary>
    /// <param name="artifact">已准入信封与消息的产物。</param>
    /// <param name="knownEventTypes">本读者解释载荷的事件类型。</param>
    public V4Relationships(SessionFormatArtifact artifact, IReadOnlySet<string> knownEventTypes)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        ArgumentNullException.ThrowIfNull(knownEventTypes);
        _artifact = artifact;
        _known = knownEventTypes;

        long? start = null;
        foreach (var @event in artifact.Events)
        {
            if (!knownEventTypes.Contains(@event.Type))
            {
                continue;
            }

            if (@event.Type == "compaction/start")
            {
                start = @event.Seq;
            }

            if (@event.Type == "compaction/end")
            {
                start = null;
            }

            if (@event.Type == "session/end-seed")
            {
                if (start is not null)
                {
                    _orphanCompactions.Add(start.Value);
                }

                start = null;
            }
        }
    }

    /// <summary>按文件顺序接受一条事件。</summary>
    /// <param name="event">目标格式事件。</param>
    /// <exception cref="SessionFormatException">关系不成立。</exception>
    public void Accept(SessionFormatEvent @event)
    {
        ArgumentNullException.ThrowIfNull(@event);
        if (!_known.Contains(@event.Type) || !RelationshipTypes.Contains(@event.Type))
        {
            return;
        }

        var data = V4Js.Record(@event.Data, @event.Type);
        if (StepEventTypes.Contains(@event.Type))
        {
            RequireStep(@event, data);
        }

        if (@event.Type.StartsWith("turn/", StringComparison.Ordinal)
            && _compaction is not null
            && !_orphanCompactions.Contains(_compaction.Seq))
        {
            throw new SessionFormatException($"{@event.Type} crosses an open compaction");
        }

        FoldSurface(@event);
        switch (@event.Type)
        {
            case "turn/start":
                if (_turn is not null || !SameNumber(data.Get("turn"), _nextTurn))
                {
                    throw new SessionFormatException("turn/start does not open the expected turn");
                }

                _turn = _nextTurn;
                _nextStep = 1;
                _tools.Clear();
                _toolOrder.Clear();
                break;
            case "turn/end":
                if (_turn is null || !SameNumber(data.Get("turn"), _turn.Value) || _step is not null)
                {
                    throw new SessionFormatException("turn/end does not match the open turn with no open step");
                }

                CloseTools(@event.Type);
                _turn = null;
                _nextTurn++;
                break;
            case "step/start":
                if (_turn is null || !SameNumber(data.Get("turn"), _turn.Value) || _step is not null
                    || !SameNumber(data.Get("step"), _nextStep))
                {
                    throw new SessionFormatException("step/start does not match the open turn and next step");
                }

                _step = _nextStep;
                break;
            case "step/end":
                RequireStep(@event, data);
                CloseTools(@event.Type);
                _step = null;
                _nextStep++;
                break;
            case "assistant/message":
            case "tool/call":
            case "tool/result":
                Tool(@event, data);
                break;
            case "developer/message":
                Developer(@event, data);
                break;
            case "request/header":
                RequireTurn(@event.Type);
                _provider = V4Js
                    .Record(V4Js.Record(data.Get("header"), "request header").Get("config"), "request config")
                    .Get("provider");
                break;
            case "request/context":
                RequireTurn(@event.Type);
                break;
            case "tool/ptc-dispatch-start":
            case "tool/ptc-dispatch":
                Dispatch(@event, data);
                break;
            case "llm/retry":
            case "llm/retry-started":
                Retry(@event, data);
                break;
            case "session/title":
            case "session/title-llm-request":
                TitleSources(@event, data);
                break;
            case "command/run":
            {
                var id = V4Js.Text(data.Get("commandId"), "commandId");
                if (!_commands.Add(id))
                {
                    throw new SessionFormatException($"command/run repeats commandId {id}");
                }

                break;
            }

            case "command/done":
            {
                if (!_commands.Contains(V4Js.Text(data.Get("commandId"), "commandId")))
                {
                    throw new SessionFormatException("command/done has no prior command/run");
                }

                if (data.Get("sourceEventSeq") is not null)
                {
                    var source = _artifact.Events[(int)V4Js.Earlier(data.Get("sourceEventSeq"), @event.Seq, "command sourceEventSeq")];
                    if (data.Get("kind") is not SessionJsonString { Value: "success" }
                        || source.Type is "command/run" or "command/done")
                    {
                        throw new SessionFormatException("command/done has invalid sourceEventSeq");
                    }
                }

                break;
            }

            case "compaction/start":
            case "compaction/summary":
            case "compaction/end":
            case "compaction/prune":
                Compact(@event, data);
                break;
            case "user/message":
            {
                var source = V4Js.Record(data.Get("source"), "user message source");
                if (@event.Get("surfaceOp") is not SessionJsonString { Value: "append" }
                    && source.Get("kind") is SessionJsonString { Value: "compact-checkpoint" })
                {
                    CompactionOwner(source, "compaction checkpoint");
                }

                break;
            }

            case "session/end-seed":
                _compaction = null;
                break;
        }
    }

    private void RequireTurn(string type)
    {
        if (_turn is null)
        {
            throw new SessionFormatException($"{type} is outside an open turn");
        }
    }

    private void RequireStep(SessionFormatEvent @event, SessionJsonObject data)
    {
        if (_turn is null || _step is null
            || !SameNumber(data.Get("turn"), _turn.Value)
            || !SameNumber(data.Get("step"), _step.Value))
        {
            throw new SessionFormatException($"{@event.Type} does not match an open turn and step");
        }
    }

    private void CloseTools(string type)
    {
        if (_tools.Count != 0)
        {
            throw new SessionFormatException($"{type} leaves unresolved tool call {FirstPendingTool()}");
        }

        _tools.Clear();
        _toolOrder.Clear();
    }

    private string FirstPendingTool()
    {
        foreach (var id in _toolOrder)
        {
            if (_tools.ContainsKey(id))
            {
                return id;
            }
        }

        return string.Empty;
    }

    private void Developer(SessionFormatEvent @event, SessionJsonObject data)
    {
        if (data.Get("headerSeq") is null)
        {
            return;
        }

        var headerSeq = V4Js.Earlier(data.Get("headerSeq"), @event.Seq, "developer/message headerSeq");
        var headerEvent = _artifact.Events[(int)headerSeq];
        if (headerEvent.Type != "request/header")
        {
            throw new SessionFormatException("developer/message headerSeq must reference an earlier request/header");
        }

        if (!_known.Contains(headerEvent.Type))
        {
            throw new SessionFormatException("developer/message headerSeq must reference a known request/header");
        }

        var tools = V4Js.Record(
            V4Js.Record(headerEvent.Data, "request/header data").Get("header"),
            "request header").Get("tools");
        var content = V4Js.Array(V4Js.Record(data.Get("message"), "developer message").Get("content"), "developer content");
        foreach (var value in content.Items)
        {
            if (value is not SessionJsonObject block || block.Get("type") is not SessionJsonString { Value: "tool-addition" })
            {
                continue;
            }

            var toolName = block.Get("toolName");
            var definitions = new List<SessionJsonObject>();
            if (tools is SessionJsonArray list)
            {
                foreach (var candidate in list.Items)
                {
                    if (candidate is SessionJsonObject tool && V4Js.SameValue(tool.Get("name"), toolName))
                    {
                        definitions.Add(tool);
                    }
                }
            }

            var subject = ReleasedV0Js.JsString(toolName);
            if (definitions.Count != 1)
            {
                throw new SessionFormatException(
                    $"developer/message tool-addition \"{subject}\" must name exactly one tool in headerSeq {headerSeq}");
            }

            if (definitions[0].Get("description") is not SessionJsonString
                || definitions[0].Get("parameters") is not SessionJsonObject)
            {
                throw new SessionFormatException(
                    $"developer/message tool-addition \"{subject}\" requires a complete tool definition in headerSeq {headerSeq}");
            }
        }
    }

    private void FoldSurface(SessionFormatEvent @event)
    {
        if (!SurfaceTypes.Contains(@event.Type))
        {
            return;
        }

        if (@event.Type == "system/message" && _surface.Count > 0 && _protectedHead is null)
        {
            throw new SessionFormatException("system/message requires a protected first surface head");
        }

        if (@event.Get("surfaceOp") is SessionJsonString { Value: "append" })
        {
            if (@event.Type == "system/message" && _surface.Count == 0)
            {
                _protectedHead = @event.Seq;
            }

            _surface.Add(@event.Seq);
            return;
        }

        var operation = V4Js.Record(@event.Get("surfaceOp"), $"{@event.Type} surfaceOp");
        var first = _surface.IndexOf(V4Js.Earlier(operation.Get("startSeq"), @event.Seq, "replacement start"));
        var last = _surface.IndexOf(V4Js.Earlier(operation.Get("endSeq"), @event.Seq, "replacement end"));
        if (first < 0 || last < first)
        {
            throw new SessionFormatException($"{@event.Type} replacement range is not on the current surface");
        }

        var removed = _surface.GetRange(first, last - first + 1);
        var sources = V4Js.Array(@event.Get("sourceEventSeqs"), "replacement sourceEventSeqs");
        foreach (var seq in removed)
        {
            var found = false;
            foreach (var candidate in sources.Items)
            {
                found |= candidate is SessionJsonNumber number && number.Value == seq;
            }

            if (!found)
            {
                throw new SessionFormatException("replacement sourceEventSeqs omit a shadowed surface node");
            }
        }

        if (_protectedHead is not null && removed.Contains(_protectedHead.Value))
        {
            if (@event.Type != "system/message" || removed.Count != 1)
            {
                throw new SessionFormatException("surface replacement cannot shadow the protected system head");
            }

            _protectedHead = @event.Seq;
        }

        _surface.RemoveRange(first, removed.Count);
        _surface.Insert(first, @event.Seq);
    }

    private void Tool(SessionFormatEvent @event, SessionJsonObject data)
    {
        if (@event.Type == "tool/result" && @event.Get("surfaceOp") is not SessionJsonString { Value: "append" })
        {
            RequireTurn(@event.Type);
            return;
        }

        RequireStep(@event, data);
        if (@event.Type == "assistant/message")
        {
            var message = V4Js.Record(data.Get("message"), "assistant message");
            foreach (var value in V4Js.Array(message.Get("content"), "assistant content").Items)
            {
                var block = V4Js.Record(value, "assistant content block");
                if (block.Get("type") is not SessionJsonString { Value: "tool-call" })
                {
                    continue;
                }

                var id = V4Js.Text(block.Get("id"), "tool call id");
                if (_tools.ContainsKey(id))
                {
                    throw new SessionFormatException($"assistant/message repeats advertised tool call {id}");
                }

                _tools[id] = new ToolState(block.Get("name"), block.Get("arguments"));
                _toolOrder.Add(id);
            }

            return;
        }

        var message2 = @event.Type == "tool/result" ? V4Js.Record(data.Get("message"), "tool result message") : null;
        var callId = V4Js.Text(message2 is null ? data.Get("callId") : message2.Get("toolCallId"), "tool call id");
        if (!_tools.TryGetValue(callId, out var pending))
        {
            throw new SessionFormatException($"{@event.Type} {callId} has no advertised tool lifecycle");
        }

        if (message2 is null)
        {
            if (pending.Started
                || !V4Js.SameValue(pending.Name, data.Get("name"))
                || !V4Js.SameValue(pending.Arguments, data.Get("arguments")))
            {
                throw new SessionFormatException($"tool/call {callId} does not match one advertised tool call");
            }

            pending.Started = true;
        }
        else
        {
            if (!pending.Started && !NotStartedRepair(@event, data, message2, callId))
            {
                throw new SessionFormatException($"tool/result {callId} is not the exact TOOL_NOT_STARTED repair");
            }

            _tools.Remove(callId);
            _toolOrder.Remove(callId);
        }
    }

    private void Dispatch(SessionFormatEvent @event, SessionJsonObject data)
    {
        RequireTurn(@event.Type);
        var id = V4Js.Text(data.Get("subCallId"), "PTC subCallId");
        var root = V4Js.Text(data.Get("rootCallId"), "PTC rootCallId");
        var parent = V4Js.Text(data.Get("parentCallId"), "PTC parentCallId");
        var existing = _dispatches.TryGetValue(id, out var found) ? found : null;
        if (existing is not null && !SameText(existing.Data.Get("rootCallId"), root))
        {
            throw new SessionFormatException("PTC dispatch changes its rootCallId");
        }

        if (!string.Equals(parent, root, StringComparison.Ordinal)
            && (!_dispatches.TryGetValue(parent, out var ancestor) || !SameText(ancestor.Data.Get("rootCallId"), root)))
        {
            throw new SessionFormatException("PTC parentCallId does not belong to rootCallId");
        }

        if (@event.Type == "tool/ptc-dispatch-start")
        {
            if (existing is not null)
            {
                throw new SessionFormatException("PTC dispatch repeats subCallId");
            }

            _dispatches[id] = new DispatchState(data);
            return;
        }

        if (existing is null || existing.Settled)
        {
            throw new SessionFormatException("PTC dispatch has no unique start");
        }

        foreach (var key in new[] { "rootCallId", "parentCallId", "name", "arguments" })
        {
            if (!V4Js.DeepSame(existing.Data.Get(key), data.Get(key)))
            {
                throw new SessionFormatException("PTC dispatch does not match its start");
            }
        }

        existing.Settled = true;
    }

    private void Retry(SessionFormatEvent @event, SessionJsonObject data)
    {
        var id = V4Js.Text(data.Get("retryId"), "retryId");
        var attempt = SessionFormatJson.Count(data.Get("retry"), "retry");
        if (@event.Type == "llm/retry-started")
        {
            SessionJsonObject? scheduled = null;
            foreach (var item in _retries)
            {
                if (SameText(item.Get("retryId"), id) && item.Get("retry") is SessionJsonNumber number && number.Value == attempt)
                {
                    scheduled = item;
                    break;
                }
            }

            if (scheduled is null)
            {
                throw new SessionFormatException("llm/retry-started pairs no prior scheduled attempt");
            }

            if (!V4Js.SameValue(scheduled.Get("turn"), data.Get("turn"))
                || !V4Js.SameValue(scheduled.Get("step"), data.Get("step")))
            {
                throw new SessionFormatException("llm/retry-started changes scheduled coordinates");
            }

            if (!_startedRetries.Add((id, attempt)))
            {
                throw new SessionFormatException("llm/retry-started repeats one scheduled attempt");
            }

            return;
        }

        if (_turn is null
            || !SameNumber(data.Get("turn"), _turn.Value)
            || !SameNumber(data.Get("step"), _step ?? (_nextStep - 1)))
        {
            throw new SessionFormatException("llm/retry does not match the current turn and step");
        }

        if (!V4Js.SameValue(data.Get("provider"), _provider))
        {
            throw new SessionFormatException("llm/retry provider does not match the open request/header");
        }

        SessionJsonObject? prior = null;
        for (var index = _retries.Count - 1; index >= 0; index--)
        {
            var item = _retries[index];
            if (V4Js.SameValue(item.Get("turn"), data.Get("turn"))
                && V4Js.SameValue(item.Get("step"), data.Get("step"))
                && V4Js.SameValue(item.Get("provider"), data.Get("provider"))
                && V4Js.SameValue(item.Get("policyKey"), data.Get("policyKey")))
            {
                prior = item;
                break;
            }
        }

        if (attempt != (prior is null ? 1 : SessionFormatJson.Count(prior.Get("retry"), "prior retry") + 1))
        {
            throw new SessionFormatException("llm/retry skips its policy attempt sequence");
        }

        if (prior is null ? _retries.Any(item => SameText(item.Get("retryId"), id)) : !SameText(prior.Get("retryId"), id))
        {
            throw new SessionFormatException("llm/retry must keep one retryId per policy chain");
        }

        _retries.Add(data);
    }

    private void Compact(SessionFormatEvent @event, SessionJsonObject data)
    {
        if (@event.Type is "compaction/prune" or "compaction/summary")
        {
            Span(@event, data);
        }

        if (@event.Type == "compaction/prune")
        {
            return;
        }

        if (@event.Type == "compaction/start")
        {
            if (_compaction is not null)
            {
                throw new SessionFormatException("compaction/start overlaps an open compaction");
            }

            long? owner = data.Get("turn") is SessionJsonNull
                ? null
                : SessionFormatJson.Count(data.Get("turn"), "compaction turn");
            if (owner != _turn)
            {
                throw new SessionFormatException("compaction/start does not match the open turn");
            }

            _compaction = new Compaction(
                V4Js.Text(data.Get("compactionId"), "compactionId"),
                data.Get("sourceCommandId"),
                owner,
                @event.Seq);
            return;
        }

        var current = CompactionOwner(data, @event.Type);
        if (current.Turn != _turn)
        {
            throw new SessionFormatException($"{@event.Type} does not match the open turn");
        }

        if (@event.Type == "compaction/summary")
        {
            if (current.Summarized)
            {
                throw new SessionFormatException("compaction/summary repeats");
            }

            current.Summarized = true;
        }
        else
        {
            if (!SameTurnValue(data.Get("turn"), current.Turn))
            {
                throw new SessionFormatException("compaction/end changes its owner turn");
            }

            if (data.Get("error") is null && !current.Summarized)
            {
                throw new SessionFormatException("successful compaction/end requires one summary");
            }

            _compaction = null;
        }
    }

    private Compaction CompactionOwner(SessionJsonObject data, string subject)
    {
        if (_compaction is null
            || !SameText(data.Get("compactionId"), _compaction.Id)
            || !V4Js.SameValue(data.Get("sourceCommandId"), _compaction.Command))
        {
            throw new SessionFormatException($"{subject} has no matching compaction/start");
        }

        return _compaction;
    }

    private void Span(SessionFormatEvent @event, SessionJsonObject data)
    {
        var range = V4Js.Record(data.Get("shadowedRange"), "compaction shadowedRange");
        var start = _surface.IndexOf(V4Js.Earlier(range.Get("start"), @event.Seq, "compaction range start"));
        var end = _surface.IndexOf(V4Js.Earlier(range.Get("end"), @event.Seq, "compaction range end"));
        var seqs = V4Js.Array(data.Get("shadowedSeqs"), "compaction shadowedSeqs");
        SessionJsonValue[] slice = start < 0 || end < start
            ? []
            : _surface.GetRange(start, end - start + 1).Select(value => (SessionJsonValue)SessionJsonNumber.Of(value)).ToArray();
        var expected = new SessionJsonArray(slice);
        if (start < 0 || end < start || !expected.DeepEquals(seqs))
        {
            throw new SessionFormatException($"{@event.Type} shadowedSeqs do not name an exact current surface span");
        }

        if (_protectedHead is not null)
        {
            foreach (var value in seqs.Items)
            {
                if (value is SessionJsonNumber number && number.Value == _protectedHead.Value)
                {
                    throw new SessionFormatException("compaction cannot shadow the protected system head");
                }
            }
        }
    }

    private void TitleSources(SessionFormatEvent @event, SessionJsonObject data)
    {
        var references = V4Js.Array(data.Get("messageSeqs"), "title messageSeqs");
        if (@event.Type == "session/title"
            && (references.Items.Count == 0) != (IsKind(V4Js.Record(data.Get("source"), "title source"), "user")))
        {
            throw new SessionFormatException("session/title messageSeqs must be empty exactly for a user title");
        }

        var seen = new HashSet<long>();
        foreach (var value in references.Items)
        {
            var seq = V4Js.Earlier(value, @event.Seq, "title messageSeqs");
            var source = seq < _artifact.Events.Count ? _artifact.Events[(int)seq] : null;
            if (!seen.Add(seq)
                || source?.Type != "user/message"
                || !_known.Contains(source.Type)
                || !IsKind(V4Js.Record(V4Js.Record(source.Data, "title input").Get("source"), "title input source"), "user"))
            {
                throw new SessionFormatException(
                    $"{@event.Type} messageSeqs must cite distinct earlier human user/message events");
            }
        }

        if (@event.Type != "session/title-llm-request")
        {
            return;
        }

        var messages = V4Js.Array(data.Get("messages"), "title messages");
        var message = V4Js.Record(messages.Items.Count == 0 ? null : messages.Items[0], "title message");
        var content = V4Js.Array(message.Get("content"), "title content");
        var block = content.Items.Count == 0 ? null : content.Items[0];
        if (references.Items.Count == 0
            || messages.Items.Count != 1
            || message.Get("role") is not SessionJsonString { Value: "user" }
            || !IsKind(V4Js.Record(message.Get("source"), "title source"), "dsh-session-title-llm")
            || content.Items.Count != 1
            || block is not SessionJsonObject text
            || text.Get("type") is not SessionJsonString { Value: "text" })
        {
            throw new SessionFormatException(
                "session/title-llm-request messages do not represent messageSeqs");
        }
    }

    private bool NotStartedRepair(
        SessionFormatEvent @event,
        SessionJsonObject data,
        SessionJsonObject message,
        string callId)
    {
        var error = V4Js.Record(data.Get("error"), "not-started error");
        if (!IsKind(error, "ToolNotStartedError", "name")
            || !IsKind(error, "TOOL_NOT_STARTED", "code")
            || message.Get("isError") is not SessionJsonBoolean { Value: true }
            || @event.Get("sourceEventSeqs") is not null)
        {
            return false;
        }

        var id = V4Js.Text(message.Get("id"), "not-started message id");
        // fork 专属的字段与身份由 V4ForkResult 在关系层之前校验。
        if (id.StartsWith("forked-tool-result-" + callId + "-", StringComparison.Ordinal))
        {
            return true;
        }

        var prefix = "interrupted-tool-result-" + callId + "-";
        var suffix = id.Length >= prefix.Length ? id[prefix.Length..] : string.Empty;
        var content = V4Js.Array(message.Get("content"), "not-started content");
        var block = content.Items.Count == 0 ? null : content.Items[0];
        return id.StartsWith(prefix, StringComparison.Ordinal)
            && IsDecimalIndex(suffix)
            && content.Items.Count == 1
            && block is SessionJsonObject text
            && text.Get("type") is SessionJsonString { Value: "text" }
            && text.Get("text") is SessionJsonString
            {
                Value: "The tool call was interrupted before the Harness recorded it as started. Retry it if it is still needed.",
            };
    }

    private static bool IsDecimalIndex(string suffix)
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

        return double.TryParse(
            suffix,
            System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture,
            out var value) && value <= SessionFormatJson.MaxSafeInteger;
    }

    private static bool IsKind(SessionJsonObject source, string kind, string key = "kind") =>
        source.Get(key) is SessionJsonString text && string.Equals(text.Value, kind, StringComparison.Ordinal);

    private static bool SameText(SessionJsonValue? value, string text) =>
        value is SessionJsonString actual && string.Equals(actual.Value, text, StringComparison.Ordinal);

    private static bool SameNumber(SessionJsonValue? value, long expected) =>
        value is SessionJsonNumber number && number.Value == expected;

    private static bool SameTurnValue(SessionJsonValue? value, long? expected) =>
        expected is null ? value is SessionJsonNull : SameNumber(value, expected.Value);

    private sealed class ToolState(SessionJsonValue? name, SessionJsonValue? arguments)
    {
        public SessionJsonValue? Name { get; } = name;

        public SessionJsonValue? Arguments { get; } = arguments;

        public bool Started { get; set; }
    }

    private sealed class DispatchState(SessionJsonObject data)
    {
        public SessionJsonObject Data { get; } = data;

        public bool Settled { get; set; }
    }

    private sealed class Compaction(string id, SessionJsonValue? command, long? turn, long seq)
    {
        public string Id { get; } = id;

        public SessionJsonValue? Command { get; } = command;

        public long? Turn { get; } = turn;

        public long Seq { get; } = seq;

        public bool Summarized { get; set; }
    }

    /// <summary>校验一份产物的 v4 生命周期与归属关系，不改写任何事件（上游入口）。</summary>
    /// <param name="artifact">信封与消息都已准入的产物。</param>
    /// <param name="knownEventTypes">本读者解释载荷的事件类型。</param>
    /// <exception cref="SessionFormatException">关系不成立。</exception>
    public static void AssertV4LifecycleRelationships(
        SessionFormatArtifact artifact,
        IReadOnlySet<string> knownEventTypes)
    {
        var state = new V4Relationships(artifact, knownEventTypes);
        foreach (var @event in artifact.Events)
        {
            state.Accept(@event);
        }
    }
}
