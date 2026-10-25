namespace Dsh.Session.Format.V0ToV1;

using System.Collections.Frozen;

/// <summary>一个已发布 v0 事件类型在**顶层**允许出现哪些载荷成员（上游 <c>ReleasedV0PayloadDisposition</c>）。</summary>
/// <param name="Required">必须存在的成员。</param>
/// <param name="Optional">额外允许的成员。</param>
/// <param name="Opaque">嵌套表示对所有者不透明、只要求是无损 JSON 的成员。</param>
/// <remarks>
/// <b>三张表都是"精确"的，不是"至少"。</b> 名单之外出现任何键都算坏：多出来的键意味着
/// 写日志的那一版有本构建不认识的语义，而迁移会把它们原样带走——带走一个看不懂的字段
/// 比拒收这份日志危险得多。这条严格性在 v2 起才松开（那时用 <c>ignorable</c> 标记）。
/// </remarks>
public sealed record ReleasedV0PayloadDisposition(
    IReadOnlyList<string> Required,
    IReadOnlyList<string> Optional,
    IReadOnlyList<string> Opaque);

/// <summary>冻结的已发布 v0 事件与载荷成员清单（上游 <c>dispositions.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>51 个类型，一个不多一个不少。</b> 这份清单是"v0 那天到底写了什么"的唯一记录；
/// 它与 <c>Dsh.Session</c> 里 62 项的事件词表**不是**一回事：后者是"本构建认识什么"，
/// 前者是"v0 曾经写过什么"。两者相差的那 11 项正是 v1–v4 陆续加进来的事件。
/// </para>
/// <para>
/// <b><c>Opaque</c> 在本仓是"记录在案但不用检查"的一栏。</b> 上游对每个 opaque 成员做
/// <c>isJsonValue</c> 检查，而本仓的值模型是闭类型——一个 <see cref="SessionJsonValue"/>
/// 在构造期就已经无损，这条检查永远为真（`C123` 的同一条理由）。保留这一栏是为了让
/// "哪些成员是有意不做嵌套语义检查的"这件事留在代码里，而不是靠读 case 分支去猜。
/// </para>
/// </remarks>
public static class ReleasedV0EventDispositions
{
    /// <summary>全部已发布 v0 事件类型及其载荷成员清单。</summary>
    public static IReadOnlyDictionary<string, ReleasedV0PayloadDisposition> All { get; } =
        new Dictionary<string, ReleasedV0PayloadDisposition>(StringComparer.Ordinal)
        {
            ["agent-preset/selected"] = Of(["agentPreset"]),
            ["agent/inbox/spliced"] = Of(
                ["target", "start", "inserted"],
                ["removedCount", "outcome"]),
            ["approval/asked"] = Of(["id", "toolName"], ["callId", "reason"]),
            ["approval/decided"] = Of(["id", "outcome"]),
            ["approval/policy"] = Of(["policy"], ["source"]),
            ["assistant/chunk"] = Of(["turn", "step", "chunk"]),
            ["assistant/message"] = Of(
                ["turn", "step", "message"],
                ["usage", "interrupted"]),
            ["command/done"] = Of(["commandId", "kind"], ["text", "sourceEventSeq"]),
            ["command/run"] = Of(["commandId", "name", "source"], ["args"]),
            ["compaction/end"] = Of(["compactionId", "turn"], ["sourceCommandId", "error"]),
            ["compaction/prune"] = Of(["shadowedRange", "shadowedSeqs", "shadowedTokenCount"]),
            ["compaction/start"] = Of(["compactionId", "turn"], ["sourceCommandId"]),
            ["compaction/summary"] = Of(
                ["compactionId", "summary", "shadowedRange", "shadowedSeqs", "shadowedTokenCount", "provider", "model"],
                ["sourceCommandId", "maxTokens", "usage", "rawOutput", "llmStreamCall"]),
            ["feedback/record"] = Of(["text"]),
            ["goal/change"] = Of(
                ["kind", "version", "operation"],
                ["goal", "roundsStarted", "createdAt", "updatedAt", "cleared", "clearedAt"]),
            ["hook/invoked"] = Of(["turn", "point", "dialect", "handlerId"], ["matcher"]),
            ["hook/result"] = Of(
                ["turn", "point", "handlerId", "decision", "durationMs"],
                ["exitCode", "stderrSummary"]),
            ["llm/retry"] = Of(
                ["retryId", "turn", "step", "provider", "mode", "policyKey", "retry", "delayMs", "failure"],
                ["maxRetries"]),
            ["llm/retry-started"] = Of(["retryId", "turn", "step", "retry"]),
            ["model/selection"] = Of(["provider", "model"], ["reasoningEffort"]),
            ["permission/preset"] = Of(["preset"]),
            ["plan/mode"] = Of(["active"]),
            ["request/context"] = Of(["provider", "model"], ["contextWindow"]),
            ["request/header"] = Of(["header", "reason"], ["startsSeries"]),
            ["sandbox/mode"] = Of(["mode"], ["source"]),
            ["schedule/change"] = Of(["version", "operation"], ["schedule", "id", "acceptedAt"]),
            ["session-log-deepseek/delivery-accepted"] = Of(["sessionId", "throughSeq"]),
            ["session/end-seed"] = Of([]),
            ["session/title"] = Of(["title", "messageSeqs", "source"]),
            ["session/title-llm-request"] = Of(
                ["titleProvider", "messageSeqs", "route", "system", "messages", "maxTokens"]),
            ["step/end"] = Of(["turn", "step"]),
            ["step/start"] = Of(["turn", "step"]),
            ["subagent/descriptor"] = Of(
                ["mode", "version", "provider"],
                ["label", "agentProvider", "agentModel", "agentReasoningEffort", "persona", "toolFilter"]),
            ["subagent/model-selection-policy"] = Of(["allowedModels"]),
            ["team/member"] = Of(["version", "teamId", "member"]),
            ["team/message/delivered"] = Of(["version", "teamId", "messageId", "targetId"]),
            ["team/message/queued"] = Of(["version", "teamId", "message"]),
            ["team/task"] = Of(["version", "teamId", "task"]),
            ["todo/write"] = Of(["todos"]),
            ["tool-workflow/agent-end"] = Of(["runId", "seq", "outcome"]),
            ["tool-workflow/agent-start"] = Of(["runId", "seq", "label", "childId"], ["phase"]),
            ["tool-workflow/run-end"] = Of(["runId", "stopReason"]),
            ["tool-workflow/run-start"] = Of(["runId", "name"]),
            ["tool/call"] = Of(["turn", "step", "callId", "name", "arguments"]),
            ["tool/code-dispatch"] = Of(
                ["rootCallId", "parentCallId", "subCallId", "name", "arguments", "isError", "content"],
                [],
                ["arguments"]),
            ["tool/code-dispatch-start"] = Of(
                ["rootCallId", "parentCallId", "subCallId", "name", "arguments"],
                [],
                ["arguments"]),
            ["tool/result"] = Of(
                ["turn", "step", "message"],
                ["error", "meta"],
                ["meta"]),
            ["turn/end"] = Of(["turn", "reason"]),
            ["turn/start"] = Of(["turn"]),
            ["user/message"] = Of(["role", "id", "content", "source"]),
            ["web/deepseek-search-llm-request"] = Of(["endpoint", "apiVersion", "body"]),
        }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>稳定的已发布 v0 事件类型清单。</summary>
    /// <remarks>
    /// 上游用 <c>Object.keys(...).sort((l, r) =&gt; l.localeCompare(r, 'en'))</c>——ICU 的 en
    /// 排序把 <c>-</c> 与 <c>/</c> 当低权重标点，于是 <c>agent/inbox/spliced</c> 排在
    /// <c>agent-preset/selected</c> 之前；本仓用序数排序（`C128`）。这份清单只作稳定枚举，
    /// 不参与任何判定：查表走 <see cref="All"/>，那里是精确键匹配。
    /// </remarks>
    public static IReadOnlyList<string> Types { get; } =
        [.. All.Keys.Order(StringComparer.Ordinal)];

    private static ReleasedV0PayloadDisposition Of(
        string[] required,
        string[]? optional = null,
        string[]? opaque = null) =>
        new(required, optional ?? [], opaque ?? []);
}

/// <summary>已发布 v0/v1 载荷的成员白名单校验（上游 <c>validation-helpers.ts</c>）。</summary>
public static class ReleasedV0Keys
{
    /// <summary>要求一个普通 JSON 对象。</summary>
    /// <param name="value">候选值。</param>
    /// <param name="label">诊断主语。</param>
    /// <returns>这个对象。</returns>
    /// <exception cref="SessionFormatException">不是对象。</exception>
    public static SessionJsonObject Record(SessionJsonValue? value, string label) =>
        value as SessionJsonObject ?? throw new SessionFormatException($"{label} must be a JSON object");

    /// <summary>要求名单内的每个成员都在，且没有名单外的成员。</summary>
    /// <param name="record">候选对象。</param>
    /// <param name="required">必须存在的成员。</param>
    /// <param name="optional">额外允许的成员。</param>
    /// <param name="label">诊断主语。</param>
    /// <exception cref="SessionFormatException">多了成员，或少了一个必填成员。</exception>
    /// <remarks>
    /// <b>先查多、再查少。</b> 顺序不是风格：一条同时"多一个键又少一个键"的事件，
    /// 上游报的是"多出来的那个"。反过来报"少一个"会让人以为日志是被截断的，
    /// 而真相是写它的是另一版布局。
    /// </remarks>
    public static void Assert(
        SessionJsonObject record,
        IReadOnlyList<string> required,
        IReadOnlyList<string> optional,
        string label)
    {
        ArgumentNullException.ThrowIfNull(record);
        var allowed = new HashSet<string>(required, StringComparer.Ordinal);
        foreach (var key in optional)
        {
            allowed.Add(key);
        }

        foreach (var (key, _) in record.Entries)
        {
            if (!allowed.Contains(key))
            {
                throw new SessionFormatException(
                    $"{label} has unexpected member {SessionJsonText.Render(new SessionJsonString(key))}");
            }
        }

        foreach (var key in required)
        {
            if (!record.ContainsKey(key))
            {
                throw new SessionFormatException(
                    $"{label} lacks required member {SessionJsonText.Render(new SessionJsonString(key))}");
            }
        }
    }
}
