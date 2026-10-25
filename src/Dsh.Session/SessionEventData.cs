namespace Dsh.Session;

using Dsh.Ai;

/// <summary>会话日志的逻辑格式版本（上游 <c>SESSION_FORMAT_VERSION</c>）。</summary>
/// <remarks>
/// <para>
/// 上游的类型是 <c>typeof SESSION_FORMAT_VERSION</c>，也就是**字面量 4 的类型**——
/// 于是"给 <c>version</c> 写 3"在编译期就不成立。本仓用常量表达同一件事：
/// <see cref="SessionHeader.Version"/> 是只读计算属性，没有 setter。
/// </para>
/// <para>
/// 上游 <c>types.ts</c> 的长注释说明了这个数字的语义：单一单调整数、没有主次版本；
/// 只有当**现有判别字段无法阻止错误解释**时才允许 +1，"结构上不一样"本身不足以升级。
/// 迁移链（v0→v4）是 <c>N013</c>，未闭合。
/// </para>
/// </remarks>
public static class SessionFormats
{
    /// <summary>当前逻辑格式版本。</summary>
    public const int Version = 4;
}

/// <summary>一条消息类事件如何进入有序表面（上游 <c>SurfaceOp</c>）。</summary>
/// <remarks>
/// <para>
/// 上游是 <c>'append' | { op: 'replace', startSeq, endSeq }</c>。本仓落成
/// <see cref="readonly record struct"/>，用 <see cref="IsReplace"/> 判别：
/// <c>default(SurfaceOp)</c> 就是 <see cref="Append"/>，没有第三个状态。
/// </para>
/// <para>
/// <b><c>replace</c> 的两端都必须是当前表面里的节点。</b> 这条约束不在这里检查——
/// 它需要看表面状态，属于 <c>surface</c>（B3.1c）。这里只表达"要替换哪一段"。
/// </para>
/// </remarks>
public readonly record struct SurfaceOp
{
    private SurfaceOp(bool isReplace, SessionSeq startSeq, SessionSeq endSeq)
    {
        IsReplace = isReplace;
        StartSeq = startSeq;
        EndSeq = endSeq;
    }

    /// <summary>追加到表尾——用户、助手与工具消息的正常路径。</summary>
    public static SurfaceOp Append { get; } = default;

    /// <summary>是否替换（否则追加）。</summary>
    public bool IsReplace { get; }

    /// <summary>被替换的第一个表面节点的序号；追加时无意义。</summary>
    public SessionSeq StartSeq { get; }

    /// <summary>被替换的最后一个表面节点的序号（含）；追加时无意义。</summary>
    public SessionSeq EndSeq { get; }

    /// <summary>造一个替换操作。</summary>
    /// <param name="startSeq">起点（含）。</param>
    /// <param name="endSeq">终点（含）。</param>
    /// <returns>替换操作。</returns>
    /// <remarks>
    /// <c>startSeq == endSeq</c> 表示替换单个节点——上游明确允许，所以这里不拒绝。
    /// "两端必须已存在"与"被遮蔽的节点必须全部出现在 <c>sourceEventSeqs</c> 里"
    /// 都是表面层的约束。
    /// </remarks>
    public static SurfaceOp Replace(SessionSeq startSeq, SessionSeq endSeq) => new(true, startSeq, endSeq);

    /// <inheritdoc />
    public override string ToString() => IsReplace ? $"replace({StartSeq.Value}..{EndSeq.Value})" : "append";
}

/// <summary>一个活跃的 agent 驱动器为什么被取消（上游 <c>AgentCancelCause</c>）。</summary>
public abstract record AgentCancelCause
{
    /// <summary>上游的判别字段值。</summary>
    public abstract string Kind { get; }
}

/// <summary>用户在终端按了中断。</summary>
public sealed record UserAgentCancel : AgentCancelCause
{
    /// <inheritdoc />
    public override string Kind => "user";
}

/// <summary>父会话取消了这个子 agent。</summary>
public sealed record ParentAgentCancel : AgentCancelCause
{
    /// <inheritdoc />
    public override string Kind => "parent";
}

/// <summary>一个钩子要求取消，并给出了理由。</summary>
/// <param name="Reason">钩子给出的可读理由。</param>
public sealed record HookAgentCancel(string Reason) : AgentCancelCause
{
    /// <inheritdoc />
    public override string Kind => "hook";
}

/// <summary>会话被释放。</summary>
public sealed record DisposedAgentCancel : AgentCancelCause
{
    /// <inheritdoc />
    public override string Kind => "disposed";
}

/// <summary>落盘的取消原因，包含"原始粗粒度记录没有携带原因"的导入日志。</summary>
/// <remarks>
/// 上游是 <c>AgentCancelCause | { kind: 'legacy' }</c>。本仓把 <c>legacy</c> 也做成
/// 一个 <see cref="AgentCancelCause"/> 的子类，于是"耐久原因"与"活跃原因"是同一套类型
/// ——这两个集合在多一处成员时**不需要两张表**，而两张表迟早会漂。
/// </remarks>
public sealed record LegacyAgentCancel : AgentCancelCause
{
    /// <inheritdoc />
    public override string Kind => "legacy";
}

/// <summary>一次回合为什么结束（上游 <c>TurnEndReason</c> 的七个变体）。</summary>
/// <remarks>
/// <para>
/// 上游是可合并扩展的 <c>TurnEndReasonMap</c>：插件可以往那个 map 里加自己的变体。
/// 本仓没有跨程序集类型合并，所以这里落成**封闭的七个子类**。
/// 这是 `C110`：插件想加回合结束原因，只能改这里的源码，不能从自己的工程里扩展。
/// </para>
/// <para>
/// 为什么接受这个封闭：<c>turn/end.reason</c> 会进落盘日志，读日志的一方必须
/// 认得每一个 <c>kind</c> 才能决定"这个回合算成功还是失败"。开放给外部程序集
/// 就意味着"写进日志的判别值可能是本仓不认识的"，而那个方向只能靠 <c>ignorable</c>
/// 兜底——但 <c>turn/end</c> 恰恰是不能忽略的那一类（忽略之后回合永远不闭合）。
/// </para>
/// </remarks>
public abstract record TurnEndReason
{
    /// <summary>上游的判别字段值。</summary>
    public abstract string Kind { get; }
}

/// <summary>回合正常完成。</summary>
public sealed record CompletedTurnEnd : TurnEndReason
{
    /// <inheritdoc />
    public override string Kind => "completed";
}

/// <summary>取消请求打断了活跃回合。</summary>
/// <param name="Reason">
/// 取消的耐久原因。类型是 <see cref="AgentCancelCause"/>，也就是**包含** <see cref="LegacyAgentCancel"/>
/// ——上游的 <c>TurnEndCancelCause</c> 正是 <c>AgentCancelCause | { kind: 'legacy' }</c>。
/// 代价是活跃取消那一侧也接受 <c>legacy</c>：C# 单继承下没法让五个变体同时属于两个基类，
/// 而拆成两套枚举会让"两个集合的成员"迟早漂开。多出来的那个组合不会自己出现
/// （只有导入旧日志的路径会造 <see cref="LegacyAgentCancel"/>）。
/// </param>
public sealed record AbortedTurnEnd(AgentCancelCause Reason) : TurnEndReason
{
    /// <inheritdoc />
    public override string Kind => "aborted";
}

/// <summary>回合被策略拦住（审批拒绝、权限不足等），不是失败。</summary>
public sealed record BlockedTurnEnd : TurnEndReason
{
    /// <inheritdoc />
    public override string Kind => "blocked";
}

/// <summary>回合失败；<paramref name="Error"/> 恒为结构化事实。</summary>
/// <param name="Error">
/// <c>LlmError</c> 的原样事实，或从任意异常压平出来的
/// <c>{ message: errorChain(error), code: 'UNKNOWN' }</c>。
/// </param>
public sealed record ErrorTurnEnd(LlmFailure Error) : TurnEndReason
{
    /// <inheritdoc />
    public override string Kind => "error";
}

/// <summary>至少一步触到了输出 token 上限（即使插件接着把回合跑完了）。</summary>
public sealed record MaxTokensTurnEnd : TurnEndReason
{
    /// <inheritdoc />
    public override string Kind => "max-tokens";
}

/// <summary>崩溃遗留的回合被事后关闭；只有恢复期与冷读会合成这个标记。</summary>
public sealed record InterruptedTurnEnd : TurnEndReason
{
    /// <inheritdoc />
    public override string Kind => "interrupted";
}

/// <summary>fork 种子在源会话的未闭合回合里切了一刀，于是把这个回合关掉。</summary>
public sealed record ForkedTurnEnd : TurnEndReason
{
    /// <inheritdoc />
    public override string Kind => "forked";
}

/// <summary><c>tool/result</c> 里那个**不进模型内容**的失败身份与理由。</summary>
/// <param name="Name">错误类名（例如 <c>ToolOutcomeUnknownError</c>）。</param>
/// <param name="Code">稳定的机器可路由码（例如 <c>TOOL_OUTCOME_UNKNOWN</c>）。</param>
/// <param name="Reason">给用户看的可读原因；不随消息发给模型。</param>
/// <remarks>
/// 只有当题述消息的 <c>IsError</c> 为真时才允许出现——上游把这条写成了注释里的
/// "allowed only when the message has <c>isError: true</c>"，是 <c>Session.append</c>
/// 运行期校验的一部分。本仓的校验点同样在 append 一侧（B3.1c）。
/// </remarks>
public sealed record ToolResultError(string Name, string Code, string? Reason = null);

/// <summary>一条已解析模型路由的注册绑定元数据（上游 <c>RequestContext</c>）。</summary>
/// <param name="Provider">这条元数据属于哪个已注册的 provider 路由。</param>
/// <param name="Model">provider 自有的模型 id。</param>
/// <param name="ContextWindow">请求 + 响应的上下文总容量（token）；provider 会宣告时才有。</param>
/// <param name="SystemPromptUpdate">
/// 路由把任意位置的**最新** <c>system</c> 消息当作有效系统提示词时为
/// <see cref="Dsh.Ai.SystemPromptUpdate.InHistory"/>；否则缺席。
/// </param>
/// <remarks>
/// 这份快照**不参与**请求头重建、也不参与 <see cref="SessionRequestHeader.HeaderEquals"/>：
/// 它记录的是"这个路由当时被认为能做什么"，而能力判定必须用绑定好的 prepared call
/// 自身的能力，不是这份更早的快照。写错方向的后果是"重启后按旧能力重放"。
/// </remarks>
public sealed record RequestContext(
    string Provider,
    string Model,
    long? ContextWindow = null,
    SystemPromptUpdate? SystemPromptUpdate = null);

/// <summary>会话的不可变存储元数据，留在对话事件日志之外（上游 <c>SessionHeader</c>）。</summary>
/// <remarks>
/// <para>
/// <b><see cref="Version"/> 没有 setter，也不在 <c>required</c> 名单里。</b>
/// 上游那个字段的类型是字面量 <c>4</c>，写不出别的值；本仓用只读计算属性表达同一件事，
/// 于是"从磁盘读到一个 version: 3 的头"必须在更早的迁移链里就被处理掉（`N013`），
/// 而不是被这个类型默默接住。
/// </para>
/// <para>
/// <b><see cref="IsSubagentOrigin"/> 只有两态。</b> 上游是
/// <c>origin?: 'subagent'</c>——类型里只有一个合法字面量，加缺席两种状态。
/// 本仓写成 <see cref="bool"/> 而不是 <see cref="string"/>：一个字符串字段会允许
/// <c>"subagent"</c> 之外的任意取值，而"origin 是别的什么"这件事上游表达不出来。
/// </para>
/// </remarks>
public sealed record SessionHeader
{
    /// <summary>当前逻辑格式版本。</summary>
    public int Version => SessionFormats.Version;

    /// <summary>会话 id（与 <c>Session</c> 自身的 id 相同）。</summary>
    public required SessionId Id { get; init; }

    /// <summary>会话创建时刻的非负安全整数 Unix 毫秒。</summary>
    public required long CreatedAt { get; init; }

    /// <summary>创建会话时的绝对工作目录（如果有）。</summary>
    public string? Cwd { get; init; }

    /// <summary>这个会话是从哪个会话 fork 出来的（种子血缘）。</summary>
    public SessionId? ParentSession { get; init; }

    /// <summary>这个会话是否含有一段 fork 继承来的事件前缀。</summary>
    /// <remarks>
    /// 前缀的**确切长度**是 <c>Session</c> 的状态，不是头的元数据
    /// （它随 <c>session/end-seed</c> 的标记位置走）。
    /// </remarks>
    public required bool IsSeeded { get; init; }

    /// <summary>是否为子 agent 而建（上游 <c>origin: 'subagent'</c>）。</summary>
    /// <remarks>
    /// 这是**展示用**分类，不证明这个子会话还能继续跑。
    /// </remarks>
    public bool IsSubagentOrigin { get; init; }

    /// <summary>委派深度：顶层会话缺席（视为零），子 agent 是父深度 + 1。</summary>
    /// <remarks>
    /// <b>必须落盘。</b> 只存在于运行时的深度会在"恢复一个子会话"时被重置成顶层，
    /// 于是递归预算复活一次——而重建出来的会话看起来完全正常。
    /// </remarks>
    public long? DelegationDepth { get; init; }

    /// <summary>这个会话的 agent 由哪个预设组合出来（部署按会话组合时）。</summary>
    /// <remarks>
    /// <b>必须持久化。</b> 预设决定了这个会话的工具与提示词；恢复时用了另一套组合，
    /// 就会重放一段模型已经无法应对的历史。
    /// </remarks>
    public string? AgentPreset { get; init; }
}

/// <summary>为什么用一个未闭合的回合被合成事件关闭（上游 <c>OpenTurnCloseCause</c>）。</summary>
/// <remarks>
/// 原因同时决定三件事：合成的 <c>turn/end</c> 用哪个 reason、合成错误工具结果的
/// **模型可见措辞**、以及合成消息 id 的确定性前缀。两个原因共用错误码
/// （<c>TOOL_NOT_STARTED</c> / <c>TOOL_OUTCOME_UNKNOWN</c>）——它们陈述的是同一个
/// 关于"调用生命周期记录到了哪一步"的事实。
/// </remarks>
public enum OpenTurnCloseCause
{
    /// <summary>对一份已落盘日志做崩溃恢复。</summary>
    Interrupted,

    /// <summary>fork 种子在源会话未闭合的回合里切开。</summary>
    Forked,
}
