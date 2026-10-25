namespace Dsh.Session.Format.V3ToV4;

using Dsh.Session.Format;

/// <summary>v3 的词表，与"未知但可忽略"事件的命名空间化（上游 <c>extension-identities.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>这张表是冻结的 58 项，不跟着当前会话的事件表变。</b> 上游那行注释说得很直白：
/// <c>This historical list must not inherit additions or removals from the current Session event list</c>。
/// 它回答"v3 的读者认识什么"，而"v4 的读者认识什么"是另一张表（由调用方传进来的
/// <c>knownEventTypes</c>）。把两者合成一张，会让"新增了一个事件类型"这件无关的事
/// 悄悄改变旧日志的可读性。
/// </para>
/// <para>
/// <b>注意 <c>developer/message</c> 不在表里。</b> v4 才有这个事件；v3 日志里出现它就是
/// "v3 读不懂的东西"，所以迁移路径会拒收（除非它带 <c>ignorable</c>，那时它变成
/// <c>plugin:developer/message</c>）。这不是遗漏，是这一代最重要的判据之一。
/// </para>
/// <para>
/// <b>可忽略的未知事件只改类型名，不动别的键。</b> v3 的准入从来没检查过它们的
/// <c>sourceEventSeqs</c> 与 <c>surfaceOp</c>，v4 也不解释这两样——所以搬过去时
/// **只有 <c>seq</c> 会变**。要是顺手把引用也重映射一遍，就等于对一段从没被理解过的
/// 载荷做形态假设。
/// </para>
/// </remarks>
public static class V4ExtensionIdentities
{
    /// <summary>v3 的读者认识的事件类型（快照，58 项）。</summary>
    public static IReadOnlySet<string> ReleasedV3EventTypes { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "agent-preset/selected",
        "agent/inbox/spliced",
        "approval/asked",
        "approval/decided",
        "approval/policy",
        "assistant/attempt",
        "assistant/message",
        "command/done",
        "command/run",
        "compaction/end",
        "compaction/prune",
        "compaction/start",
        "compaction/summary",
        "deliverables/presented",
        "feedback/message-delete",
        "feedback/message-put",
        "feedback/record",
        "goal/change",
        "hook/invoked",
        "hook/result",
        "image/offload",
        "llm/retry",
        "llm/retry-started",
        "model/selection",
        "permission/preset",
        "plan/mode",
        "request/context",
        "request/header",
        "sandbox/mode",
        "schedule/change",
        "session-log-deepseek/delivery-accepted",
        "session/end-seed",
        "session/title",
        "session/title-llm-request",
        "step/end",
        "step/start",
        "subagent/catalog",
        "subagent/descriptor",
        "subagent/model-selection-policy",
        "system/message",
        "team/member",
        "team/message/delivered",
        "team/message/queued",
        "team/task",
        "todo/write",
        "tool-workflow/agent-end",
        "tool-workflow/agent-start",
        "tool-workflow/run-end",
        "tool-workflow/run-start",
        "tool/call",
        "tool/ptc-dispatch",
        "tool/ptc-dispatch-start",
        "tool/result",
        "turn/end",
        "turn/start",
        "user/message",
        "web/deepseek-search-llm-request",
        "workspace/changes",
    };

    /// <summary>把 v3 读不懂的可忽略事件推进一个命名空间。</summary>
    /// <param name="event">v3 的原始事件。</param>
    /// <returns>同一个实例，或一条只换了 <c>type</c> 的可忽略事件。</returns>
    public static SessionFormatEvent NamespaceOpaqueEvent(SessionFormatEvent @event)
    {
        ArgumentNullException.ThrowIfNull(@event);
        return @event.Get("ignorable") is SessionJsonBoolean { Value: true }
            && !ReleasedV3EventTypes.Contains(@event.Type)
            ? @event.WithType("plugin:" + @event.Type).With("ignorable", SessionJsonBoolean.True)
            : @event;
    }
}
