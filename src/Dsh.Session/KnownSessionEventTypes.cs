namespace Dsh.Session;

using System.Collections.Frozen;

/// <summary>本仓这个构建认识的事件词表（上游 <c>KNOWN_SESSION_EVENT_TYPES</c>）。</summary>
/// <remarks>
/// <para>
/// <b>这不是"本包声明的事件"，而是"全仓并集"。</b> 上游那个文件由
/// <c>scripts/gen-persistence-catalog.ts</c> 生成：它把所有包通过
/// <c>declare module '@deepseek-ai/dsh-session'</c> 合并进 <c>SessionEventMap</c>
/// 的类型名扫出来，得到 62 个（本包的 14 个只占其中一部分，其余来自
/// retry、compaction、approval、team、tool-workflow 等插件包）。
/// </para>
/// <para>
/// <b>它为什么必须是一个独立集合。</b> 持久化读路径遇到不在这个集合里的
/// <c>type</c> 时，只有在事件带 <see cref="SessionEvent.Ignorable"/> 标记的情况下
/// 才能跳过；否则**必须拒绝重建整个会话**。这样一份"由更新的 harness 写下的"
/// 日志不会被静默读成一个缺了关键事件的会话。
/// </para>
/// <para>
/// <b>本仓的落法与上游的差别（`C110`）。</b> 上游靠类型合并让插件事件"有类型"；
/// 本仓没有跨程序集类型合并，插件事件走 <see cref="UnknownSessionEvent"/>。
/// 于是这个集合在本仓多了一层用法：它同时是"哪些 <c>type</c> 允许被读成
/// <see cref="UnknownSessionEvent"/> 而不算越界"的判据。
/// </para>
/// <para>
/// <b>用 <see cref="FrozenSet{T}"/> 而不是 <see cref="HashSet{T}"/>。</b>
/// 后者虽然被声明成 <see cref="IReadOnlySet{T}"/>，但调用方一句
/// <c>as ICollection&lt;string&gt;</c> 就能把它改掉——而这是一个全局词表，
/// 改它等于改"本仓能读哪些日志"。<c>FrozenSet</c> 的 <c>IsReadOnly</c> 为真、
/// 写入直接抛，而且读更快（它本来就是为读多写零准备的）。
/// </para>
/// <para>
/// <b>与上游同步的方式：逐字抄。</b> 上游那个文件是生成的，本仓是手写的，
/// 所以两侧可能漂。一条测试断言"本仓的 14 个核心事件全在这里"与"总数是 62"，
/// 只能防住"漏抄自己的"与"整批变少"，防不住"上游新增了一个插件事件"——
/// 那是同步任务，不是测试能解决的（与 `N009` 的 MAF 基线同性质）。
/// </para>
/// </remarks>
public static class KnownSessionEventTypes
{
    /// <summary>本构建认识的全部事件类型名（62 个）。</summary>
    public static IReadOnlySet<string> All { get; } = new HashSet<string>(StringComparer.Ordinal)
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
        "developer/message",
        "feedback/message-delete",
        "feedback/message-put",
        "feedback/record",
        "goal/change",
        "hook/invoked",
        "hook/result",
        "image/offload",
        "job/registered",
        "job/settled",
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
        "working-directory/change",
        "workspace/changes",
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>模型可见效果需要一个显式纯解释器的事件类型。</summary>
    /// <remarks>
    /// 目前只有 <c>image/offload</c>：它改变的是"模型看到的是图片本身还是卸载后的句柄"，
    /// 而这个改写**不能**从事件负载直接推出——必须有一个解释器把"这张图被卸载了"
    /// 翻译成对历史内容的修改。把它列出来是为了让"派生历史"那条路径知道
    /// 哪些事件需要额外一遍处理，而不是默认所有事件都只做直接投影。
    /// </remarks>
    public static IReadOnlySet<string> MessageProjection { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "image/offload",
    }.ToFrozenSet(StringComparer.Ordinal);
}
