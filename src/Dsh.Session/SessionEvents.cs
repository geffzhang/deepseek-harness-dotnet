namespace Dsh.Session;

using Dsh.Ai;

/// <summary>会话事件的类型名（上游 <c>SessionEventMap</c> 的键）。</summary>
/// <remarks>
/// 这些字符串进落盘日志，是**契约**。写成常量而不是内联字面量，是为了让
/// <c>KNOWN_SESSION_EVENT_TYPES</c> 与事件类引用同一份取值——两处各写一遍，
/// 迟早有一处被改而另一处没改，症状是"写出去的日志自己读不回来"。
/// </remarks>
public static class SessionEventTypes
{
    /// <summary>开一个回合。</summary>
    public const string TurnStart = "turn/start";

    /// <summary>关一个回合。</summary>
    public const string TurnEnd = "turn/end";

    /// <summary>开一步（一次模型调用加它请求的工具执行）。</summary>
    public const string StepStart = "step/start";

    /// <summary>关一步。</summary>
    public const string StepEnd = "step/end";

    /// <summary>模型可见表面上的一条用户角色消息。</summary>
    public const string UserMessage = "user/message";

    /// <summary>一步之内被接纳的增量 agent 会话变更。</summary>
    public const string DeveloperMessage = "developer/message";

    /// <summary>模型可见表面上的系统提示词。</summary>
    public const string SystemMessage = "system/message";

    /// <summary>一步装配好的助手消息（派生历史用它）。</summary>
    public const string AssistantMessage = "assistant/message";

    /// <summary>一次没有提交任何表面消息的模型尝试。</summary>
    public const string AssistantAttempt = "assistant/attempt";

    /// <summary>模型请求一次工具调用。</summary>
    public const string ToolCall = "tool/call";

    /// <summary>一次已完成的工具调用在模型侧的结果。</summary>
    public const string ToolResult = "tool/result";

    /// <summary>下一次请求的完整头。</summary>
    public const string RequestHeader = "request/header";

    /// <summary>下一次请求的路由元数据。</summary>
    public const string RequestContext = "request/context";

    /// <summary>把继承/恢复来的历史与之后的活工作分开。</summary>
    public const string SessionEndSeed = "session/end-seed";

    /// <summary>会话的沙箱模式被切换过（只进日志，不进模型可见表面）。</summary>
    public const string SandboxMode = "sandbox/mode";

    /// <summary>一次审批提问被记下来（只进日志，不进模型可见表面；与它后面的 <see cref="ApprovalDecided"/> 配成一对）。</summary>
    public const string ApprovalAsked = "approval/asked";

    /// <summary>一次审批提问的结局（与 <see cref="ApprovalAsked"/> 同一个 id）。</summary>
    public const string ApprovalDecided = "approval/decided";

    /// <summary>会话的审批策略被切换过（只进日志，不进模型可见表面）。</summary>
    public const string ApprovalPolicy = "approval/policy";

    /// <summary>会话的有效工作目录发生耐久变更（上游 <c>working-directory/change</c>）。</summary>
    public const string WorkingDirectoryChange = "working-directory/change";

    /// <summary>一次对代理待处理输入列表的规范化改动。</summary>
    /// <remarks>
    /// <b>它不在上游本包的事件表里，而在 <c>dsh-agent</c> 的模块增强里</b>（`C236`）：
    /// 上游让插件包往 <c>SessionEventMap</c> 里合并声明，本仓没有跨程序集类型合并，
    /// 于是事件与判别值一起落在这里，JSON 桥才有东西可编。
    /// </remarks>
    public const string AgentInboxSpliced = "agent/inbox/spliced";
}

/// <summary>一条日志条目为什么算"消息类事件"——它产生 LLM 消息、能进有序表面。</summary>
/// <remarks>
/// 上游用条件类型保证：这五种事件**必须**带 <c>surfaceOp</c>，其余事件**禁止**带。
/// 本仓把它落在继承结构上（<see cref="SurfaceSessionEvent"/>），于是同样的事实在
/// 类型系统里成立，而不是靠运行时校验。
/// </remarks>
public static class SurfaceEventTypes
{
    /// <summary>系统提示词。</summary>
    public const string SystemMessage = SessionEventTypes.SystemMessage;

    /// <summary>增量 agent 变更。</summary>
    public const string DeveloperMessage = SessionEventTypes.DeveloperMessage;

    /// <summary>用户消息。</summary>
    public const string UserMessage = SessionEventTypes.UserMessage;

    /// <summary>助手消息。</summary>
    public const string AssistantMessage = SessionEventTypes.AssistantMessage;

    /// <summary>工具结果。</summary>
    public const string ToolResult = SessionEventTypes.ToolResult;
}

/// <summary>会话日志里的一条不可变条目（上游 <c>SessionEvent</c>）。</summary>
/// <remarks>
/// <para>
/// <b>按 <c>type</c> 判别的联合，不是 <c>type</c> 与 <c>data</c> 各自独立。</b>
/// 上游那句注释写得很明确："so <c>switch (event.type)</c> narrows <c>event.data</c>
/// without casts"。本仓落成抽象基类 + 具名子类：`switch` 到子类之后，
/// 载荷就是子类自己的字段，不需要向下转型，也不存在"判别字段与载荷不匹配"的非法组合。
/// </para>
/// <para>
/// <b><see cref="Ignorable"/> 默认是 <see langword="false"/>。</b> 上游的语义是
/// "读一方遇到不认识的 <c>type</c> 时，带这个标记可以安全跳过；不带就必须**拒绝**重建整个会话"。
/// 默认值的方向是刻意选的：忘记标会**过度拒绝**（不便），而反过来会静默恢复一个
/// 被掏空的会话。
/// </para>
/// </remarks>
public abstract record SessionEvent
{
    /// <summary>会话内的单调整数序号；由 <see cref="Session.Append{T}"/> 赋值。</summary>
    /// <remarks>
    /// <para>
    /// <b>这里没有 <c>required</c>，是刻意的。</b> 上游把"外壳"<c>{type, seq, time, data}</c>
    /// 与"载荷"<c>data</c> 分成两层：<c>seq</c>/<c>time</c> 由 <c>append</c> 生成，
    /// 调用方**够不着**它们。本仓把两层合并进一个 record（这样 <c>switch</c> 到子类就有载荷），
    /// 于是"调用方写不出 <c>seq</c>"这件事在类型上不成立了。
    /// </para>
    /// <para>
    /// 保留 <c>required</c> 的代价是每一次 append 都要写
    /// <c>{ Seq = default, Time = 0 }</c> 这样的占位，而占位值恰恰**不是**约束——
    /// 它只是必须写点什么。既然它挡不住错误，就不要让它假装挡得住：
    /// 真正的约束落在 <see cref="Session.Append{T}"/> 上——它无条件覆写这两个值，
    /// 日志里的事件因此一定带着真实序号。单个事件是"候选"，进日志之后才是"日志条目"。
    /// </para>
    /// </remarks>
    public SessionSeq Seq { get; init; }

    /// <summary>Unix 纪元毫秒；由 <see cref="Session.Append{T}"/> 赋值。</summary>
    public long Time { get; init; }

    /// <summary>读一方认不出 <see cref="Type"/> 时是否可以安全跳过。</summary>
    public bool Ignorable { get; init; }

    /// <summary>落盘的判别字段值。</summary>
    public abstract string Type { get; }
}

/// <summary>五种消息类事件的共同基类：它们必须携带表面操作。</summary>
/// <remarks>
/// 与上游的差别在 <see cref="CitingSurfaceSessionEvent"/>：上游用条件类型把
/// "助手消息不能引用源事件"表达成 <c>sourceEventSeqs?: never</c>，本仓把它拆成
/// 一层子类。结果是**更严**——助手消息在类型上就没有那个属性可写。
/// </remarks>
public abstract record SurfaceSessionEvent : SessionEvent
{
    /// <summary>这次事件如何进入有序表面。</summary>
    public required SurfaceOp SurfaceOp { get; init; }
}

/// <summary>可以引用更早源事件的表面事件（除助手消息之外的四种）。</summary>
public abstract record CitingSurfaceSessionEvent : SurfaceSessionEvent
{
    /// <summary>它引用的、**已知且完整**的更早源事件序号集合。</summary>
    /// <remarks>
    /// <c>replace</c> 的节点必须把所有被遮蔽的表面节点都列进来——这条约束在
    /// 表面层（B3.1c）检查，因为只有那里知道当前表面有哪几个节点。
    /// </remarks>
    public IReadOnlyList<SessionSeq>? SourceEventSeqs { get; init; }
}

/// <summary>开回合 <paramref name="Turn"/>：在循环领取排队输入或跑 pre-step 之前。</summary>
/// <param name="Turn">回合号。</param>
/// <remarks>
/// 拒绝、空输入、取消或失败都可能让这个回合没有 step 就被关掉；否则接下来那条
/// 带身份的 <c>user/message</c> 记录了进入这一步的消息。
/// </remarks>
public sealed record TurnStartEvent(long Turn) : SessionEvent
{
    /// <inheritdoc />
    public override string Type => SessionEventTypes.TurnStart;
}

/// <summary>用 <paramref name="Reason"/> 关掉回合 <paramref name="Turn"/>。</summary>
/// <param name="Turn">回合号。</param>
/// <param name="Reason">结束原因。</param>
/// <remarks>
/// 没有进入过 step 的回合不会有 <c>step/start</c>/<c>step/end</c>。
/// 循环**不在**回合边界上等待 flush：每次请求的持久化检查点归 checkpoint 策略，
/// 而在 <c>whenIdle()</c> 之后读存储的消费方自己负责 flush。
/// </remarks>
public sealed record TurnEndEvent(long Turn, TurnEndReason Reason) : SessionEvent
{
    /// <inheritdoc />
    public override string Type => SessionEventTypes.TurnEnd;
}

/// <summary>开第 <paramref name="Step"/> 步：一次模型调用加它请求的工具执行。</summary>
/// <param name="Turn">回合号。</param>
/// <param name="Step">步号。</param>
public sealed record StepStartEvent(long Turn, long Step) : SessionEvent
{
    /// <inheritdoc />
    public override string Type => SessionEventTypes.StepStart;
}

/// <summary>关第 <paramref name="Step"/> 步。</summary>
/// <param name="Turn">回合号。</param>
/// <param name="Step">步号。</param>
public sealed record StepEndEvent(long Turn, long Step) : SessionEvent
{
    /// <inheritdoc />
    public override string Type => SessionEventTypes.StepEnd;
}

/// <summary>一条用户角色消息：直接的人类提示、合成的注入上下文，或目标续跑的一轮。</summary>
/// <param name="Message">消息本身；三者都原样投影 <c>content</c>，靠 <c>source</c> 区分。</param>
/// <remarks>
/// <b>注意形状的不对称：这个事件的 data 就是消息本身</b>（上游
/// <c>'user/message': UserMessage</c>），而 <see cref="DeveloperMessageEvent"/> 与
/// <see cref="SystemMessageEvent"/> 的 data 是 <c>{ turn, step, message }</c>。
/// 照着"都包一层"的直觉写会得到一份读不回来的日志。
/// </remarks>
public sealed record UserMessageEvent(UserMessage Message) : CitingSurfaceSessionEvent
{
    /// <inheritdoc />
    public override string Type => SessionEventTypes.UserMessage;
}

/// <summary>一步之内被接纳的增量 agent 会话变更。</summary>
/// <param name="Turn">回合号。</param>
/// <param name="Step">步号。</param>
/// <param name="Message">变更消息（含 <c>tool-addition</c>/<c>tool-removal</c> 块）。</param>
/// <param name="HeaderSeq">定义本次每一处工具新增的那个更早的请求头序号。</param>
/// <remarks>
/// <paramref name="HeaderSeq"/> 在**存在新增时恰好必填**——它指向的请求头里才有
/// <c>tool-addition</c> 块所指工具的完整定义。缺席却有新增，就是一份无法解释的历史。
/// </remarks>
public sealed record DeveloperMessageEvent(
    long Turn,
    long Step,
    DeveloperMessage Message,
    SessionSeq? HeaderSeq = null) : CitingSurfaceSessionEvent
{
    /// <inheritdoc />
    public override string Type => SessionEventTypes.DeveloperMessage;
}

/// <summary>模型可见表面上的系统提示词。</summary>
/// <param name="Turn">回合号。</param>
/// <param name="Step">步号。</param>
/// <param name="Message">提示词消息。</param>
/// <remarks>
/// 解析这段长注释的要点（落地在表面层）：循环把第一条作为表面节点 0 追加在
/// 本步第一条 <c>user/message</c> 之前；支持 in-history 的路由可以在同一系列里
/// 追加非空变更；能力不足的路由或新系列会把文本归一到第一个系统节点。
/// **空渲染总是清掉所有活跃系统节点**——不这样就会留下模型仍然看得见的旧指令。
/// </remarks>
public sealed record SystemMessageEvent(
    long Turn,
    long Step,
    SystemMessage Message) : CitingSurfaceSessionEvent
{
    /// <inheritdoc />
    public override string Type => SessionEventTypes.SystemMessage;
}

/// <summary>一步装配好的助手消息；派生历史以它为准。</summary>
/// <param name="Turn">回合号。</param>
/// <param name="Step">步号。</param>
/// <param name="Message">装配好的消息。</param>
/// <param name="Stream">精确的计时模型流，压紧但**不合并 delta 边界**。</param>
/// <param name="Usage">适配器报告了 token 记账时的那份用量。</param>
/// <param name="Interrupted">
/// 流中途被取消时，把已交付的文本/推理前缀定型成这个事件并置真；
/// 未派发的工具调用不会出现。
/// </param>
/// <remarks>
/// <para>
/// <b>用量跟消息一起走，没有单独的 usage 记录。</b> 拆成两类事件之后，
/// "消息在、用量丢了"这种日志是能写出来的，而它在重建时无从判断该补什么。
/// </para>
/// <para>
/// <paramref name="Interrupted"/> 的意义是"不必再从回合边界反推中断"：
/// 反推只能知道"这个回合被取消了"，不知道"这条消息的文本是交付了一半的"。
/// 没有这个事件的被取消回合，表示它**没有流式输出任何可见内容**。
/// </para>
/// </remarks>
public sealed record AssistantMessageEvent(
    long Turn,
    long Step,
    AssistantMessage Message,
    IReadOnlyList<AssistantStreamRecord> Stream,
    TokenUsage? Usage = null,
    bool Interrupted = false) : SurfaceSessionEvent
{
    /// <inheritdoc />
    public override string Type => SessionEventTypes.AssistantMessage;
}

/// <summary>一次没有提交表面消息的模型尝试（失败、被重试、被取消、流出错）。</summary>
/// <param name="Turn">回合号。</param>
/// <param name="Step">步号。</param>
/// <param name="Stream">这次尝试的精确流；它保留了模型真正吐出来的东西。</param>
/// <remarks>
/// 内嵌的流让"到结算但没产生可见历史"的尝试留下证据，而不是被迫伪造一条
/// 模型可见的消息来记录它。
/// </remarks>
public sealed record AssistantAttemptEvent(
    long Turn,
    long Step,
    IReadOnlyList<AssistantStreamRecord> Stream) : SessionEvent
{
    /// <inheritdoc />
    public override string Type => SessionEventTypes.AssistantAttempt;
}

/// <summary>模型请求一次工具调用。</summary>
/// <param name="Turn">回合号。</param>
/// <param name="Step">步号。</param>
/// <param name="CallId">与对应 <c>tool/result</c> 配对的身份。</param>
/// <param name="Name">工具名。</param>
/// <param name="Arguments">模型产出的原始 JSON 字符串，**未解析**。</param>
public sealed record ToolCallEvent(
    long Turn,
    long Step,
    ToolCallId CallId,
    string Name,
    string Arguments) : SessionEvent
{
    /// <inheritdoc />
    public override string Type => SessionEventTypes.ToolCall;
}

/// <summary>一次已完成的工具调用在模型侧的结果。</summary>
/// <param name="Turn">回合号。</param>
/// <param name="Step">步号。</param>
/// <param name="Message">结果消息。</param>
/// <param name="Error">失败身份与面向用户的原因；在模型内容之外。</param>
/// <param name="Meta">
/// 工具私有的展示载荷。核心不解释它的形状（产出它的工具在自己的
/// <c>presentResult</c> 里读回来），但**必须 JSON 可序列化**——<c>append</c> 会用
/// <c>isJsonValue</c> 逐条校验，不可序列化的 <c>meta</c> 在源头就被拒。
/// </param>
/// <remarks>
/// <paramref name="Meta"/> 写进日志的意义是"重放时能复现同一张卡片"。
/// 这也是它必须在 append 时校验而不是在读取时的原因：坏数据一旦落盘，
/// 后面每一次重放都得面对它。
/// </remarks>
public sealed record ToolResultEvent(
    long Turn,
    long Step,
    ToolResultMessage Message,
    ToolResultError? Error = null,
    object? Meta = null) : CitingSurfaceSessionEvent
{
    /// <inheritdoc />
    public override string Type => SessionEventTypes.ToolResult;
}

/// <summary>下一次请求的完整头，在派发之前追加在它的 step 里。</summary>
/// <param name="Header">请求头。</param>
/// <param name="Reason">为什么追加这次快照。</param>
/// <param name="StartsSeries">这次请求是否开启了一段独立区分的模型消息序列。</param>
/// <remarks>
/// 这是 log-only 事件：最新的快照用来重建请求头。它不参与"表面"，也不产生消息。
/// </remarks>
public sealed record RequestHeaderEvent(
    EpochHeader Header,
    RequestHeaderReason Reason,
    bool StartsSeries = false) : SessionEvent
{
    /// <inheritdoc />
    public override string Type => SessionEventTypes.RequestHeader;
}

/// <summary>下一次请求的路由元数据；只在路由、容量或提示词更新模式变化时才记。</summary>
/// <param name="Context">路由元数据。</param>
/// <remarks>
/// 它**不参与**请求重建，也不参与头相等——见 <see cref="RequestContext"/> 的说明。
/// </remarks>
public sealed record RequestContextEvent(RequestContext Context) : SessionEvent
{
    /// <inheritdoc />
    public override string Type => SessionEventTypes.RequestContext;
}

/// <summary>把继承或恢复来的历史与之后的活工作分开。</summary>
/// <param name="Inherited">
/// 是否为 fork 子会话在继承前缀的切点上自有的标记。未被标记的标记只表示
/// 普通的恢复/重放生命周期边界。
/// </param>
/// <remarks>
/// <para>
/// <b>只有 <c>Session</c> 的构造函数与 <c>buildForkSeed</c> 可以创建这个标记。</b>
/// <c>Session.append</c> 并不拒绝别的写入者，所以一个插件误追加一个标记，
/// 会把它之前的所有活工作静默地归类成种子历史——而日志字节完全正常。
/// </para>
/// <para>
/// 一个自己拥有开闭括号（<c>compaction/start</c> … <c>compaction/end</c>）的
/// 所有者会读这个标记，因为种子历史与活工作在字节上完全相同：本事件之前那个
/// 未配对的开启标记属于一段已结束的生命周期，无论是什么结束了它。
/// 它**不是**关于其他写入者是否活跃的信号。
/// </para>
/// </remarks>
public sealed record SessionEndSeedEvent(bool Inherited = false) : SessionEvent
{
    /// <inheritdoc />
    public override string Type => SessionEventTypes.SessionEndSeed;
}

/// <summary>会话的沙箱模式被切成 <paramref name="Mode"/>。</summary>
/// <param name="Mode">切换之后的模式。</param>
/// <param name="IsDelegation">
/// 这条覆盖是不是**派发时种进子会话**的（上游 <c>source?: 'delegation'</c>）。
/// </param>
/// <remarks>
/// <para>
/// <b>只进日志，不进模型可见表面</b>（与 <c>approval/*</c> 同一类）：它不带表面操作，也不
/// 出现在对话记录里。最后一条这种事件就是会话的覆盖值——"有效模式 = 覆盖值 ?? 部署默认值"，
/// 于是覆盖值靠重放就能活过重启，两个会话也永远看不到对方的状态，不需要任何外部配置存储。
/// </para>
/// <para>
/// <b><see cref="IsDelegation"/> 是布尔，不是可空字符串。</b> 上游的类型是
/// <c>source?: 'delegation'</c>——**只有一个合法值**，写别的值根本编译不过。照抄成
/// <c>string?</c> 会让"日志里有个 <c>source: "manual"</c>"变成一次静默的语义漂移
/// （谁也没定义 manual 是什么意思，但读出来的那一侧会当成"不是派发"）。这里把它压成
/// "在不在场"这一件事，落盘时在场就写 <c>"source": "delegation"</c>、不在场就没有这个键。
/// </para>
/// </remarks>
public sealed record SandboxModeEvent(SandboxMode Mode, bool IsDelegation = false) : SessionEvent
{
    /// <inheritdoc />
    public override string Type => SessionEventTypes.SandboxMode;
}

/// <summary>一次审批提问：把问题本身记进日志，供它与随后的 <see cref="ApprovalDecidedEvent"/> 配成一对。</summary>
/// <param name="Id">服务发的配对标识（一次提问一个）。</param>
/// <param name="ToolName">提问针对的工具。</param>
/// <param name="CallId">提问方手上有这个工具调用时，那个调用的 id。</param>
/// <param name="Reason">提问方给的人读原因（例如某条 hook 判"要问"的理由）。</param>
/// <remarks>
/// <para>
/// <b>只进日志，不进模型可见表面</b>（与 <c>hook/*</c> 同一类）：它不带表面操作，
/// 也不出现在对话记录里。它和对面的 <c>approval/decided</c> 是**审计**，不是"模型知道了什么"。
/// </para>
/// <para>
/// <b><see cref="CallId"/> 与 <see cref="Reason"/> 的"缺席"不是 <see langword="null"/>。</b>
/// 上游用条件展开写这两个键（<c>...req.callId !== undefined ? { callId } : {}</c>），于是
/// "提问方没有工具调用"在日志里是**这个键不存在**，而不是 <c>"callId": null</c>。
/// 两者的区别不在读出来的这一侧（本仓两个都读成 <see langword="null"/>），而在
/// **写出去的那份字节**：重放一段 <c>null</c> 的日志会让"当时有没有 callId"这个问题
/// 永远只有一个答案。这条只能由判据钉在落盘产物上。
/// </para>
/// </remarks>
public sealed record ApprovalAskedEvent(
    ApprovalRequestId Id,
    string ToolName,
    ToolCallId? CallId = null,
    string? Reason = null) : SessionEvent
{
    /// <inheritdoc />
    public override string Type => SessionEventTypes.ApprovalAsked;
}

/// <summary>上一次提问的结局（与它同一个 <see cref="Id"/>）。</summary>
/// <param name="Id">配对标识。</param>
/// <param name="Outcome">封闭的结局词表。</param>
/// <remarks>
/// <para>
/// <b>每次提问恰好一条。</b> 决策、取消、以及失败关闭的 <see cref="ApprovalOutcome.Unavailable"/>
/// 都写在这里——那三种在调用方看来是不同处置，在日志里必须长得一样"有结局"，
/// 否则重放时无法区分"还没定"与"没人应答"。
/// </para>
/// <para>
/// <b>它缺席就意味着日志里有一对断掉的半边。</b> 本仓不设"补齐"路径：补一条假的 <c>unavailable</c>
/// 会让审计说"当时没人应答"，而真相是"进程在提问中途死了"——两件事在事后排障时完全不同。
/// </para>
/// </remarks>
public sealed record ApprovalDecidedEvent(ApprovalRequestId Id, ApprovalOutcome Outcome) : SessionEvent
{
    /// <inheritdoc />
    public override string Type => SessionEventTypes.ApprovalDecided;
}

/// <summary>会话的审批策略被切换过（只进日志，不进模型可见表面）。</summary>
/// <param name="Policy">切换之后的策略。</param>
/// <param name="IsDelegation">这条覆盖是不是**派发时种进子会话**的（上游 <c>source?: 'delegation'</c>）。</param>
/// <remarks>
/// <b>与 <see cref="SandboxModeEvent"/> 逐条同构</b>（同一族：只进日志、可重放、覆盖值靠重放活过重启、
/// <see cref="IsDelegation"/> 压成"在不在场"一件事而不是一个可空字符串）。
/// 差别只有一处值得写下来：**模型是通过运行时上下文快照与切换通知得知策略的**，
/// 而这两条路都不读日志——所以这条事件改了也不会重写系统提示词的缓存前缀。
/// </remarks>
public sealed record ApprovalPolicyEvent(ApprovalPolicy Policy, bool IsDelegation = false) : SessionEvent
{
    /// <inheritdoc />
    public override string Type => SessionEventTypes.ApprovalPolicy;
}

/// <summary>
/// 会话的有效工作目录发生了耐久变更；<paramref name="Cwd"/> 是此后所有基于目录的操作使用的绝对路径。
/// 上游 <c>SessionEventMap['working-directory/change']</c>
/// （<c>packages/session/working-directory/src/index.ts:36-39</c>）。
/// </summary>
/// <param name="Cwd">变更后的绝对目录。</param>
/// <remarks>
/// <para>
/// <b>它只进日志、不进模型可见表面。</b> 模型通过运行时上下文与切换通知得知当前目录，
/// 两者都不读这条事件；会话头里的 <c>cwd</c> 保留原始项目目录，不会被它改写。
/// </para>
/// <para>
/// ⚠️ 【§403】此前这一格由 <see cref="UnknownSessionEvent"/> 兜底：事件名虽在
/// <see cref="KnownSessionEventTypes"/> 里，但没有强类型臂，于是写盘/读盘只当它是原样 JSON。
/// 本片把它提升为封闭集里的一员，代价是要同时登记快照规则、编解码与无损清单
/// （三处都按封闭集逐类核对，漏一处会被既有判据当场撞到）。
/// </para>
/// </remarks>
public sealed record WorkingDirectoryChangeEvent(string Cwd) : SessionEvent
{
    /// <inheritdoc />
    public override string Type => SessionEventTypes.WorkingDirectoryChange;
}

/// <summary>本仓不认识的事件类型：插件写入或更新版本写下的记录。</summary>
/// <param name="EventType">落盘的判别字段值（例如 <c>llm/retry</c>）。</param>
/// <param name="Data">原样保留的载荷。</param>
/// <remarks>
/// <para>
/// 上游的 <c>SessionEventMap</c> 可以被插件用 <c>declare module</c> 合并扩展，
/// 于是每一种插件事件都是**有类型**的。本仓没有跨程序集类型合并，所以插件事件
/// 走这个出口（`C110`）。它与 <see cref="Ignorable"/> 正好接上：认不出的类型
/// 带标记才跳过，否则重建时必须拒绝。
/// </para>
/// <para>
/// 这个类型**不是**上游的 <c>PluginRecord</c>。后者是另一套东西：类型必须是
/// <c>plugin:</c> 前缀，且不进 <c>SessionEventMap</c>、不进已发布的持久化 schema。
/// 本类装的是"进了 <c>SessionEventMap</c> 但本仓没有对应子类"的那一批。
/// </para>
/// </remarks>
public sealed record UnknownSessionEvent(string EventType, object? Data = null) : SessionEvent
{
    /// <inheritdoc />
    public override string Type => EventType;
}
