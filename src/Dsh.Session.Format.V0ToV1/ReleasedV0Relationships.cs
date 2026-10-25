namespace Dsh.Session.Format.V0ToV1;

using System.Collections.Frozen;
using System.Globalization;

/// <summary>后一代格式复用已发布校验时补进来的关系角色（上游 <c>ReleasedRelationshipExtensions</c>）。</summary>
/// <param name="StepEvents">必须落在当前打开的 step 之内的事件类型。</param>
/// <param name="PreservedSourceTitleRequestText">标题请求的模型输入已经过源侧校验，并在重编号时保住了原文。</param>
/// <param name="LegacyInterruptedTurnRestart">接受"下一轮的收件箱插入省略了上一次 <c>turn/end</c>"这条已发布的重启模式。</param>
public sealed record ReleasedRelationshipExtensions(
    IReadOnlySet<string>? StepEvents = null,
    bool PreservedSourceTitleRequestText = false,
    bool LegacyInterruptedTurnRestart = false);

/// <summary>构造一份当前会话所需的跨事件关系校验（上游 <c>relationships.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>这是唯一一个"必须按顺序把整份日志走一遍"的校验。</b> 别的校验都能逐事件做完，
/// 而这里要回答的是"这个 <c>tool/result</c> 对应的 <c>tool/call</c> 到底有没有发生过"——
/// 那是一个跨事件的状态机：turn 开没开、step 开没开、哪些工具被广告过、哪些被真调起来过、
/// 压缩事务有没有配平、重试链有没有跳号、命令有没有先 run 后 done。
/// </para>
/// <para>
/// <b>它守的是"构造出来的会话表面是对的"。</b> 单条事件的载荷可以完全合法，
/// 而整份日志仍然讲不通（比如一条 <c>turn/end</c> 落在两个 turn 之间）。
/// 那种日志构造出来的会话没有报错，只是少了半轮内容——静默的错最贵。
/// </para>
/// <para>
/// <b>继承前缀里的未闭合压缩不算错。</b> <c>session/end-seed</c> 之前的
/// <c>compaction/start</c> 如果没有配对的 end，它属于**被中断的上一代生命周期**，
/// 不该让这一代读不出来。这段判断单独抽成 <see cref="InheritedOrphanCompactionStarts"/>，
/// 因为它要先扫一遍全表才能回答，没法边走边判。
/// </para>
/// </remarks>
public static class ReleasedV0Relationships
{
    private static readonly FrozenSet<string> SurfaceTypes =
        new[] { "user/message", "assistant/message", "tool/result" }.ToFrozenSet(StringComparer.Ordinal);

    private const string ToolNotStartedMessage =
        "The tool call was interrupted before the Harness recorded it as started. Retry it if it is still needed.";

    /// <summary>校验一份产物里必须成立的跨事件关系。</summary>
    /// <param name="artifact">完整归一化后的 v0，或确切的当前 v1 产物。</param>
    /// <param name="extensions">由调用方格式所有者解释的后一代关系角色。</param>
    /// <exception cref="SessionFormatException">某条关系不成立。</exception>
    public static void AssertReleasedArtifactRelationships(
        SessionFormatArtifact artifact,
        ReleasedRelationshipExtensions? extensions = null)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        extensions ??= new ReleasedRelationshipExtensions();
        long? openTurn = null;
        long? openStep = null;
        string? openStepProvider = null;
        var nextTurn = 1L;
        var nextStep = 1L;
        var surface = new List<long>();
        CompactionState? openCompaction = null;
        var staleCompactionStarts = InheritedOrphanCompactionStarts(artifact.Events);
        var retries = new List<SessionFormatEvent>();
        var retryStarts = new HashSet<string>(StringComparer.Ordinal);
        var ptcRoots = new Dictionary<string, string>(StringComparer.Ordinal);
        var ptcStarts = new Dictionary<string, PtcStart>(StringComparer.Ordinal);
        var toolLifecycles = new Dictionary<string, ToolLifecycle>(StringComparer.Ordinal);
        var commandRuns = new HashSet<string>(StringComparer.Ordinal);

        foreach (var @event in artifact.Events)
        {
            var extensionStepEvent = extensions.StepEvents?.Contains(@event.Type) == true;
            if (!ReleasedV0EventDispositions.All.ContainsKey(@event.Type) && !extensionStepEvent)
            {
                continue;
            }

            var data = ReleasedV0Keys.Record(@event.Data, $"{@event.Type} {@event.Seq} data");
            if (SurfaceTypes.Contains(@event.Type))
            {
                surface = ApplySurface(surface, @event);
            }

            if (@event.Type is "turn/start" or "turn/end"
                && openCompaction is not null
                && !staleCompactionStarts.Contains(openCompaction.StartSeq))
            {
                throw new SessionFormatException($"{@event.Type} crosses an open compaction");
            }

            if (extensionStepEvent)
            {
                RequireOpenStep(@event, data, openTurn, openStep);
                continue;
            }

            switch (@event.Type)
            {
                case "turn/start":
                {
                    var previous = @event.Seq > 0 && @event.Seq - 1 < artifact.Events.Count
                        ? artifact.Events[(int)(@event.Seq - 1)]
                        : null;
                    var turn = TurnOf(data, @event);
                    if (extensions.LegacyInterruptedTurnRestart
                        && openTurn is not null
                        && openStep is null
                        && turn == openTurn + 1
                        && nextTurn == openTurn
                        && previous?.Type == "agent/inbox/spliced")
                    {
                        var splice = ReleasedV0Keys.Record(previous.Data, $"agent/inbox/spliced {previous.Seq} data");
                        if (splice.Get("target") is SessionJsonString { Value: "next-turn" }
                            && splice.Get("inserted") is SessionJsonArray { Items.Count: > 0 })
                        {
                            openTurn = null;
                            nextTurn += 1;
                        }
                    }

                    if (openTurn is not null || turn != nextTurn)
                    {
                        throw new SessionFormatException(
                            $"turn/start {ReleasedV0Js.JsString(data.Get("turn"))} does not open expected turn {nextTurn}");
                    }

                    openTurn = turn;
                    openStep = null;
                    toolLifecycles.Clear();
                    nextStep = 1;
                    break;
                }

                case "turn/end":
                    if (openTurn != TurnOf(data, @event))
                    {
                        throw new SessionFormatException(
                            $"turn/end {ReleasedV0Js.JsString(data.Get("turn"))} has no matching open turn");
                    }

                    AssertNoUnresolvedTools(toolLifecycles, "turn/end");
                    if (openStep is not null)
                    {
                        throw new SessionFormatException(
                            $"turn/end {ReleasedV0Js.JsString(data.Get("turn"))} crosses an open step");
                    }

                    openTurn = null;
                    nextTurn += 1;
                    break;

                case "step/start":
                    if (TurnOf(data, @event) != openTurn
                        || openStep is not null
                        || SessionFormatJson.Count(data.Get("step"), $"{@event.Type} {@event.Seq} step") != nextStep)
                    {
                        throw new SessionFormatException($"{@event.Type} does not match the open turn and next step");
                    }

                    openStep = SessionFormatJson.Count(data.Get("step"), $"{@event.Type} {@event.Seq} step");
                    break;

                case "step/end":
                    RequireOpenStep(@event, data, openTurn, openStep);
                    AssertNoUnresolvedTools(toolLifecycles, "step/end");
                    toolLifecycles.Clear();
                    openStep = null;
                    nextStep += 1;
                    break;

                case "assistant/chunk":
                    RequireOpenStep(@event, data, openTurn, openStep);
                    break;

                case "assistant/message":
                {
                    RequireOpenStep(@event, data, openTurn, openStep);
                    var message = ReleasedV0Keys.Record(data.Get("message"), $"assistant/message {@event.Seq} message");
                    if (message.Get("content") is not SessionJsonArray content)
                    {
                        break;
                    }

                    foreach (var blockValue in content.Items)
                    {
                        var block = ReleasedV0Keys.Record(blockValue, $"assistant/message {@event.Seq} block");
                        if (block.Get("type") is not SessionJsonString { Value: "tool-call" })
                        {
                            continue;
                        }

                        var callId = ((SessionJsonString)block.Get("id")!).Value;
                        if (!toolLifecycles.TryAdd(
                            callId,
                            new ToolLifecycle(
                                ((SessionJsonString)block.Get("name")!).Value,
                                ((SessionJsonString)block.Get("arguments")!).Value)))
                        {
                            throw new SessionFormatException($"assistant/message repeats advertised tool call {callId}");
                        }
                    }

                    break;
                }

                case "tool/call":
                {
                    RequireOpenStep(@event, data, openTurn, openStep);
                    var callId = JsText(data.Get("callId"));
                    if (!toolLifecycles.TryGetValue(callId, out var lifecycle)
                        || lifecycle.State != ToolLifecycleState.Advertised
                        || lifecycle.Name != JsText(data.Get("name"))
                        || lifecycle.Arguments != JsText(data.Get("arguments")))
                    {
                        throw new SessionFormatException(
                            $"tool/call {callId} does not match one advertised tool call");
                    }

                    lifecycle.State = ToolLifecycleState.Started;
                    break;
                }

                case "tool/result":
                    if (@event.Get("surfaceOp") is SessionJsonString { Value: "append" })
                    {
                        RequireOpenStep(@event, data, openTurn, openStep);
                        var message = ReleasedV0Keys.Record(data.Get("message"), $"tool/result {@event.Seq} message");
                        var source = ReleasedV0Keys.Record(message.Get("source"), $"tool/result {@event.Seq} source");
                        var callId = JsText(source.Get("callId"));
                        var content = message.Get("content") as SessionJsonArray;
                        var error = data.Get("error") is null
                            ? null
                            : ReleasedV0Keys.Record(data.Get("error"), $"tool/result {@event.Seq} error");
                        if (!toolLifecycles.TryGetValue(callId, out var lifecycle))
                        {
                            throw new SessionFormatException($"tool/result {callId} has no advertised tool lifecycle");
                        }

                        if (lifecycle.State == ToolLifecycleState.Advertised
                            && !IsExactToolNotStartedRepair(@event, content, error))
                        {
                            throw new SessionFormatException(
                                $"tool/result {callId} is not the exact TOOL_NOT_STARTED repair");
                        }

                        toolLifecycles.Remove(callId);
                    }
                    else if (openTurn is null)
                    {
                        throw new SessionFormatException("tool/result replacement is outside an open turn");
                    }

                    break;

                case "request/header":
                {
                    if (openTurn is null)
                    {
                        throw new SessionFormatException($"{@event.Type} is outside an open turn");
                    }

                    var requestHeader = (SessionJsonObject)data.Get("header")!;
                    var config = (SessionJsonObject)requestHeader.Get("config")!;
                    openStepProvider = (config.Get("provider") as SessionJsonString)?.Value;
                    break;
                }

                case "request/context":
                    if (openTurn is null)
                    {
                        throw new SessionFormatException($"{@event.Type} is outside an open turn");
                    }

                    break;

                case "tool/code-dispatch-start":
                case "tool/code-dispatch":
                {
                    if (openTurn is null)
                    {
                        throw new SessionFormatException($"{@event.Type} is outside an open turn");
                    }

                    var root = ((SessionJsonString)data.Get("rootCallId")!).Value;
                    var parent = ((SessionJsonString)data.Get("parentCallId")!).Value;
                    var child = ((SessionJsonString)data.Get("subCallId")!).Value;
                    if (ptcRoots.TryGetValue(child, out var known) && known != root)
                    {
                        throw new SessionFormatException($"{@event.Type} changes its rootCallId");
                    }

                    if (parent != root && (!ptcRoots.TryGetValue(parent, out var parentRoot) || parentRoot != root))
                    {
                        throw new SessionFormatException(
                            $"{@event.Type} parentCallId does not belong to rootCallId");
                    }

                    if (@event.Type == "tool/code-dispatch-start")
                    {
                        if (!ptcStarts.TryAdd(child, new PtcStart(
                            root,
                            parent,
                            ((SessionJsonString)data.Get("name")!).Value,
                            data.Get("arguments")!)))
                        {
                            throw new SessionFormatException("tool/code-dispatch-start repeats subCallId");
                        }
                    }
                    else
                    {
                        if (!ptcStarts.TryGetValue(child, out var start) || start.Settled)
                        {
                            throw new SessionFormatException("tool/code-dispatch has no unique start");
                        }

                        if (start.Root != root
                            || start.Parent != parent
                            || start.Name != ((SessionJsonString)data.Get("name")!).Value
                            || !start.Arguments.DeepEquals(data.Get("arguments")!))
                        {
                            throw new SessionFormatException("tool/code-dispatch does not match its start");
                        }

                        start.Settled = true;
                    }

                    ptcRoots[child] = root;
                    break;
                }

                case "llm/retry":
                {
                    var step = SessionFormatJson.Count(data.Get("step"), $"{@event.Type} {@event.Seq} step");
                    if (openTurn is null
                        || TurnOf(data, @event) != openTurn
                        || step != (openStep ?? nextStep - 1))
                    {
                        throw new SessionFormatException("llm/retry does not match the current turn and step");
                    }

                    if (((SessionJsonString)data.Get("provider")!).Value != openStepProvider)
                    {
                        throw new SessionFormatException("llm/retry provider does not match the open request/header");
                    }

                    AssertRetryChain(retries, data);
                    retries.Add(@event);
                    break;
                }

                case "llm/retry-started":
                {
                    var scheduled = retries.FirstOrDefault(candidate =>
                    {
                        var prior = (SessionJsonObject)candidate.Data;
                        return Equals(prior.Get("retryId"), data.Get("retryId"))
                            && Equals(prior.Get("retry"), data.Get("retry"));
                    });
                    if (scheduled is null)
                    {
                        throw new SessionFormatException("llm/retry-started pairs no prior scheduled attempt");
                    }

                    var priorData = (SessionJsonObject)scheduled.Data;
                    if (!Equals(priorData.Get("turn"), data.Get("turn"))
                        || !Equals(priorData.Get("step"), data.Get("step")))
                    {
                        throw new SessionFormatException(
                            "llm/retry-started does not match its scheduled turn and step");
                    }

                    var key = $"{SessionJsonText.Render(data.Get("retryId")!)}\0{SessionJsonText.Render(data.Get("retry")!)}";
                    if (!retryStarts.Add(key))
                    {
                        throw new SessionFormatException("llm/retry-started repeats one scheduled attempt");
                    }

                    break;
                }

                case "session/title":
                case "session/title-llm-request":
                    AssertTitleSources(
                        artifact.Events,
                        @event,
                        data,
                        validateFramedText: !extensions.PreservedSourceTitleRequestText);
                    break;

                case "command/run":
                {
                    var id = ((SessionJsonString)data.Get("commandId")!).Value;
                    if (!commandRuns.Add(id))
                    {
                        throw new SessionFormatException($"command/run repeats commandId {id}");
                    }

                    break;
                }

                case "command/done":
                {
                    var id = ((SessionJsonString)data.Get("commandId")!).Value;
                    if (!commandRuns.Contains(id))
                    {
                        throw new SessionFormatException($"command/done {id} has no prior command/run");
                    }

                    if (data.Get("sourceEventSeq") is { } sourceSeqValue)
                    {
                        var sourceSeq = SessionFormatJson.Count(sourceSeqValue, $"command/done {@event.Seq} sourceEventSeq");
                        var source = sourceSeq < artifact.Events.Count ? artifact.Events[(int)sourceSeq] : null;
                        if (data.Get("kind") is not SessionJsonString { Value: "success" }
                            || source?.Type is "command/run" or "command/done")
                        {
                            throw new SessionFormatException($"command/done {id} has invalid sourceEventSeq");
                        }
                    }

                    break;
                }

                case "session-log-deepseek/delivery-accepted":
                {
                    var acceptedVersion = data.Get("sessionFormatVersion") is null
                        ? 0
                        : SessionFormatJson.Count(
                            data.Get("sessionFormatVersion"),
                            $"{@event.Type} {@event.Seq} sessionFormatVersion");
                    if (acceptedVersion == artifact.Header.Version)
                    {
                        var inherited = artifact.Header.ParentSession.HasValue
                            && @event.Seq < artifact.InheritedEventCount;
                        if (!inherited && !Equals(data.Get("sessionId"), new SessionJsonString(artifact.Header.Id)))
                        {
                            throw new SessionFormatException(
                                "current-generation delivery marker names the wrong Session");
                        }
                    }

                    break;
                }

                case "compaction/start":
                    if (openCompaction is not null)
                    {
                        throw new SessionFormatException("compaction/start overlaps an open compaction");
                    }

                    AssertCompactionTurn(NullableTurn(data), openTurn, "compaction/start");
                    openCompaction = new CompactionState(
                        ((SessionJsonString)data.Get("compactionId")!).Value,
                        (data.Get("sourceCommandId") as SessionJsonString)?.Value,
                        NullableTurn(data),
                        @event.Seq);
                    break;

                case "compaction/summary":
                    AssertCompactionOwner(openCompaction, data, "compaction/summary");
                    AssertCompactionTurn(openCompaction!.Turn, openTurn, "compaction/summary");
                    if (openCompaction.Summarized)
                    {
                        throw new SessionFormatException("compaction/summary repeats");
                    }

                    AssertCurrentSurfaceSpan(surface, data, "compaction/summary");
                    openCompaction.Summarized = true;
                    break;

                case "compaction/end":
                    AssertCompactionOwner(openCompaction, data, "compaction/end");
                    if (NullableTurn(data) != openCompaction!.Turn)
                    {
                        throw new SessionFormatException("compaction/end changes its owner turn");
                    }
                    AssertCompactionTurn(openCompaction.Turn, openTurn, "compaction/end");
                    if (data.Get("error") is null && !openCompaction.Summarized)
                    {
                        throw new SessionFormatException("successful compaction/end requires one summary");
                    }

                    openCompaction = null;
                    break;

                case "compaction/prune":
                    AssertCurrentSurfaceSpan(surface, data, "compaction/prune");
                    break;

                case "user/message":
                {
                    var source = ReleasedV0Keys.Record(data.Get("source"), $"user/message {@event.Seq} source");
                    if (@event.Get("surfaceOp") is not SessionJsonString { Value: "append" }
                        && source.Get("kind") is SessionJsonString { Value: "plugin" }
                        && source.Get("plugin") is SessionJsonString { Value: "compact" })
                    {
                        AssertCompactionOwner(openCompaction, source, $"compaction checkpoint at seq {@event.Seq}");
                    }

                    break;
                }

                case "session/end-seed":
                    // 未配对的继承事务属于已经结束的上一个生命周期。
                    openCompaction = null;
                    break;
            }
        }
    }

    /// <summary>找出被 <c>session/end-seed</c> 中断的继承压缩事务。</summary>
    /// <param name="events">整份日志。</param>
    /// <returns>那些 <c>compaction/start</c> 的序号。</returns>
    public static IReadOnlySet<long> InheritedOrphanCompactionStarts(IReadOnlyList<SessionFormatEvent> events)
    {
        ArgumentNullException.ThrowIfNull(events);
        var stale = new HashSet<long>();
        long? open = null;
        foreach (var @event in events)
        {
            if (@event.Type == "compaction/start")
            {
                open = @event.Seq;
            }
            else if (@event.Type == "compaction/end")
            {
                open = null;
            }
            else if (@event.Type == "session/end-seed")
            {
                if (open is not null)
                {
                    stale.Add(open.Value);
                }

                open = null;
            }
        }

        return stale;
    }

    private static long? NullableTurn(SessionJsonObject data) =>
        data.Get("turn") is SessionJsonNull or null
            ? null
            : SessionFormatJson.Count(data.Get("turn"), "compaction turn");

    private static long TurnOf(SessionJsonObject data, SessionFormatEvent @event) =>
        SessionFormatJson.Count(data.Get("turn"), $"{@event.Type} {@event.Seq} turn");

    private static void AssertRetryChain(IReadOnlyList<SessionFormatEvent> retries, SessionJsonObject data)
    {
        SessionFormatEvent? prior = null;
        for (var index = retries.Count - 1; index >= 0; index--)
        {
            var value = (SessionJsonObject)retries[index].Data;
            if (Equals(value.Get("turn"), data.Get("turn"))
                && Equals(value.Get("step"), data.Get("step"))
                && Equals(value.Get("provider"), data.Get("provider"))
                && Equals(value.Get("policyKey"), data.Get("policyKey")))
            {
                prior = retries[index];
                break;
            }
        }

        var expected = prior is null
            ? 1
            : SessionFormatJson.Count(((SessionJsonObject)prior.Data).Get("retry"), "llm/retry retry") + 1;
        if (SessionFormatJson.Count(data.Get("retry"), "llm/retry retry") != expected)
        {
            throw new SessionFormatException($"llm/retry must use retry {expected}");
        }

        if (prior is not null && !Equals(((SessionJsonObject)prior.Data).Get("retryId"), data.Get("retryId")))
        {
            throw new SessionFormatException("llm/retry must preserve retryId across one policy chain");
        }

        if (prior is null
            && retries.Any(candidate => Equals(((SessionJsonObject)candidate.Data).Get("retryId"), data.Get("retryId"))))
        {
            throw new SessionFormatException(
                $"llm/retry reuses retryId {ReleasedV0Js.JsonString(data.Get("retryId"))} across policy chains");
        }
    }

    private static void RequireOpenStep(
        SessionFormatEvent @event,
        SessionJsonObject data,
        long? openTurn,
        long? openStep)
    {
        if (openTurn is null
            || openStep is null
            || SessionFormatJson.Count(data.Get("turn"), $"{@event.Type} {@event.Seq} turn") != openTurn
            || SessionFormatJson.Count(data.Get("step"), $"{@event.Type} {@event.Seq} step") != openStep)
        {
            throw new SessionFormatException($"{@event.Type} does not match an open turn and step");
        }
    }

    private static void AssertNoUnresolvedTools(
        IReadOnlyDictionary<string, ToolLifecycle> lifecycles,
        string boundary)
    {
        foreach (var callId in lifecycles.Keys)
        {
            throw new SessionFormatException($"{boundary} leaves unresolved tool call {callId}");
        }
    }

    /// <summary>按 JS 的 <c>String()</c> 把任意值说成文本。</summary>
    /// <param name="value">载荷里的一个字段值。</param>
    /// <returns>诊断与查表用的文本。</returns>
    /// <remarks>
    /// <b>上游在这里是弱类型的。</b> `callId` 直接当 Map 键与插值片段用：日志里它不是字符串时，
    /// JS 得到 `undefined` 查不到 → 照样抛 `SessionFormatException`（"has no advertised tool
    /// lifecycle"）。C# 里一句强转会在同一条坏日志上抛 `InvalidCastException`——
    /// 异常类型一变，"坏日志"就变成"崩溃"，绕过所有恢复路径。所以这里按 JS 口径落成文本。
    /// </remarks>
    private static string JsText(SessionJsonValue? value) => value switch
    {
        SessionJsonString text => text.Value,
        SessionJsonNumber number => number.Value.ToString("0.###############", CultureInfo.InvariantCulture),
        SessionJsonBoolean boolean => boolean.Value ? "true" : "false",
        SessionJsonNull => "null",
        _ => value is null ? "undefined" : "[object Object]",
    };

    private static bool IsExactToolNotStartedRepair(
        SessionFormatEvent @event,
        SessionJsonArray? content,
        SessionJsonObject? error)
    {
        if (content is not { Items.Count: > 0 })
        {
            return false;
        }

        var block = content.Items[0] as SessionJsonObject;
        var repairContent = block?.Get("content") as SessionJsonArray;

        // 上游这里的 `message` 是 `data.message`，不是 `data`——差一层跳转就会去读
        // 工具结果载荷上的 `id`，而那个键根本不存在，于是"精确修复"永远判假。
        if ((SessionJsonObject)@event.Data is not { } data
            || data.Get("message") is not SessionJsonObject message)
        {
            return false;
        }

        var source = message.Get("source") as SessionJsonObject;
        var callId = (source?.Get("callId") as SessionJsonString)?.Value;
        return error?.Get("name") is SessionJsonString { Value: "ToolNotStartedError" }
            && error.Get("code") is SessionJsonString { Value: "TOOL_NOT_STARTED" }
            && @event.Get("sourceEventSeqs") is null
            && message.Get("id") is SessionJsonString { } id
            && id.Value == $"interrupted-tool-result-{callId}-{@event.Seq}"
            && block!.Get("isError") is SessionJsonBoolean { Value: true }
            && repairContent is { Items.Count: 1 }
            && repairContent.Items[0] is SessionJsonObject repair
            && repair.Get("type") is SessionJsonString { Value: "text" }
            && repair.Get("text") is SessionJsonString { } text
            && text.Value == ToolNotStartedMessage;
    }

    private static List<long> ApplySurface(List<long> surface, SessionFormatEvent @event)
    {
        var operation = @event.Get("surfaceOp");
        if (operation is null)
        {
            throw new SessionFormatException($"{@event.Type} requires a surfaceOp marker");
        }

        if (operation is SessionJsonString { Value: "append" })
        {
            return [.. surface, @event.Seq];
        }

        var replace = ReleasedV0Keys.Record(operation, $"{@event.Type} {@event.Seq} surfaceOp");
        var replaceStart = SessionFormatJson.Count(replace.Get("start"), $"{@event.Type} {@event.Seq} surface start");
        var replaceEnd = SessionFormatJson.Count(replace.Get("end"), $"{@event.Type} {@event.Seq} surface end");
        var start = surface.IndexOf(replaceStart);
        var end = surface.IndexOf(replaceEnd);
        if (start < 0 || end < start)
        {
            throw new SessionFormatException($"{@event.Type} replacement range is not on the current surface");
        }

        var shadowed = surface.GetRange(start, end - start + 1);
        var sources = new HashSet<long>(
            @event.Get("sourceEventSeqs") is SessionJsonArray array
                ? array.Items.OfType<SessionJsonNumber>().Select(member => (long)member.Value)
                : []);
        if (shadowed.Any(seq => !sources.Contains(seq)))
        {
            throw new SessionFormatException(
                $"{@event.Type} replacement sourceEventSeqs omit a shadowed surface node");
        }

        var next = new List<long>(surface.Count - shadowed.Count + 1);
        next.AddRange(surface.GetRange(0, start));
        next.Add(@event.Seq);
        next.AddRange(surface.GetRange(end + 1, surface.Count - end - 1));
        return next;
    }

    private static void AssertTitleSources(
        IReadOnlyList<SessionFormatEvent> events,
        SessionFormatEvent @event,
        SessionJsonObject data,
        bool validateFramedText)
    {
        if (data.Get("messageSeqs") is not SessionJsonArray seqs)
        {
            return;
        }

        if (@event.Type == "session/title")
        {
            var titleSource = ReleasedV0Keys.Record(data.Get("source"), $"session/title {@event.Seq} source");
            if ((seqs.Items.Count == 0) != (titleSource.Get("kind") is SessionJsonString { Value: "user" }))
            {
                throw new SessionFormatException(
                    $"session/title {@event.Seq} messageSeqs must be empty exactly for a user title");
            }
        }

        var selected = new List<SessionJsonObject>(seqs.Items.Count);
        foreach (var seqValue in seqs.Items)
        {
            var seq = SessionFormatJson.Count(seqValue, $"{@event.Type} {@event.Seq} messageSeqs member");
            if (seq >= events.Count)
            {
                throw new SessionFormatException(
                    $"{@event.Type} {@event.Seq} messageSeqs must cite earlier human user/message events");
            }

            var sourceEvent = events[(int)seq];
            if (sourceEvent.Type != "user/message")
            {
                throw new SessionFormatException(
                    $"{@event.Type} {@event.Seq} messageSeqs must cite earlier human user/message events");
            }

            var sourceData = ReleasedV0Keys.Record(sourceEvent.Data, $"{sourceEvent.Type} {seq} data");
            var messageSource = ReleasedV0Keys.Record(sourceData.Get("source"), $"{sourceEvent.Type} {seq} source");
            if (messageSource.Get("kind") is not SessionJsonString { Value: "user" })
            {
                throw new SessionFormatException(
                    $"{@event.Type} {@event.Seq} messageSeqs must cite earlier human user/message events");
            }

            var blocks = (sourceData.Get("content") as SessionJsonArray)?.Items.OfType<SessionJsonObject>() ?? [];
            var text = string.Join(
                "\n",
                blocks
                    .Where(block => block.Get("type") is SessionJsonString { Value: "text" }
                        && block.Get("text") is SessionJsonString)
                    .Select(block => ((SessionJsonString)block.Get("text")!).Value));
            selected.Add(new SessionJsonObject(
            [
                new("seq", SessionJsonNumber.Of(seq)),
                new("text", new SessionJsonString(text)),
            ]));
        }

        if (@event.Type != "session/title-llm-request")
        {
            return;
        }

        if (data.Get("messages") is not SessionJsonArray messages)
        {
            return;
        }

        var expected =
            $"Generate the session title from this JSON array of human messages:\n{SessionJsonText.Render(new SessionJsonArray(selected))}";
        var message = messages.Items.Count > 0 ? messages.Items[0] as SessionJsonObject : null;
        var content = message?.Get("content") as SessionJsonArray;
        var source = message?.Get("source") is { } sourceValue
            ? ReleasedV0Keys.Record(sourceValue, "session/title-llm-request message source")
            : null;
        if (messages.Items.Count != 1
            || message?.Get("role") is not SessionJsonString { Value: "user" }
            || content is not { Items.Count: 1 }
            || source?.Get("kind") is not SessionJsonString { Value: "plugin" }
            || source.Get("plugin") is not SessionJsonString { Value: "dsh-session-title-llm" })
        {
            throw new SessionFormatException("session/title-llm-request messages do not represent messageSeqs");
        }

        var framed = content.Items[0] as SessionJsonObject;
        if (framed is null || framed.Get("type") is not SessionJsonString { Value: "text" })
        {
            throw new SessionFormatException("session/title-llm-request messages do not represent messageSeqs");
        }

        if (validateFramedText
            && (framed.Get("text") is not SessionJsonString framedText || framedText.Value != expected))
        {
            throw new SessionFormatException("session/title-llm-request messages do not represent messageSeqs");
        }
    }

    private static void AssertCompactionOwner(
        CompactionState? open,
        SessionJsonObject data,
        string type)
    {
        if (open is null
            || !Equals(data.Get("compactionId"), new SessionJsonString(open.Id))
            || !Equals(
                data.Get("sourceCommandId"),
                open.SourceCommandId is null ? null : new SessionJsonString(open.SourceCommandId)))
        {
            throw new SessionFormatException($"{type} has no matching compaction/start");
        }
    }

    private static void AssertCompactionTurn(long? owner, long? openTurn, string type)
    {
        if (owner is null ? openTurn is not null : owner != openTurn)
        {
            throw new SessionFormatException($"{type} does not match the open turn");
        }
    }

    private static void AssertCurrentSurfaceSpan(List<long> surface, SessionJsonObject data, string type)
    {
        var range = ReleasedV0Keys.Record(data.Get("shadowedRange"), $"{type} shadowedRange");
        if (data.Get("shadowedSeqs") is not SessionJsonArray seqs
            || range.Get("start") is not SessionJsonNumber startValue
            || range.Get("end") is not SessionJsonNumber endValue)
        {
            return;
        }

        var start = surface.IndexOf((long)startValue.Value);
        var end = surface.IndexOf((long)endValue.Value);
        List<long> expected = start < 0 || end < start ? [] : surface.GetRange(start, end - start + 1);
        if (expected.Count != seqs.Items.Count
            || expected.Where((seq, index) => ((SessionJsonNumber)seqs.Items[index]).Value != seq).Any())
        {
            throw new SessionFormatException($"{type} shadowedSeqs do not name an exact current surface span");
        }
    }

    private enum ToolLifecycleState
    {
        Advertised,
        Started,
    }

    private sealed class ToolLifecycle
    {
        internal ToolLifecycle(string name, string arguments)
        {
            Name = name;
            Arguments = arguments;
        }

        internal string Name { get; }

        internal string Arguments { get; }

        internal ToolLifecycleState State { get; set; } = ToolLifecycleState.Advertised;
    }

    private sealed class CompactionState
    {
        internal CompactionState(string id, string? sourceCommandId, long? turn, long startSeq)
        {
            Id = id;
            SourceCommandId = sourceCommandId;
            Turn = turn;
            StartSeq = startSeq;
        }

        internal string Id { get; }

        internal string? SourceCommandId { get; }

        internal long? Turn { get; }

        internal long StartSeq { get; }

        internal bool Summarized { get; set; }
    }

    private sealed class PtcStart
    {
        internal PtcStart(string root, string parent, string name, SessionJsonValue arguments)
        {
            Root = root;
            Parent = parent;
            Name = name;
            Arguments = arguments;
        }

        internal string Root { get; }

        internal string Parent { get; }

        internal string Name { get; }

        internal SessionJsonValue Arguments { get; }

        internal bool Settled { get; set; }
    }
}
