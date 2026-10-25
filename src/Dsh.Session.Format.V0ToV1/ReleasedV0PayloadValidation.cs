namespace Dsh.Session.Format.V0ToV1;

using System.Globalization;
using System.Text.RegularExpressions;

/// <summary>已发布 v0/v1 载荷的嵌套语义校验（上游 <c>payload-validation.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>它是"读得懂"与"读得对"之间那道门。</b> 坐标校验只保证每条事件自带
/// <c>type/seq/time/data</c> 且序号稠密；载荷校验才决定"这个 <c>turn/end</c> 的
/// <c>reason</c> 到底能不能被构造成一个 <c>TurnEndReason</c>"。少了这一层，
/// 坏日志会在构造领域对象时抛在随机的地方，而错误消息里没有 seq。
/// </para>
/// <para>
/// <b>消息逐字照抄上游。</b> 它们是用户能看到的唯一线索——"这份日志在 seq 42 处
/// <c>delayMs</c> 超过定时器范围"能直接指向病因，换一句更漂亮的英文就不能。
/// </para>
/// <para>
/// <b>多态的 <c>kind</c> 一律按"已知分支严格、未知分支保留"处理。</b> 上游对
/// content block、message source、schedule 这些都这么写：认得的 kind 走白名单，
/// 认不得的只要求 <c>kind</c> 是个非空字符串。这不是宽容，而是**版本化**——
/// 未来新增的 kind 是合法数据，不该被旧代码判成损坏。
/// </para>
/// </remarks>
public static class ReleasedV0PayloadValidation
{
    private enum MessageRole
    {
        Any,
        User,
        Assistant,
        Tool,
    }

    private static readonly Regex CanonicalInstant = new(
        @"\A(?!0000)\d{4}-(?:0[1-9]|1[0-2])-(?:0[1-9]|[12]\d|3[01])T(?:[01]\d|2[0-3]):[0-5]\d:[0-5]\d\.\d{3}Z\z",
        RegexOptions.CultureInvariant);

    /// <summary>校验一条已知事件的嵌套载荷语义。</summary>
    /// <param name="event">成员已经确切的已知事件。</param>
    /// <param name="version">源或当前载荷代数。</param>
    /// <exception cref="SessionFormatException">载荷不自洽。</exception>
    public static void AssertReleasedPayloadSemantics(SessionFormatEvent @event, long version)
    {
        ArgumentNullException.ThrowIfNull(@event);
        var data = ReleasedV0Keys.Record(@event.Data, $"{@event.Type} {@event.Seq} data");
        var label = $"{@event.Type} {@event.Seq}";
        switch (@event.Type)
        {
            case "agent-preset/selected":
                StringValue(data.Get("agentPreset"), $"{label} agentPreset");
                return;
            case "agent/inbox/spliced":
                Literal(data.Get("target"), ["next-turn", "next-step"], $"{label} target");
                CountValue(data.Get("start"), $"{label} start");
                if (data.Get("removedCount") is not null)
                {
                    CountValue(data.Get("removedCount"), $"{label} removedCount");
                }

                ArrayValue(data.Get("inserted"), $"{label} inserted",
                    (value, itemLabel) => MessageValue(value, $"{label} inserted message", version, MessageRole.User));
                if (data.Get("outcome") is not null)
                {
                    Literal(data.Get("outcome"), ["canceled"], $"{label} outcome");
                }

                return;
            case "approval/asked":
                NonEmptyString(data.Get("id"), $"{label} id");
                NonEmptyString(data.Get("toolName"), $"{label} toolName");
                if (data.Get("callId") is not null)
                {
                    NonEmptyString(data.Get("callId"), $"{label} callId");
                }

                if (data.Get("reason") is not null)
                {
                    StringValue(data.Get("reason"), $"{label} reason");
                }

                return;
            case "approval/decided":
                NonEmptyString(data.Get("id"), $"{label} id");
                Literal(data.Get("outcome"), ["allowed-once", "rejected", "cancelled", "unavailable"], $"{label} outcome");
                return;
            case "approval/policy":
                Literal(data.Get("policy"), ["ask", "never"], $"{label} policy");
                if (data.Get("source") is not null)
                {
                    Literal(data.Get("source"), ["delegation"], $"{label} source");
                }

                return;
            case "assistant/chunk":
                CoordinatePair(data, label);
                StreamChunkValue(data.Get("chunk"), $"{label} chunk");
                return;
            case "assistant/message":
                CoordinatePair(data, label);
                MessageValue(data.Get("message"), $"{label} message", version, MessageRole.Assistant);
                if (data.Get("usage") is not null)
                {
                    TokenUsageValue(data.Get("usage"), $"{label} usage");
                }

                if (data.Get("interrupted") is not null)
                {
                    Literal(data.Get("interrupted"), [SessionJsonBoolean.True], $"{label} interrupted");
                }

                return;
            case "command/done":
                NonEmptyString(data.Get("commandId"), $"{label} commandId");
                Literal(data.Get("kind"), ["success", "error"], $"{label} kind");
                if (data.Get("text") is not null)
                {
                    StringValue(data.Get("text"), $"{label} text");
                }

                if (data.Get("sourceEventSeq") is not null)
                {
                    EarlierSeq(data.Get("sourceEventSeq"), @event.Seq, $"{label} sourceEventSeq");
                }

                return;
            case "command/run":
            {
                NonEmptyString(data.Get("commandId"), $"{label} commandId");
                NonEmptyString(data.Get("name"), $"{label} name");
                if (data.Get("args") is not null)
                {
                    StringValue(data.Get("args"), $"{label} args");
                }

                var source = Exact(data.Get("source"), $"{label} source", ["kind"]);
                Literal(source.Get("kind"), ["user"], $"{label} source kind");
                return;
            }

            case "compaction/start":
            case "compaction/end":
                NonEmptyString(data.Get("compactionId"), $"{label} compactionId");
                if (data.Get("sourceCommandId") is not null)
                {
                    NonEmptyString(data.Get("sourceCommandId"), $"{label} sourceCommandId");
                }

                Nullable(data.Get("turn"), $"{label} turn", (member, memberLabel) => CountValue(member, memberLabel));
                if (data.Get("error") is not null)
                {
                    StringValue(data.Get("error"), $"{label} error");
                }

                return;
            case "compaction/prune":
                ShadowedValue(data, @event.Seq, label);
                return;
            case "compaction/summary":
                if (data.Get("llmStreamCall") is SessionJsonBoolean { Value: true } && data.Get("rawOutput") is null)
                {
                    throw new SessionFormatException($"{label} llmStreamCall requires rawOutput");
                }

                NonEmptyString(data.Get("compactionId"), $"{label} compactionId");
                if (data.Get("sourceCommandId") is not null)
                {
                    NonEmptyString(data.Get("sourceCommandId"), $"{label} sourceCommandId");
                }

                ContentBlocksValue(data.Get("summary"), $"{label} summary", version);
                ShadowedValue(data, @event.Seq, label);
                NonEmptyString(data.Get("provider"), $"{label} provider");
                NonEmptyString(data.Get("model"), $"{label} model");
                if (data.Get("maxTokens") is not null)
                {
                    CountValue(data.Get("maxTokens"), $"{label} maxTokens");
                }

                if (data.Get("usage") is not null)
                {
                    TokenUsageValue(data.Get("usage"), $"{label} usage");
                }

                if (data.Get("rawOutput") is not null)
                {
                    ContentBlocksValue(data.Get("rawOutput"), $"{label} rawOutput", version);
                }

                if (data.Get("llmStreamCall") is not null)
                {
                    Literal(data.Get("llmStreamCall"), [SessionJsonBoolean.True], $"{label} llmStreamCall");
                }

                return;
            case "feedback/record":
                NonEmptyString(data.Get("text"), $"{label} text");
                return;
            case "goal/change":
                GoalChangeValue(data, label);
                return;
            case "hook/invoked":
                CountValue(data.Get("turn"), $"{label} turn");
                NonEmptyString(data.Get("point"), $"{label} point");
                Literal(data.Get("dialect"), ["claude-code", "codex"], $"{label} dialect");
                if (data.Get("matcher") is not null)
                {
                    StringValue(data.Get("matcher"), $"{label} matcher");
                }

                NonEmptyString(data.Get("handlerId"), $"{label} handlerId");
                return;
            case "hook/result":
                CountValue(data.Get("turn"), $"{label} turn");
                NonEmptyString(data.Get("point"), $"{label} point");
                NonEmptyString(data.Get("handlerId"), $"{label} handlerId");
                NonEmptyString(data.Get("decision"), $"{label} decision");
                if (data.Get("exitCode") is not null)
                {
                    SafeIntegerValue(data.Get("exitCode"), $"{label} exitCode");
                }

                if (data.Get("stderrSummary") is not null)
                {
                    StringValue(data.Get("stderrSummary"), $"{label} stderrSummary");
                }

                if (FiniteNumberValue(data.Get("durationMs"), $"{label} durationMs") < 0)
                {
                    throw new SessionFormatException($"{label} durationMs must be non-negative");
                }

                return;
            case "llm/retry":
                NonEmptyString(data.Get("retryId"), $"{label} retryId");
                CoordinatePair(data, label);
                NonEmptyString(data.Get("provider"), $"{label} provider");
                Literal(data.Get("mode"), ["normal", "always"], $"{label} mode");
                NonEmptyString(data.Get("policyKey"), $"{label} policyKey");
                PositiveIntegerValue(data.Get("retry"), $"{label} retry");
                if (data.Get("mode") is SessionJsonString { Value: "normal" })
                {
                    var maxRetries = PositiveIntegerValue(data.Get("maxRetries"), $"{label} maxRetries");
                    if (CountValue(data.Get("retry"), $"{label} retry") > maxRetries)
                    {
                        throw new SessionFormatException($"{label} retry exceeds maxRetries");
                    }
                }
                else if (data.Get("maxRetries") is not null)
                {
                    throw new SessionFormatException($"{label} always mode must omit maxRetries");
                }

                var delayMs = FiniteNumberValue(data.Get("delayMs"), $"{label} delayMs");
                if (delayMs < 0)
                {
                    throw new SessionFormatException($"{label} delayMs must be non-negative");
                }

                if (delayMs > 2_147_483_647)
                {
                    throw new SessionFormatException($"{label} delayMs exceeds the timer range");
                }

                LlmFailureValue(data.Get("failure"), $"{label} failure");
                return;
            case "llm/retry-started":
                NonEmptyString(data.Get("retryId"), $"{label} retryId");
                CoordinatePair(data, label);
                PositiveIntegerValue(data.Get("retry"), $"{label} retry");
                return;
            case "model/selection":
                NonEmptyString(data.Get("provider"), $"{label} provider");
                NonEmptyString(data.Get("model"), $"{label} model");
                if (data.Get("reasoningEffort") is not null)
                {
                    NonEmptyString(data.Get("reasoningEffort"), $"{label} reasoningEffort");
                }

                return;
            case "permission/preset":
                NonEmptyString(data.Get("preset"), $"{label} preset");
                return;
            case "plan/mode":
                BooleanValue(data.Get("active"), $"{label} active");
                return;
            case "request/context":
                NonEmptyString(data.Get("provider"), $"{label} provider");
                NonEmptyString(data.Get("model"), $"{label} model");
                if (data.Get("contextWindow") is not null)
                {
                    PositiveIntegerValue(data.Get("contextWindow"), $"{label} contextWindow");
                }

                return;
            case "request/header":
                RequestHeaderValue(data.Get("header"), $"{label} header");
                Literal(data.Get("reason"), ["initial", "resume", "change", "series"], $"{label} reason");
                if (data.Get("startsSeries") is not null)
                {
                    Literal(data.Get("startsSeries"), [SessionJsonBoolean.True], $"{label} startsSeries");
                }

                return;
            case "sandbox/mode":
                Literal(data.Get("mode"), ["read-only", "workspace-write", "danger-full-access"], $"{label} mode");
                if (data.Get("source") is not null)
                {
                    Literal(data.Get("source"), ["delegation"], $"{label} source");
                }

                return;
            case "schedule/change":
                ScheduleChangeValue(data, label);
                return;
            case "session-log-deepseek/delivery-accepted":
            {
                var acceptedVersion = data.Get("sessionFormatVersion") is null
                    ? 0
                    : CountValue(data.Get("sessionFormatVersion"), $"{label} sessionFormatVersion");
                if (acceptedVersion != version)
                {
                    return;
                }

                NonEmptyString(data.Get("sessionId"), $"{label} sessionId");
                EarlierSeq(data.Get("throughSeq"), @event.Seq, $"{label} throughSeq");
                return;
            }

            case "session/end-seed":
                return;
            case "session/title":
                NonEmptyString(data.Get("title"), $"{label} title");
                SeqArray(data.Get("messageSeqs"), @event.Seq, $"{label} messageSeqs", requireNonEmpty: false);
                TitleSourceValue(data.Get("source"), $"{label} source");
                return;
            case "session/title-llm-request":
                NonEmptyString(data.Get("titleProvider"), $"{label} titleProvider");
                SeqArray(data.Get("messageSeqs"), @event.Seq, $"{label} messageSeqs", requireNonEmpty: true);
                ModelRouteValue(data.Get("route"), $"{label} route");
                StringValue(data.Get("system"), $"{label} system");
                ArrayValue(data.Get("messages"), $"{label} messages",
                    (value, itemLabel) => MessageValue(value, $"{label} message", version, MessageRole.Any));
                PositiveIntegerValue(data.Get("maxTokens"), $"{label} maxTokens");
                return;
            case "step/end":
            case "step/start":
                CoordinatePair(data, label);
                return;
            case "subagent/descriptor":
                SubagentDescriptorValue(data, label);
                return;
            case "subagent/model-selection-policy":
                AllowedModelsValue(data.Get("allowedModels"), $"{label} allowedModels");
                return;
            case "team/member":
                TeamSelector(data, label);
                TeamMemberValue(data.Get("member"), $"{label} member");
                return;
            case "team/message/delivered":
                TeamSelector(data, label);
                NonEmptyString(data.Get("messageId"), $"{label} messageId");
                NonEmptyString(data.Get("targetId"), $"{label} targetId");
                return;
            case "team/message/queued":
                TeamSelector(data, label);
                TeamMessageValue(data.Get("message"), $"{label} message", version);
                return;
            case "team/task":
                TeamSelector(data, label);
                TeamTaskValue(data.Get("task"), $"{label} task");
                return;
            case "todo/write":
                ArrayValue(data.Get("todos"), $"{label} todos", (value, itemLabel) =>
                {
                    var item = Exact(value, itemLabel, ["content", "status"]);
                    StringValue(item.Get("content"), $"{itemLabel} content");
                    Literal(item.Get("status"), ["pending", "in_progress", "completed"], $"{itemLabel} status");
                });
                return;
            case "tool-workflow/agent-end":
                WorkflowIdentity(data, label);
                Literal(data.Get("outcome"), ["completed", "failed", "cancelled"], $"{label} outcome");
                return;
            case "tool-workflow/agent-start":
                WorkflowIdentity(data, label);
                StringValue(data.Get("label"), $"{label} label");
                if (data.Get("phase") is not null)
                {
                    StringValue(data.Get("phase"), $"{label} phase");
                }

                NonEmptyString(data.Get("childId"), $"{label} childId");
                return;
            case "tool-workflow/run-end":
                NonEmptyString(data.Get("runId"), $"{label} runId");
                Literal(data.Get("stopReason"), ["completed", "cancelled", "error"], $"{label} stopReason");
                return;
            case "tool-workflow/run-start":
                NonEmptyString(data.Get("runId"), $"{label} runId");
                NonEmptyString(data.Get("name"), $"{label} name");
                return;
            case "tool/call":
                CoordinatePair(data, label);
                NonEmptyString(data.Get("callId"), $"{label} callId");
                NonEmptyString(data.Get("name"), $"{label} name");
                StringValue(data.Get("arguments"), $"{label} arguments");
                return;
            case "tool/code-dispatch":
            case "tool/code-dispatch-start":
                NonEmptyString(data.Get("rootCallId"), $"{label} rootCallId");
                NonEmptyString(data.Get("parentCallId"), $"{label} parentCallId");
                NonEmptyString(data.Get("subCallId"), $"{label} subCallId");
                NonEmptyString(data.Get("name"), $"{label} name");
                if (@event.Type == "tool/code-dispatch")
                {
                    BooleanValue(data.Get("isError"), $"{label} isError");
                    ContentBlocksValue(data.Get("content"), $"{label} content", version);
                }

                return;
            case "tool/result":
                CoordinatePair(data, label);
                MessageValue(data.Get("message"), $"{label} message", version, MessageRole.Tool);
                if (data.Get("error") is not null)
                {
                    var error = Exact(data.Get("error"), $"{label} error", ["name", "code"]);
                    NonEmptyString(error.Get("name"), $"{label} error name");
                    NonEmptyString(error.Get("code"), $"{label} error code");
                }

                return;
            case "turn/end":
                CountValue(data.Get("turn"), $"{label} turn");
                TurnEndReasonValue(data.Get("reason"), $"{label} reason");
                return;
            case "turn/start":
                CountValue(data.Get("turn"), $"{label} turn");
                return;
            case "user/message":
                MessageValue(data, label, version, MessageRole.User);
                return;
            case "web/deepseek-search-llm-request":
                NonEmptyString(data.Get("endpoint"), $"{label} endpoint");
                NonEmptyString(data.Get("apiVersion"), $"{label} apiVersion");
                DeepSeekSearchBodyValue(data.Get("body"), $"{label} body");
                return;
            default:
                // 上游这里是 v8 ignore：冻结的清单在语义分派之前就拒了未知类型。
                throw new SessionFormatException(
                    $"released payload validator is missing event {ReleasedV0Js.JsonString(new SessionJsonString(@event.Type))}");
        }
    }

    private static SessionJsonObject Exact(
        SessionJsonValue? value,
        string label,
        string[] required,
        string[]? optional = null)
    {
        var record = ReleasedV0Keys.Record(value, label);
        ReleasedV0Keys.Assert(record, required, optional ?? [], label);
        return record;
    }

    private static void StringValue(SessionJsonValue? value, string label)
    {
        if (value is not SessionJsonString)
        {
            throw new SessionFormatException($"{label} must be a string");
        }
    }

    private static void NonEmptyString(SessionJsonValue? value, string label)
    {
        if (value is not SessionJsonString { Value.Length: > 0 })
        {
            throw new SessionFormatException($"{label} must be a non-empty string");
        }
    }

    private static void BooleanValue(SessionJsonValue? value, string label)
    {
        if (value is not SessionJsonBoolean)
        {
            throw new SessionFormatException($"{label} must be a boolean");
        }
    }

    private static long SafeIntegerValue(SessionJsonValue? value, string label) =>
        SessionFormatJson.SafeInteger(value, label);

    private static long CountValue(SessionJsonValue? value, string label) =>
        SessionFormatJson.Count(value, label);

    private static long PositiveIntegerValue(SessionJsonValue? value, string label)
    {
        var result = CountValue(value, label);
        if (result == 0)
        {
            throw new SessionFormatException($"{label} must be positive");
        }

        return result;
    }

    /// <summary>要求一个有限数。</summary>
    /// <param name="value">候选值。</param>
    /// <param name="label">诊断主语。</param>
    /// <returns>数值。</returns>
    /// <remarks>
    /// 上游同时拒 <c>NaN</c>、<c>±Infinity</c> 与 <c>-0</c>。前两者与 <c>-0</c> 在本仓
    /// 造不出来（<see cref="SessionJsonNumber.Of(double)"/> 在构造期就拒了，`C123`），
    /// 所以这里只剩"是不是数字"这一条真正会触发。
    /// </remarks>
    private static double FiniteNumberValue(SessionJsonValue? value, string label) =>
        value is SessionJsonNumber number
            ? number.Value
            : throw new SessionFormatException($"{label} must be a finite number");

    private static void Literal(SessionJsonValue? value, SessionJsonValue[] allowed, string label)
    {
        ArgumentNullException.ThrowIfNull(allowed);
        if (value is not null && allowed.Any(candidate => candidate.DeepEquals(value)))
        {
            return;
        }

        throw new SessionFormatException(
            $"{label} must be one of {string.Join(", ", allowed.Select(ReleasedV0Js.JsString))}");
    }

    private static void Nullable(SessionJsonValue? value, string label, Action<SessionJsonValue?, string> validate)
    {
        if (value is not SessionJsonNull)
        {
            validate(value, label);
        }
    }

    private static SessionJsonArray ArrayValue(
        SessionJsonValue? value,
        string label,
        Action<SessionJsonValue, string> validate)
    {
        if (value is not SessionJsonArray array)
        {
            throw new SessionFormatException($"{label} must be an array");
        }

        for (var index = 0; index < array.Items.Count; index++)
        {
            validate(array.Items[index], $"{label}[{index}]");
        }

        return array;
    }

    private static void CoordinatePair(SessionJsonObject data, string label)
    {
        CountValue(data.Get("turn"), $"{label} turn");
        CountValue(data.Get("step"), $"{label} step");
    }

    private static long EarlierSeq(SessionJsonValue? value, long eventSeq, string label)
    {
        var seq = CountValue(value, label);
        if (seq >= eventSeq)
        {
            throw new SessionFormatException($"{label} must identify an earlier event");
        }

        return seq;
    }

    private static SessionJsonArray SeqArray(
        SessionJsonValue? value,
        long eventSeq,
        string label,
        bool requireNonEmpty)
    {
        var seen = new HashSet<long>();
        var values = ArrayValue(value, label, (member, memberLabel) =>
        {
            var seq = EarlierSeq(member, eventSeq, memberLabel);
            if (!seen.Add(seq))
            {
                throw new SessionFormatException($"{label} repeats seq {seq}");
            }
        });
        if (requireNonEmpty && values.Items.Count == 0)
        {
            throw new SessionFormatException($"{label} must be non-empty");
        }

        return values;
    }

    private static void LlmFailureValue(SessionJsonValue? value, string label)
    {
        var failure = Exact(value, label, ["message", "code"], ["status", "providerRetryAfterMs", "requestId"]);
        NonEmptyString(failure.Get("message"), $"{label} message");
        NonEmptyString(failure.Get("code"), $"{label} code");
        if (failure.Get("status") is not null)
        {
            var status = SafeIntegerValue(failure.Get("status"), $"{label} status");
            if (status < 100 || status > 599)
            {
                throw new SessionFormatException($"{label} status must be 100 through 599");
            }
        }

        if (failure.Get("providerRetryAfterMs") is not null
            && FiniteNumberValue(failure.Get("providerRetryAfterMs"), $"{label} providerRetryAfterMs") <= 0)
        {
            throw new SessionFormatException($"{label} providerRetryAfterMs must be positive");
        }

        if (failure.Get("requestId") is not null)
        {
            NonEmptyString(failure.Get("requestId"), $"{label} requestId");
        }
    }

    private static void TokenUsageValue(SessionJsonValue? value, string label)
    {
        var usage = Exact(
            value,
            label,
            ["inputTokens", "outputTokens"],
            ["totalTokens", "cacheReadTokens", "cacheWriteTokens", "reasoningTokens"]);
        foreach (var (key, member) in usage.Entries)
        {
            CountValue(member, $"{label} {key}");
        }
    }

    private static void ContentBlocksValue(SessionJsonValue? value, string label, long version) =>
        ArrayValue(value, label, (member, memberLabel) => ContentBlockValue(member, memberLabel, version));

    private static void ContentBlockValue(SessionJsonValue value, string label, long version)
    {
        var block = ReleasedV0Keys.Record(value, label);
        switch (block.Get("type"))
        {
            case SessionJsonString { Value: "text" }:
            case SessionJsonString { Value: "reasoning" }:
                ReleasedV0Keys.Assert(block, ["type", "text"], [], label);
                StringValue(block.Get("text"), $"{label} text");
                return;
            case SessionJsonString { Value: "image" }:
                ReleasedV0Keys.Assert(block, ["type", "attachment"], [], label);
                ImageAttachmentValue(block.Get("attachment"), $"{label} attachment");
                return;
            case SessionJsonString { Value: "tool-call" }:
                ReleasedV0Keys.Assert(block, ["type", "id", "name", "arguments"], [], label);
                NonEmptyString(block.Get("id"), $"{label} id");
                NonEmptyString(block.Get("name"), $"{label} name");
                StringValue(block.Get("arguments"), $"{label} arguments");
                return;
            case SessionJsonString { Value: "tool-result" }:
                ReleasedV0Keys.Assert(block, ["type", "toolCallId", "content"], ["isError"], label);
                NonEmptyString(block.Get("toolCallId"), $"{label} toolCallId");
                ContentBlocksValue(block.Get("content"), $"{label} content", version);
                if (block.Get("isError") is not null)
                {
                    BooleanValue(block.Get("isError"), $"{label} isError");
                }

                return;
            default:
                // 未知的块类型只要带一个非空 kind 就放行：那是未来版本新增的块，
                // 它会被原样带走，而不该被旧代码判成损坏。
                NonEmptyString(block.Get("type"), $"{label} type");
                return;
        }
    }

    private static void ImageAttachmentValue(SessionJsonValue? value, string label)
    {
        var attachment = Exact(
            value,
            label,
            ["attachmentId", "mediaType", "bytes", "width", "height"],
            ["name", "originalDimensions"]);
        NonEmptyString(attachment.Get("attachmentId"), $"{label} attachmentId");
        Literal(
            attachment.Get("mediaType"),
            ["image/png", "image/jpeg", "image/webp", "image/gif"],
            $"{label} mediaType");
        CountValue(attachment.Get("bytes"), $"{label} bytes");
        PositiveIntegerValue(attachment.Get("width"), $"{label} width");
        PositiveIntegerValue(attachment.Get("height"), $"{label} height");
        if (attachment.Get("name") is not null)
        {
            StringValue(attachment.Get("name"), $"{label} name");
        }

        if (attachment.Get("originalDimensions") is not null)
        {
            var dimensions = Exact(attachment.Get("originalDimensions"), $"{label} originalDimensions", ["width", "height"]);
            PositiveIntegerValue(dimensions.Get("width"), $"{label} original width");
            PositiveIntegerValue(dimensions.Get("height"), $"{label} original height");
        }
    }

    private static void MessageValue(
        SessionJsonValue? value,
        string label,
        long version,
        MessageRole expected)
    {
        var message = Exact(value, label, ["id", "role", "content", "source"]);
        NonEmptyString(message.Get("id"), $"{label} id");
        var role = expected switch
        {
            MessageRole.Assistant => "assistant",
            MessageRole.User or MessageRole.Tool => "user",
            _ => null,
        };
        if (role is null)
        {
            Literal(message.Get("role"), ["system", "user", "assistant"], $"{label} role");
        }
        else
        {
            Literal(message.Get("role"), [new SessionJsonString(role)], $"{label} role");
        }

        ContentBlocksValue(message.Get("content"), $"{label} content", version);
        var source = ReleasedV0Keys.Record(message.Get("source"), $"{label} source");
        if (version < 2
            && expected == MessageRole.User
            && source.Get("kind") is SessionJsonString { Value: "goal" }
            && source.Get("change") is not null)
        {
            LegacyGoalMessageValue(message, source, label);
        }
        else
        {
            MessageSourceValue(source, $"{label} source", version, expected);
        }

        if (expected == MessageRole.Tool)
        {
            var content = message.Get("content") as SessionJsonArray;
            var block = content is { Items.Count: 1 }
                ? ReleasedV0Keys.Record(content.Items[0], $"{label} tool result")
                : null;
            if (block?.Get("type") is not SessionJsonString { Value: "tool-result" }
                || !Equals(block.Get("toolCallId"), source.Get("callId")))
            {
                throw new SessionFormatException($"{label} must contain exactly one tool-result block");
            }
        }
    }

    private static void LegacyGoalMessageValue(SessionJsonObject message, SessionJsonObject source, string label)
    {
        ReleasedV0Keys.Assert(source, ["kind", "goalId", "revision", "round", "change"], [], $"{label} source");
        NonEmptyString(source.Get("goalId"), $"{label} source goalId");
        PositiveIntegerValue(source.Get("revision"), $"{label} source revision");
        if (source.Get("round") is not SessionJsonNumber { Value: 0 })
        {
            throw new SessionFormatException($"{label} legacy goal source round must be 0");
        }

        var changeValue = source.Get("change");
        var change = ReleasedV0Keys.Record(changeValue, $"{label} source change");
        GoalChangeValue(change, $"{label} source change");
        var cleared = change.Get("operation") is SessionJsonString { Value: "clear" };
        var reference = ReleasedV0Keys.Record(
            cleared ? change.Get("cleared") : change.Get("goal"),
            $"{label} source change ref");
        if (!Equals(source.Get("goalId"), reference.Get("id"))
            || !Equals(source.Get("revision"), reference.Get("revision")))
        {
            throw new SessionFormatException($"{label} legacy goal source does not match its change");
        }

        var payload = new List<KeyValuePair<string, SessionJsonValue>>();
        if (cleared)
        {
            AddPresent(payload, change, "cleared");
            AddPresent(payload, change, "clearedAt");
        }
        else
        {
            AddPresent(payload, change, "goal");
            AddPresent(payload, change, "roundsStarted");
            AddPresent(payload, change, "createdAt");
            AddPresent(payload, change, "updatedAt");
        }

        var expected = new SessionJsonArray(
        [
            ReleasedV0Codecs.Of(
                ("type", new SessionJsonString("text")),
                ("text", new SessionJsonString($"<goal_state>{SessionJsonText.Render(new SessionJsonObject(payload))}</goal_state>"))),
        ]);
        if (message.Get("content") is not { } content || !content.DeepEquals(expected))
        {
            throw new SessionFormatException($"{label} legacy goal content does not match its change");
        }
    }

    private static void AddPresent(
        List<KeyValuePair<string, SessionJsonValue>> entries,
        SessionJsonObject source,
        string key)
    {
        if (source.Get(key) is { } value)
        {
            entries.Add(new(key, value));
        }
    }

    private static void MessageSourceValue(
        SessionJsonValue? value,
        string label,
        long version,
        MessageRole expected)
    {
        var source = ReleasedV0Keys.Record(value, label);
        if (expected == MessageRole.Assistant && source.Get("kind") is not SessionJsonString { Value: "model" })
        {
            throw new SessionFormatException($"{label} must be model source");
        }

        if (expected == MessageRole.Tool && source.Get("kind") is not SessionJsonString { Value: "tool" })
        {
            throw new SessionFormatException($"{label} must be tool source");
        }

        switch (source.Get("kind"))
        {
            case SessionJsonString { Value: "user" }:
                ReleasedV0Keys.Assert(source, ["kind"], ["rpcId", "clientTimeZone"], label);
                if (source.Get("rpcId") is not null)
                {
                    NonEmptyString(source.Get("rpcId"), $"{label} rpcId");
                }

                if (source.Get("clientTimeZone") is not null)
                {
                    NonEmptyString(source.Get("clientTimeZone"), $"{label} clientTimeZone");
                }

                return;
            case SessionJsonString { Value: "plugin" }:
                PluginSourceValue(source, label);
                return;
            case SessionJsonString { Value: "model" }:
                ReleasedV0Keys.Assert(source, ["kind", "provider", "model"], ["replayState"], label);
                NonEmptyString(source.Get("provider"), $"{label} provider");
                NonEmptyString(source.Get("model"), $"{label} model");
                return;
            case SessionJsonString { Value: "tool" }:
                ReleasedV0Keys.Assert(source, ["kind", "callId"], [], label);
                NonEmptyString(source.Get("callId"), $"{label} callId");
                return;
            case SessionJsonString { Value: "agent-instructions" }:
                ReleasedV0Keys.Assert(source, ["kind", "form", "changes"], ["baseline", "baselineIdentity"], label);
                Literal(source.Get("form"), ["instructions"], $"{label} form");
                if (source.Get("baseline") is not null)
                {
                    Literal(source.Get("baseline"), [SessionJsonBoolean.True], $"{label} baseline");
                }

                if (source.Get("baselineIdentity") is not null)
                {
                    NonEmptyString(source.Get("baselineIdentity"), $"{label} baselineIdentity");
                }

                ArrayValue(source.Get("changes"), $"{label} changes", (member, memberLabel) =>
                {
                    var change = Exact(member, memberLabel, ["action", "scope", "path"], ["digest"]);
                    Literal(change.Get("action"), ["set", "replace", "remove"], $"{memberLabel} action");
                    StringValue(change.Get("scope"), $"{memberLabel} scope");
                    StringValue(change.Get("path"), $"{memberLabel} path");
                    if (change.Get("digest") is not null)
                    {
                        StringValue(change.Get("digest"), $"{memberLabel} digest");
                    }
                });
                return;
            case SessionJsonString { Value: "session-reference" }:
                SessionReferenceSourceValue(source, label, version);
                return;
            case SessionJsonString { Value: "team-message" }:
                ReleasedV0Keys.Assert(source, ["kind", "teamId", "messageId", "senderId", "senderName"], [], label);
                foreach (var key in (string[])["teamId", "messageId", "senderId"])
                {
                    NonEmptyString(source.Get(key), $"{label} {key}");
                }

                StringValue(source.Get("senderName"), $"{label} senderName");
                return;
            case SessionJsonString { Value: "goal" }:
                ReleasedV0Keys.Assert(source, ["kind", "goalId", "revision", "round"], [], label);
                NonEmptyString(source.Get("goalId"), $"{label} goalId");
                PositiveIntegerValue(source.Get("revision"), $"{label} revision");
                PositiveIntegerValue(source.Get("round"), $"{label} round");
                return;
            case SessionJsonString { Value: "skill-invocation" }:
                ReleasedV0Keys.Assert(source, ["kind", "name", "form"], [], label);
                NonEmptyString(source.Get("name"), $"{label} name");
                Literal(source.Get("form"), ["instructions"], $"{label} form");
                return;
            case SessionJsonString { Value: "skill-catalog" }:
                ReleasedV0Keys.Assert(source, ["kind", "form", "entries"], ["update"], label);
                Literal(source.Get("form"), ["catalog"], $"{label} form");
                if (source.Get("update") is not null)
                {
                    Literal(source.Get("update"), [SessionJsonBoolean.True], $"{label} update");
                }

                ArrayValue(source.Get("entries"), $"{label} entries", (member, memberLabel) =>
                {
                    var entry = Exact(member, memberLabel, ["name", "description"]);
                    NonEmptyString(entry.Get("name"), $"{memberLabel} name");
                    StringValue(entry.Get("description"), $"{memberLabel} description");
                });
                return;
            case SessionJsonString { Value: "coordinator" }:
            case SessionJsonString { Value: "subagent-report" }:
                ReleasedV0Keys.Assert(source, ["kind", "form", "senderSessionId"], [], label);
                Literal(source.Get("form"), ["relay"], $"{label} form");
                NonEmptyString(source.Get("senderSessionId"), $"{label} senderSessionId");
                return;
            case SessionJsonString { Value: "subagent-settled" }:
                ReleasedV0Keys.Assert(source, ["kind", "form", "summary", "senderSessionId"], [], label);
                Literal(source.Get("form"), ["notice"], $"{label} form");
                StringValue(source.Get("summary"), $"{label} summary");
                NonEmptyString(source.Get("senderSessionId"), $"{label} senderSessionId");
                return;
            case SessionJsonString { Value: "webhook" }:
                ReleasedV0Keys.Assert(
                    source,
                    ["kind", "provider", "source", "deliveryId", "ruleId", "form", "summary"],
                    [],
                    label);
                foreach (var key in (string[])["provider", "source", "deliveryId", "ruleId"])
                {
                    NonEmptyString(source.Get(key), $"{label} {key}");
                }

                Literal(source.Get("form"), ["notice"], $"{label} form");
                StringValue(source.Get("summary"), $"{label} summary");
                return;
            default:
                NonEmptyString(source.Get("kind"), $"{label} kind");
                return;
        }
    }

    private static void PluginSourceValue(SessionJsonObject source, string label)
    {
        var optional = new List<string> { "form", "sections", "summary" };
        if (source.Get("plugin") is SessionJsonString { Value: "compact" })
        {
            optional.Add("compactionId");
            optional.Add("sourceCommandId");
        }

        ReleasedV0Keys.Assert(source, ["kind", "plugin"], optional, label);
        NonEmptyString(source.Get("plugin"), $"{label} plugin");
        if (source.Get("plugin") is SessionJsonString { Value: "compact" })
        {
            NonEmptyString(source.Get("compactionId"), $"{label} compactionId");
            if (source.Get("sourceCommandId") is not null)
            {
                NonEmptyString(source.Get("sourceCommandId"), $"{label} sourceCommandId");
            }
        }

        var form = source.Get("form");
        if (form is null)
        {
            return;
        }

        Literal(form, ["instructions", "catalog", "snapshot", "notice", "relay", "recall"], $"{label} form");
        if (form is SessionJsonString { Value: "snapshot" })
        {
            ArrayValue(source.Get("sections"), $"{label} sections", (member, memberLabel) =>
            {
                var section = Exact(member, memberLabel, ["name", "text"]);
                NonEmptyString(section.Get("name"), $"{memberLabel} name");
                StringValue(section.Get("text"), $"{memberLabel} text");
            });
        }
        else if (source.Get("sections") is not null)
        {
            throw new SessionFormatException($"{label} sections require snapshot form");
        }

        if (form is SessionJsonString { Value: "notice" })
        {
            StringValue(source.Get("summary"), $"{label} summary");
        }
        else if (source.Get("summary") is not null)
        {
            throw new SessionFormatException($"{label} summary requires notice form");
        }
    }

    private static void SessionReferenceSourceValue(SessionJsonObject source, string label, long version)
    {
        ReleasedV0Keys.Assert(source, ["kind", "form", "version", "references"], [], label);
        Literal(source.Get("form"), ["recall"], $"{label} form");
        Literal(source.Get("version"), [1], $"{label} version");
        var expectedInputIndex = 0L;
        var sessionIds = new HashSet<string>(StringComparer.Ordinal);
        var references = ArrayValue(source.Get("references"), $"{label} references", (member, memberLabel) =>
        {
            var reference = Exact(
                member,
                memberLabel,
                [
                    "sessionId", "label", "capturedThroughSeq", "compacted", "originalMessages",
                    "retainedMessages", "omittedMessages", "omittedBytes", "truncated", "inputIndex",
                ],
                version >= 1 ? ["capturedFormatVersion"] : []);
            NonEmptyString(reference.Get("sessionId"), $"{memberLabel} sessionId");
            StringValue(reference.Get("label"), $"{memberLabel} label");
            if (reference.Get("capturedThroughSeq") is not SessionJsonNull)
            {
                CountValue(reference.Get("capturedThroughSeq"), $"{memberLabel} capturedThroughSeq");
            }

            if (reference.Get("capturedFormatVersion") is not null)
            {
                var capturedVersion = CountValue(
                    reference.Get("capturedFormatVersion"),
                    $"{memberLabel} capturedFormatVersion");
                if (capturedVersion < 1 || capturedVersion > version)
                {
                    throw new SessionFormatException(
                        $"{memberLabel} capturedFormatVersion must be between 1 and {version}");
                }
            }

            BooleanValue(reference.Get("compacted"), $"{memberLabel} compacted");
            var original = CountValue(reference.Get("originalMessages"), $"{memberLabel} originalMessages");
            var retained = CountValue(reference.Get("retainedMessages"), $"{memberLabel} retainedMessages");
            var omitted = CountValue(reference.Get("omittedMessages"), $"{memberLabel} omittedMessages");
            var omittedBytes = CountValue(reference.Get("omittedBytes"), $"{memberLabel} omittedBytes");
            var inputIndex = CountValue(reference.Get("inputIndex"), $"{memberLabel} inputIndex");
            var truncated = reference.Get("truncated");
            BooleanValue(truncated, $"{memberLabel} truncated");
            if (retained > original || omitted != original - retained)
            {
                throw new SessionFormatException($"{memberLabel} message counts are inconsistent");
            }

            if ((truncated is SessionJsonBoolean { Value: true }) != (omitted > 0 || omittedBytes > 0))
            {
                throw new SessionFormatException($"{memberLabel} truncated disagrees with omitted content");
            }

            if (inputIndex != expectedInputIndex)
            {
                throw new SessionFormatException($"{label} inputIndex must match reference position");
            }

            expectedInputIndex++;
            var sessionId = ((SessionJsonString)reference.Get("sessionId")!).Value;
            if (!sessionIds.Add(sessionId))
            {
                throw new SessionFormatException($"{label} repeats sessionId {sessionId}");
            }
        });
        if (references.Items.Count == 0)
        {
            throw new SessionFormatException($"{label} references must be non-empty");
        }
    }

    private static void StreamChunkValue(SessionJsonValue? value, string label)
    {
        var chunk = ReleasedV0Keys.Record(value, label);
        switch (chunk.Get("type"))
        {
            case SessionJsonString { Value: "block-start" }:
                ReleasedV0Keys.Assert(chunk, ["type", "index", "blockType"], [], label);
                CountValue(chunk.Get("index"), $"{label} index");
                NonEmptyString(chunk.Get("blockType"), $"{label} blockType");
                return;
            case SessionJsonString { Value: "text-delta" }:
            case SessionJsonString { Value: "reasoning-delta" }:
                ReleasedV0Keys.Assert(chunk, ["type", "index", "text"], [], label);
                CountValue(chunk.Get("index"), $"{label} index");
                StringValue(chunk.Get("text"), $"{label} text");
                return;
            case SessionJsonString { Value: "tool-call-delta" }:
                ReleasedV0Keys.Assert(chunk, ["type", "index", "id", "argumentsDelta"], ["name"], label);
                CountValue(chunk.Get("index"), $"{label} index");
                NonEmptyString(chunk.Get("id"), $"{label} id");
                if (chunk.Get("name") is not null)
                {
                    StringValue(chunk.Get("name"), $"{label} name");
                }

                StringValue(chunk.Get("argumentsDelta"), $"{label} argumentsDelta");
                return;
            case SessionJsonString { Value: "block-end" }:
                ReleasedV0Keys.Assert(chunk, ["type", "index", "block"], [], label);
                CountValue(chunk.Get("index"), $"{label} index");
                ContentBlockValue(chunk.Get("block")!, $"{label} block", 1);
                return;
            case SessionJsonString { Value: "usage" }:
                ReleasedV0Keys.Assert(chunk, ["type", "usage"], [], label);
                TokenUsageValue(chunk.Get("usage"), $"{label} usage");
                return;
            case SessionJsonString { Value: "finish" }:
                ReleasedV0Keys.Assert(chunk, ["type", "reason"], ["replayState"], label);
                FinishReasonValue(chunk.Get("reason"), $"{label} reason");
                if (chunk.Get("replayState") is not null)
                {
                    ReplayEnvelopeValue(chunk.Get("replayState"), $"{label} replayState");
                }

                return;
            default:
                throw new SessionFormatException(
                    $"{label} has unknown stream chunk type {ReleasedV0Js.JsonString(chunk.Get("type"))}");
        }
    }

    private static void FinishReasonValue(SessionJsonValue? value, string label)
    {
        var reason = ReleasedV0Keys.Record(value, label);
        if (reason.Get("kind") is SessionJsonString { Value: "aborted" } or SessionJsonString { Value: "error" })
        {
            ReleasedV0Keys.Assert(reason, ["kind", "failure"], [], label);
            LlmFailureValue(reason.Get("failure"), $"{label} failure");
            return;
        }

        if (reason.Get("kind") is SessionJsonString { Value: "stop" }
            or SessionJsonString { Value: "tool-calls" }
            or SessionJsonString { Value: "max-tokens" })
        {
            ReleasedV0Keys.Assert(reason, ["kind"], [], label);
        }

        NonEmptyString(reason.Get("kind"), $"{label} kind");
    }

    private static void ReplayEnvelopeValue(SessionJsonValue? value, string label)
    {
        var replay = Exact(value, label, ["response"], ["blocks"]);
        if (replay.Get("blocks") is not null and not SessionJsonArray)
        {
            throw new SessionFormatException($"{label} blocks must be an array");
        }
    }

    private static void TurnEndReasonValue(SessionJsonValue? value, string label)
    {
        var reason = ReleasedV0Keys.Record(value, label);
        switch (reason.Get("kind"))
        {
            case SessionJsonString { Value: "completed" }:
            case SessionJsonString { Value: "blocked" }:
            case SessionJsonString { Value: "max-tokens" }:
            case SessionJsonString { Value: "interrupted" }:
                ReleasedV0Keys.Assert(reason, ["kind"], [], label);
                return;
            case SessionJsonString { Value: "aborted" }:
            {
                ReleasedV0Keys.Assert(reason, ["kind", "reason"], [], label);
                var cause = ReleasedV0Keys.Record(reason.Get("reason"), $"{label} abort cause");
                if (cause.Get("kind") is SessionJsonString { Value: "hook" })
                {
                    ReleasedV0Keys.Assert(cause, ["kind", "reason"], [], $"{label} abort cause");
                    StringValue(cause.Get("reason"), $"{label} abort reason");
                }
                else
                {
                    ReleasedV0Keys.Assert(cause, ["kind"], [], $"{label} abort cause");
                    Literal(cause.Get("kind"), ["user", "parent", "disposed", "legacy"], $"{label} abort kind");
                }

                return;
            }

            case SessionJsonString { Value: "error" }:
                ReleasedV0Keys.Assert(reason, ["kind", "error"], [], label);
                LlmFailureValue(reason.Get("error"), $"{label} error");
                return;
            default:
                NonEmptyString(reason.Get("kind"), $"{label} kind");
                return;
        }
    }

    private static void RequestHeaderValue(SessionJsonValue? value, string label)
    {
        var header = Exact(value, label, ["config"], ["adapterDefaults", "system", "tools"]);
        var config = Exact(
            header.Get("config"),
            $"{label} config",
            ["provider", "model"],
            ["reasoningEffort", "temperature", "maxTokens", "stop"]);
        NonEmptyString(config.Get("provider"), $"{label} provider");
        NonEmptyString(config.Get("model"), $"{label} model");
        if (config.Get("reasoningEffort") is not null)
        {
            NonEmptyString(config.Get("reasoningEffort"), $"{label} reasoningEffort");
        }

        if (config.Get("temperature") is not null)
        {
            FiniteNumberValue(config.Get("temperature"), $"{label} temperature");
        }

        if (config.Get("maxTokens") is not null)
        {
            PositiveIntegerValue(config.Get("maxTokens"), $"{label} maxTokens");
        }

        if (config.Get("stop") is not null)
        {
            ArrayValue(config.Get("stop"), $"{label} stop", (member, memberLabel) => StringValue(member, memberLabel));
        }

        if (header.Get("adapterDefaults") is not null)
        {
            var defaults = Exact(
                header.Get("adapterDefaults"),
                $"{label} adapterDefaults",
                [],
                ["reasoningEffort", "maxTokens"]);
            foreach (var (key, marker) in defaults.Entries)
            {
                Literal(marker, [SessionJsonBoolean.True], $"{label} adapterDefaults {key}");
                if (!config.ContainsKey(key))
                {
                    throw new SessionFormatException($"{label} adapter default {key} lacks config value");
                }
            }
        }

        if (header.Get("system") is not null)
        {
            StringValue(header.Get("system"), $"{label} system");
        }

        if (header.Get("tools") is not null)
        {
            ArrayValue(header.Get("tools"), $"{label} tools", (member, memberLabel) => ToolSchemaValue(member, memberLabel));
        }
    }

    private static void ToolSchemaValue(SessionJsonValue value, string label)
    {
        var schema = Exact(value, label, ["name", "description", "parameters"]);
        NonEmptyString(schema.Get("name"), $"{label} name");
        StringValue(schema.Get("description"), $"{label} description");
        ReleasedV0Keys.Record(schema.Get("parameters"), $"{label} parameters");
    }

    private static void ShadowedValue(SessionJsonObject data, long eventSeq, string label)
    {
        var range = Exact(data.Get("shadowedRange"), $"{label} shadowedRange", ["start", "end"]);
        var start = EarlierSeq(range.Get("start"), eventSeq, $"{label} shadowedRange start");
        var end = EarlierSeq(range.Get("end"), eventSeq, $"{label} shadowedRange end");
        var seqs = SeqArray(data.Get("shadowedSeqs"), eventSeq, $"{label} shadowedSeqs", requireNonEmpty: true);
        if (((SessionJsonNumber)seqs.Items[0]).Value != start
            || ((SessionJsonNumber)seqs.Items[^1]).Value != end)
        {
            throw new SessionFormatException($"{label} shadowedRange must match shadowedSeqs endpoints");
        }

        CountValue(data.Get("shadowedTokenCount"), $"{label} shadowedTokenCount");
    }

    private static void GoalChangeValue(SessionJsonObject data, string label)
    {
        Literal(data.Get("kind"), ["goal/change"], $"{label} kind");
        Literal(data.Get("version"), [1], $"{label} version");
        if (data.Get("operation") is SessionJsonString { Value: "clear" })
        {
            ReleasedV0Keys.Assert(data, ["kind", "version", "operation", "cleared", "clearedAt"], [], $"{label} data");
            GoalRefValue(data.Get("cleared"), $"{label} cleared");
            CountValue(data.Get("clearedAt"), $"{label} clearedAt");
            return;
        }

        ReleasedV0Keys.Assert(
            data,
            ["kind", "version", "operation", "goal", "roundsStarted", "createdAt", "updatedAt"],
            [],
            $"{label} data");
        Literal(
            data.Get("operation"),
            ["create", "edit", "pause", "resume", "complete", "block"],
            $"{label} operation");
        GoalSnapshotValue(data.Get("goal"), $"{label} goal");
        CountValue(data.Get("roundsStarted"), $"{label} roundsStarted");
        CountValue(data.Get("createdAt"), $"{label} createdAt");
        CountValue(data.Get("updatedAt"), $"{label} updatedAt");
    }

    private static void GoalRefValue(SessionJsonValue? value, string label)
    {
        var reference = Exact(value, label, ["id", "revision"]);
        NonEmptyString(reference.Get("id"), $"{label} id");
        PositiveIntegerValue(reference.Get("revision"), $"{label} revision");
    }

    private static void GoalSnapshotValue(SessionJsonValue? value, string label)
    {
        var goal = Exact(
            value,
            label,
            ["id", "revision", "objective", "phase", "maxGoalRounds"],
            ["blockedReason"]);
        NonEmptyString(goal.Get("id"), $"{label} id");
        PositiveIntegerValue(goal.Get("revision"), $"{label} revision");
        NonEmptyString(goal.Get("objective"), $"{label} objective");
        Literal(goal.Get("phase"), ["active", "paused", "blocked", "complete"], $"{label} phase");
        PositiveIntegerValue(goal.Get("maxGoalRounds"), $"{label} maxGoalRounds");
        if (goal.Get("phase") is SessionJsonString { Value: "blocked" })
        {
            var reason = Exact(goal.Get("blockedReason"), $"{label} blockedReason", ["code", "message"]);
            NonEmptyString(reason.Get("code"), $"{label} blocked code");
            NonEmptyString(reason.Get("message"), $"{label} blocked message");
        }
        else if (goal.Get("blockedReason") is not null)
        {
            throw new SessionFormatException($"{label} blockedReason requires blocked phase");
        }
    }

    private static void ScheduleChangeValue(SessionJsonObject data, string label)
    {
        Literal(data.Get("version"), [1], $"{label} version");
        if (data.Get("operation") is SessionJsonString { Value: "create" })
        {
            ReleasedV0Keys.Assert(data, ["version", "operation", "schedule"], [], $"{label} data");
            ScheduleRecordValue(data.Get("schedule"), $"{label} schedule");
            return;
        }

        ReleasedV0Keys.Assert(
            data,
            ["version", "operation", "id"],
            data.Get("operation") is SessionJsonString { Value: "dispatch" } ? ["acceptedAt"] : [],
            $"{label} data");
        Literal(data.Get("operation"), ["delete", "dispatch"], $"{label} operation");
        ScheduleIdValue(data.Get("id"), $"{label} id");
        if (data.Get("acceptedAt") is not null)
        {
            InstantValue(data.Get("acceptedAt"), $"{label} acceptedAt");
        }
    }

    private static void ScheduleRecordValue(SessionJsonValue? value, string label)
    {
        var record = ReleasedV0Keys.Record(value, label);
        if (record.Get("kind") is SessionJsonString { Value: "after" })
        {
            ReleasedV0Keys.Assert(record, ["id", "kind", "prompt", "afterSeconds", "scheduledAt"], [], label);
            PositiveIntegerValue(record.Get("afterSeconds"), $"{label} afterSeconds");
        }
        else if (record.Get("kind") is SessionJsonString { Value: "at" })
        {
            ReleasedV0Keys.Assert(record, ["id", "kind", "prompt", "scheduledAt"], [], label);
        }
        else if (record.Get("kind") is SessionJsonString { Value: "every" })
        {
            ReleasedV0Keys.Assert(record, ["id", "kind", "prompt", "everySeconds", "scheduledAt"], [], label);
            var seconds = PositiveIntegerValue(record.Get("everySeconds"), $"{label} everySeconds");
            if (seconds < 300)
            {
                throw new SessionFormatException($"{label} everySeconds must be at least 300");
            }
        }
        else
        {
            throw new SessionFormatException($"{label} has unknown schedule kind");
        }

        ScheduleIdValue(record.Get("id"), $"{label} id");
        NonEmptyString(record.Get("prompt"), $"{label} prompt");
        InstantValue(record.Get("scheduledAt"), $"{label} scheduledAt");
    }

    private static void ScheduleIdValue(SessionJsonValue? value, string label)
    {
        NonEmptyString(value, label);
        var text = ((SessionJsonString)value!).Value;
        if (!string.Equals(ReleasedV0Js.Trim(text), text, StringComparison.Ordinal))
        {
            throw new SessionFormatException($"{label} must not have surrounding whitespace");
        }
    }

    private static void InstantValue(SessionJsonValue? value, string label)
    {
        if (value is not SessionJsonString text
            || !CanonicalInstant.IsMatch(text.Value)
            || !DateTimeOffset.TryParseExact(
                text.Value,
                InstantFormat,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var instant)
            || !string.Equals(instant.ToString(InstantFormat, CultureInfo.InvariantCulture), text.Value, StringComparison.Ordinal))
        {
            throw new SessionFormatException($"{label} must be a canonical UTC instant");
        }
    }

    private const string InstantFormat = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";

    private static void TitleSourceValue(SessionJsonValue? value, string label)
    {
        var source = ReleasedV0Keys.Record(value, label);
        if (source.Get("kind") is SessionJsonString { Value: "provider" })
        {
            ReleasedV0Keys.Assert(source, ["kind", "provider"], ["model"], label);
            NonEmptyString(source.Get("provider"), $"{label} provider");
            if (source.Get("model") is not null)
            {
                ModelRouteValue(source.Get("model"), $"{label} model");
            }

            return;
        }

        ReleasedV0Keys.Assert(source, ["kind"], [], label);
        Literal(source.Get("kind"), ["fallback", "user"], $"{label} kind");
    }

    private static void ModelRouteValue(SessionJsonValue? value, string label)
    {
        var route = Exact(value, label, ["provider", "model"]);
        NonEmptyString(route.Get("provider"), $"{label} provider");
        NonEmptyString(route.Get("model"), $"{label} model");
    }

    private static void SubagentDescriptorValue(SessionJsonObject data, string label)
    {
        Literal(data.Get("version"), [3], $"{label} version");
        NonEmptyString(data.Get("provider"), $"{label} provider");
        if (data.Get("mode") is SessionJsonString { Value: "one-shot" })
        {
            ReleasedV0Keys.Assert(data, ["mode", "version", "provider"], ["label"], $"{label} data");
            if (data.Get("label") is not null)
            {
                StringValue(data.Get("label"), $"{label} label");
            }

            return;
        }

        Literal(data.Get("mode"), ["continuable"], $"{label} mode");
        NonEmptyString(data.Get("label"), $"{label} label");
        foreach (var key in (string[])["agentProvider", "agentModel", "agentReasoningEffort", "persona"])
        {
            if (data.Get(key) is not null)
            {
                NonEmptyString(data.Get(key), $"{label} {key}");
            }
        }

        if ((data.Get("agentProvider") is null) != (data.Get("agentModel") is null))
        {
            throw new SessionFormatException($"{label} agentProvider and agentModel must be paired");
        }

        if (data.Get("toolFilter") is not null)
        {
            var filter = Exact(data.Get("toolFilter"), $"{label} toolFilter", [], ["allow", "deny"]);
            if (filter.Get("allow") is null && filter.Get("deny") is null)
            {
                throw new SessionFormatException($"{label} toolFilter requires allow or deny");
            }

            if (filter.Get("allow") is not null)
            {
                ArrayValue(filter.Get("allow"), $"{label} allow", (member, memberLabel) => NonEmptyString(member, memberLabel));
            }

            if (filter.Get("deny") is not null)
            {
                ArrayValue(filter.Get("deny"), $"{label} deny", (member, memberLabel) => NonEmptyString(member, memberLabel));
            }
        }
    }

    private static void AllowedModelsValue(SessionJsonValue? value, string label)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var routes = ArrayValue(value, label, (member, memberLabel) =>
        {
            var route = Exact(member, memberLabel, ["provider", "model"]);
            NonEmptyString(route.Get("provider"), $"{memberLabel} provider");
            NonEmptyString(route.Get("model"), $"{memberLabel} model");
            var key = $"{(SessionJsonString)route.Get("provider")!}\0{(SessionJsonString)route.Get("model")!}";
            if (!seen.Add(key))
            {
                throw new SessionFormatException($"{label} repeats route {key}");
            }
        });
        if (routes.Items.Count == 0)
        {
            throw new SessionFormatException($"{label} must be non-empty");
        }
    }

    private static void TeamSelector(SessionJsonObject data, string label)
    {
        Literal(data.Get("version"), [1], $"{label} version");
        NonEmptyString(data.Get("teamId"), $"{label} teamId");
    }

    private static void TeamMemberValue(SessionJsonValue? value, string label)
    {
        var member = Exact(
            value,
            label,
            ["id", "name", "description", "provider", "context", "phase"],
            ["error"]);
        NonEmptyString(member.Get("id"), $"{label} id");
        StringValue(member.Get("name"), $"{label} name");
        StringValue(member.Get("description"), $"{label} description");
        StringValue(member.Get("provider"), $"{label} provider");
        Literal(member.Get("context"), ["fresh", "fork"], $"{label} context");
        Literal(member.Get("phase"), ["provisioning", "active", "failed"], $"{label} phase");
        if (member.Get("error") is not null)
        {
            StringValue(member.Get("error"), $"{label} error");
        }
    }

    private static void TeamTaskValue(SessionJsonValue? value, string label)
    {
        var task = Exact(
            value,
            label,
            ["id", "revision", "subject", "description", "status", "blockedBy", "writeScopes"],
            ["ownerId"]);
        NonEmptyString(task.Get("id"), $"{label} id");
        PositiveIntegerValue(task.Get("revision"), $"{label} revision");
        StringValue(task.Get("subject"), $"{label} subject");
        StringValue(task.Get("description"), $"{label} description");
        Literal(task.Get("status"), ["pending", "in_progress", "completed", "deleted"], $"{label} status");
        if (task.Get("ownerId") is not null)
        {
            NonEmptyString(task.Get("ownerId"), $"{label} ownerId");
        }

        ArrayValue(task.Get("blockedBy"), $"{label} blockedBy", (member, memberLabel) => NonEmptyString(member, memberLabel));
        ArrayValue(task.Get("writeScopes"), $"{label} writeScopes", (member, memberLabel) => StringValue(member, memberLabel));
    }

    private static void TeamMessageValue(SessionJsonValue? value, string label, long version)
    {
        var message = Exact(value, label, ["id", "senderId", "senderName", "targetId", "delivery", "content"]);
        foreach (var key in (string[])["id", "senderId", "targetId"])
        {
            NonEmptyString(message.Get(key), $"{label} {key}");
        }

        StringValue(message.Get("senderName"), $"{label} senderName");
        Literal(message.Get("delivery"), ["quiet", "wakeup"], $"{label} delivery");
        ContentBlocksValue(message.Get("content"), $"{label} content", version);
    }

    private static void WorkflowIdentity(SessionJsonObject data, string label)
    {
        NonEmptyString(data.Get("runId"), $"{label} runId");
        PositiveIntegerValue(data.Get("seq"), $"{label} seq");
    }

    private static void DeepSeekSearchBodyValue(SessionJsonValue? value, string label)
    {
        var body = Exact(value, label, ["model", "max_tokens", "messages", "tools"]);
        NonEmptyString(body.Get("model"), $"{label} model");
        PositiveIntegerValue(body.Get("max_tokens"), $"{label} max_tokens");
        var messages = ArrayValue(body.Get("messages"), $"{label} messages", (member, memberLabel) =>
        {
            var message = Exact(member, memberLabel, ["role", "content"]);
            Literal(message.Get("role"), ["user"], $"{memberLabel} role");
            var content = ArrayValue(message.Get("content"), $"{memberLabel} content", (block, blockLabel) =>
            {
                var text = Exact(block, blockLabel, ["type", "text"]);
                Literal(text.Get("type"), ["text"], $"{blockLabel} type");
                StringValue(text.Get("text"), $"{blockLabel} text");
            });
            if (content.Items.Count != 1)
            {
                throw new SessionFormatException($"{memberLabel} content must contain one text block");
            }
        });
        if (messages.Items.Count != 1)
        {
            throw new SessionFormatException($"{label} messages must contain one user message");
        }

        var tools = ArrayValue(body.Get("tools"), $"{label} tools", (member, memberLabel) =>
        {
            var tool = Exact(member, memberLabel, ["type", "name", "max_uses"]);
            Literal(tool.Get("type"), ["web_search_20250305"], $"{memberLabel} type");
            Literal(tool.Get("name"), ["web_search"], $"{memberLabel} name");
            PositiveIntegerValue(tool.Get("max_uses"), $"{memberLabel} max_uses");
        });
        if (tools.Items.Count != 1)
        {
            throw new SessionFormatException($"{label} tools must contain one web search tool");
        }
    }
}
