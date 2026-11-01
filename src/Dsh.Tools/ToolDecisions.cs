namespace Dsh.Tools;

using Dsh.Ai;
using Dsh.Infra;
using Dsh.Session;

/// <summary>
/// 一次待执行调用的**派发前**决定（上游 <c>PreToolDecision</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>四支，一支都不能省。</b> <see cref="Allow"/> 放行；<see cref="Deny"/> 把理由物化成模型
/// 能读的失败（<see cref="Deny.Info"/> 是可选的机器可路由身份）；<see cref="Cancel"/> 选的是
/// **规范取消结局**而不是一条策略拒绝——两者都失败，但"谁取消的"在日志与路由上不同；
/// <see cref="Ask"/> 只有审批服务给出 <c>allowed-once</c> 才继续，其余三种批复一律拒绝。
/// </para>
/// <para>
/// <b>没有"改写参数"这一支。</b> 参数在到达这里之前已经进过会话日志、也已经给用户看过卡片了；
/// 一条事后改写会让"日志里那一份"和"真正跑的那一份"永久分岔。上游把这一条写进类型
/// （没有 rewrite 成员），本仓照抄。
/// </para>
/// <para>
/// <b>⚠️ 为什么是"抽象记录 + 派生事例"，不是 C# 15 的 <c>union</c>。</b> 它跨 <c>object?</c>
/// 边界：<c>tools/pre-execute</c> 的监听器把决定装箱交回来，而联合的事例**不是子类**——
/// 装箱的事例过不了 <c>case PreToolDecision</c>，实测抛
/// <c>InvalidCastException: Unable to cast object of type 'Allow' to type 'PreToolDecision'</c>。
/// 同一份代码里 <c>AgentLoop.PreStepDecision</c> 已经因为同一个理由这么写过；
/// 这条登记在 `UnionShapeTests.MustNotBeUnions` 里（`C308`）。
/// </para>
/// </remarks>
public abstract record PreToolDecision
{
    /// <summary>放行：继续走守卫与派发。</summary>
    public sealed record Allow : PreToolDecision;

    /// <summary>拒绝，并把理由物化成失败结果。</summary>
    /// <param name="Reason">模型能读的拒绝理由。</param>
    /// <param name="Info">可选的错误类 / 分类；省略表示这次拒绝没有结构化身份。</param>
    public sealed record Deny(string Reason, ToolErrorInfo? Info = null) : PreToolDecision;

    /// <summary>取消：不当作策略拒绝，直接选规范取消结局。</summary>
    public sealed record Cancel : PreToolDecision;

    /// <summary>要先问人。</summary>
    /// <param name="Reason">写进审计记录的提问理由；省略表示没有。</param>
    /// <param name="DisplayReason">本地化的提示文案；省略表示由应答者自己决定怎么问。</param>
    /// <remarks>
    /// <b><paramref name="DisplayReason"/> 在本仓没有落点</b>：承接它的
    /// <c>ApprovalRequest</c>（<c>Dsh.Approval</c>）没有这一格，而本仓也没有"按 locale 挑文案"
    /// 的那一层（登记在 `C307`）。保留字段是为了让上游那条监听器的**构造**仍然可移植——
    /// 它塞进来的东西会被一条登记在案的丢字段路径吃掉，而不是编译不过。
    /// </remarks>
    public sealed record Ask(
        string? Reason = null,
        IReadOnlyDictionary<string, string>? DisplayReason = null) : PreToolDecision;
}

/// <summary>
/// 一次已派发调用的**事后**决定（上游 <c>PostToolDecision</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>上游把它写成三条成员声明、两种判别</b>：两条 <c>accept</c>（一条带 <c>content</c>、
/// 一条带 <c>value</c>，各自的另一半是 <c>never</c>）加一条 <c>block</c>。本仓的三支就是那三条，
/// 于是"同时给 value 和 content"在类型上不存在——上游为此在 <c>postExecute</c> 里写了
/// 一条运行期 <c>TypeError</c>，本仓那条分支**不可构造**（`C308`）。
/// </para>
/// <para>
/// <b>替换 <c>value</c> 与替换 <c>content</c> 不是同一件事。</b> 前者要重新走一遍输出契约
/// （校验 + 渲染 + 元数据），后者只换模型读到的那几块。所以它们是两支而不是一支加两个可空字段：
/// 后者会造出"既没换值也没换内容"的空接受，而那不是上游的语义。
/// </para>
/// <para>
/// <b>与 <see cref="PreToolDecision"/> 同一个理由不做成 <c>union</c></b>：它同样跨
/// <c>object?</c> 边界（<c>tools/post-execute</c> 的返回值）。
/// </para>
/// </remarks>
public abstract record PostToolDecision
{
    /// <summary>接受这次结果，可选地换掉模型读到的那几块。</summary>
    /// <param name="Content">替换内容；省略表示保留派发产物。</param>
    /// <param name="AdditionalContexts">要附到下一次请求上的上下文；省略表示没有。</param>
    public sealed record AcceptContent(
        IReadOnlyList<ContentBlock>? Content = null,
        IReadOnlyList<UserMessage>? AdditionalContexts = null) : PostToolDecision;

    /// <summary>接受这次成功，但换掉它的规范值（于是要重新投影一次）。</summary>
    /// <param name="Value">新的规范值；必须过得了这个工具的输出契约。</param>
    /// <param name="AdditionalContexts">要附到下一次请求上的上下文；省略表示没有。</param>
    public sealed record AcceptValue(
        object? Value,
        IReadOnlyList<UserMessage>? AdditionalContexts = null) : PostToolDecision;

    /// <summary>拦下：把纠错反馈变成一次失败。</summary>
    /// <param name="Feedback">模型能读的纠错内容。</param>
    /// <param name="AdditionalContexts">要附到下一次请求上的上下文；省略表示没有。</param>
    public sealed record Block(
        IReadOnlyList<ContentBlock> Feedback,
        IReadOnlyList<UserMessage>? AdditionalContexts = null) : PostToolDecision;
}

/// <summary>
/// 派发前决定的构造器。
/// </summary>
/// <remarks>
/// <b>它们是便利，不是必需。</b> 事例是 <see cref="PreToolDecision"/> 的子类型，所以监听器直接
/// <c>return new PreToolDecision.Deny("…");</c> 就能过 <c>case PreToolDecision</c>。这几个工厂
/// 只是把最常见的那几种写得短一点，顺便给"放行"留一个共享实例。
/// </remarks>
public static class PreToolDecisions
{
    /// <summary>放行。</summary>
    public static PreToolDecision Allow { get; } = new PreToolDecision.Allow();

    /// <summary>拒绝。</summary>
    /// <param name="reason">模型能读的拒绝理由。</param>
    /// <param name="info">可选的错误类 / 分类。</param>
    /// <returns>一条 <see cref="PreToolDecision.Deny"/>。</returns>
    public static PreToolDecision Deny(string reason, ToolErrorInfo? info = null) =>
        new PreToolDecision.Deny(reason, info);

    /// <summary>取消。</summary>
    public static PreToolDecision Cancel { get; } = new PreToolDecision.Cancel();

    /// <summary>要先问人。</summary>
    /// <param name="reason">写进审计记录的提问理由。</param>
    /// <param name="displayReason">本地化提示文案。</param>
    /// <returns>一条 <see cref="PreToolDecision.Ask"/>。</returns>
    public static PreToolDecision Ask(
        string? reason = null,
        IReadOnlyDictionary<string, string>? displayReason = null) =>
        new PreToolDecision.Ask(reason, displayReason);
}

/// <summary>派发后决定的构造器；理由同 <see cref="PreToolDecisions"/>。</summary>
public static class PostToolDecisions
{
    /// <summary>接受，不换内容。</summary>
    /// <param name="additionalContexts">要附到下一次请求上的上下文。</param>
    /// <returns>一条不带内容的接受。</returns>
    public static PostToolDecision Accept(IReadOnlyList<UserMessage>? additionalContexts = null) =>
        new PostToolDecision.AcceptContent(null, additionalContexts);

    /// <summary>接受，但换掉模型读到的那几块。</summary>
    /// <param name="content">新内容。</param>
    /// <param name="additionalContexts">要附到下一次请求上的上下文。</param>
    /// <returns>一条换内容的接受。</returns>
    public static PostToolDecision Replace(
        IReadOnlyList<ContentBlock> content,
        IReadOnlyList<UserMessage>? additionalContexts = null) =>
        new PostToolDecision.AcceptContent(content, additionalContexts);

    /// <summary>接受，但换掉规范值（会重新走一遍输出契约）。</summary>
    /// <param name="value">新值。</param>
    /// <param name="additionalContexts">要附到下一次请求上的上下文。</param>
    /// <returns>一条换值的接受。</returns>
    public static PostToolDecision ReplaceValue(
        object? value,
        IReadOnlyList<UserMessage>? additionalContexts = null) =>
        new PostToolDecision.AcceptValue(value, additionalContexts);

    /// <summary>拦下。</summary>
    /// <param name="feedback">模型能读的纠错内容。</param>
    /// <param name="additionalContexts">要附到下一次请求上的上下文。</param>
    /// <returns>一条拦截。</returns>
    public static PostToolDecision Block(
        IReadOnlyList<ContentBlock> feedback,
        IReadOnlyList<UserMessage>? additionalContexts = null) =>
        new PostToolDecision.Block(feedback, additionalContexts);
}

/// <summary>
/// 审批接缝（上游 <c>ctx.get('approval')</c> 拿到的那半个服务面）。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么是一个接口而不是直接引用 <c>ApprovalService</c>。</b> 上游在注册表里写
/// <c>this.ctx.get('approval')</c>：拿得到就用，拿不到就退化成"要审批的一律拒绝"。
/// 本仓的审批服务在 <c>Dsh.Approval</c>，而它的请求对象要一个 <c>IAgent</c>（住在
/// <c>Dsh.AgentLoop</c>）——两条边都指向 <c>Dsh.Tools</c> 的**上方**，直接引用就是一条反向边。
/// 于是把"注册表需要的那一格"提成接口，由审批服务实现：依赖方向仍是"审批 → 工具"（`C309`）。
/// </para>
/// <para>
/// <b>参数里 <c>agent</c> 是 <see cref="object"/>，不是 <c>IAgent</c>。</b>
/// <see cref="ToolExecution.Agent"/> 本来就是作用域键（上游是 <c>Agent</c>，本仓是任意键），
/// 这里照抄那个宽度：注册表只负责把"谁来路由这次提问"原样转交，不解释它。
/// </para>
/// </remarks>
public interface IToolApprovalSeam
{
    /// <summary>替一次工具调用提问。</summary>
    /// <param name="agent">发起这次调用的代理（作用域键，也就是路由键）。</param>
    /// <param name="toolName">要跑的工具名。</param>
    /// <param name="callId">这次调用的 id；没有时为 <see langword="null"/>。</param>
    /// <param name="reason">写进审计记录的提问理由；没有时为 <see langword="null"/>。</param>
    /// <param name="signal">这次调用的取消信号；没有时为 <see langword="null"/>。</param>
    /// <returns>审批结局。四个值都必须在册——调用方按值逐个映射，不做"默认放行"。</returns>
    Task<ApprovalOutcome> RequestToolApprovalAsync(
        object agent,
        string toolName,
        ToolCallId? callId,
        string? reason,
        AbortSignal? signal);
}
