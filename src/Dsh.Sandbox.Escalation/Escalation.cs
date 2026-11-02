namespace Dsh.Sandbox;

using Dsh.Ai;
using Dsh.Infra;
using Dsh.Session;

/// <summary>把一次升级请求交给审批前的全部输入（上游 <c>EscalationRequest</c>）。</summary>
/// <remarks>
/// <b><see cref="RequestedMode"/> 是字符串而不是 <see cref="SandboxMode"/>。</b>
/// 它是**模型给的原始值**，可以是词表之外的任何东西（上游判据里就有一个 <c>unknown-mode</c>），
/// 而"认不出 ⇒ 不是严格更宽"正是要被判到的那条路。收窄成枚举就得在进门时抛，
/// 于是那句 <c>not strictly wider</c> 的文案与它的顺序都不再成立。
/// </remarks>
public sealed record EscalationRequest
{
    /// <summary>请求的目标模式（原始线格式）。</summary>
    public required string RequestedMode { get; init; }

    /// <summary>模型给的一句话理由。</summary>
    public required string Justification { get; init; }

    /// <summary>这次调用的有效模式（会话切换 ?? 部署默认；重复它不需要审批）。</summary>
    public required SandboxMode EffectiveMode { get; init; }

    /// <summary>这一族的动作名词（进用户可见的文案）。</summary>
    public required string Subject { get; init; }
}

/// <summary>审批提问里那份**本地化**的展示理由（上游 <c>displayReason</c> 的 <c>{en, zh}</c> 两格）。</summary>
/// <remarks>
/// <para>
/// <b>上游允许任意 locale 键，本仓只有两个字段。</b> 上游的类型是
/// <c>{ readonly en: string; readonly [locale: string]: string }</c>——一个开放索引签名，
/// 于是"多一个语种"不需要改类型。本仓升级面是这份文案**唯一的生产者**，它写死了
/// <c>en</c> 与 <c>zh</c> 两句；开放索引在没有第二个生产者时只能靠猜该回落成什么
/// （同 <c>C296</c> 里 <c>ApprovalRequest.displayReason</c> 缺席的处置）。
/// </para>
/// <para>
/// <b>⚠️ 它到不了审批服务。</b> 本仓审批那侧（<c>Dsh.Approval</c> 的 <c>ApprovalRequest</c>）
/// 没有 <c>displayReason</c> 这一格（<c>C296</c>：没有 UI 消费者）。于是这份文案在**升级面
/// 自己的接缝**上是完整的、有判据的，而在 <c>Dsh.Tools</c> 把它适配成审批调用时被丢弃。
/// 登号 <c>C318</c>。
/// </para>
/// </remarks>
public sealed record EscalationDisplayReason
{
    /// <summary>英文。</summary>
    public required string En { get; init; }

    /// <summary>中文（全角冒号在文案里，是契约的一部分）。</summary>
    public required string Zh { get; init; }
}

/// <summary>一次升级审批提问的载荷（上游 <c>EscalationApprover.request</c> 的那个参数）。</summary>
public sealed record EscalationAsk
{
    /// <summary>发起这次调用的代理（路由键）。</summary>
    public required object Agent { get; init; }

    /// <summary>记在审批请求上的工具名。</summary>
    public required string ToolName { get; init; }

    /// <summary>审批提问挂在哪个工具调用上；没有时为 <see langword="null"/>。</summary>
    public required ToolCallId? CallId { get; init; }

    /// <summary>审计理由（自带目标模式，指向授权的那一次）。</summary>
    public required string Reason { get; init; }

    /// <summary>给人看的本地化理由。</summary>
    public required EscalationDisplayReason DisplayReason { get; init; }

    /// <summary>这次工具执行的取消信号；没有时为 <see langword="null"/>。</summary>
    public AbortSignal? Signal { get; init; }
}

/// <summary>审批通道的**结构化**形状：只要求"能把一次提问变成四种结局之一"。</summary>
/// <remarks>
/// <para>
/// <b>为什么是接口而不是 <c>Dsh.Approval.ApprovalService</c>。</b> 上游把这一点写在模块注释里：
/// 通道是一个最小的**结构化函数形状**，不是审批服务的类型——工具层（它持有代理、调用 id 与
/// 工具名）闭包住 <c>ctx.approval.request(...)</c> 再递下来，于是这个包不认识审批包、也不认识
/// 代理包。本仓照办：接口住在这里，适配器住在消费者（<c>Dsh.Tools</c>）。
/// </para>
/// <para>
/// <b>四种结局一个都不合并。</b> <see cref="ApprovalOutcome"/> 的四个值在这里各有一句自己的
/// 失败文案——压成"没批准"会让模型分不清"人说了不"、"事儿被撤回了"、"这里根本没有审批通道"，
/// 而在第三种情况下反复重试一件永远不可能成功的事。
/// </para>
/// </remarks>
public interface IEscalationApprover
{
    /// <summary>替一次升级提问。</summary>
    /// <param name="ask">提问的载荷。</param>
    /// <returns>人的决定。</returns>
    Task<ApprovalOutcome> AskAsync(EscalationAsk ask);
}

/// <summary>一次升级需要的审批原料：通道、代理、调用的身份（上游 <c>EscalationApproval</c>）。</summary>
/// <remarks>
/// <b><see cref="Approver"/> 与 <see cref="Agent"/> 都是 <c>required</c> 的可空格。</b>
/// 上游那两个字段是 <c>| undefined</c>，而 <see langword="null"/> 在这里**是三种不同的失败**
/// （"没有审批服务"、"没有代理可路由"与"正常"）。给它默认值会让"忘了传"静默落进最宽松那一支
/// ——这正是 <c>C303</c> 记过的那一课（默认参数把接缝变陷阱）。
/// </remarks>
public sealed record EscalationApproval
{
    /// <summary>审批通道；组合里没有时**显式写** <see langword="null"/>。</summary>
    public required IEscalationApprover? Approver { get; init; }

    /// <summary>发起这次调用的代理；没有代理的执行写 <see langword="null"/>（失败关闭）。</summary>
    public required object? Agent { get; init; }

    /// <summary>审批提问挂在哪个工具调用上。</summary>
    public required ToolCallId? CallId { get; init; }

    /// <summary>记在审批请求上的工具名。</summary>
    public required string ToolName { get; init; }

    /// <summary>这次工具执行的取消信号。</summary>
    public AbortSignal? Signal { get; init; }
}

/// <summary>
/// 升级词表与它的编排（上游 <c>packages/sandbox/sandbox/src/escalation.ts</c>，208 行）。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么类名叫 <c>EscalationRules</c> 而不是 <c>Escalation</c>。</b> 上游那个模块没有类
/// （八个顶层符号），本仓要一个静态类把它们收在一起。而命名空间 <c>Dsh.Sandbox</c> 下再放一个
/// 叫 <c>Escalation</c> 的类型，会让**任何**下辖命名空间（这里就是判据工程的
/// <c>Dsh.Sandbox.Escalation.Tests</c>）里写 <c>Escalation.ApproveAsync</c> 时被解析成那个
/// **命名空间**而不是这个类型（`CS0435`），且每加一个文件都要写一次别名。改成
/// <c>Rules</c> 后缀既躲开这一格，也把"它是词表与规则"说清楚了。
/// </para>
/// <para>
/// <b>这个模块只回答两个问题。</b> ① 一次调用的有效模式还能升到哪些模式
/// （<see cref="WiderModes"/>，严格更宽的阶梯）；② 当模型在参数里要求升级时，这一次能不能真的
/// 升（<see cref="ApproveAsync"/>，在执行之前按顺序失败关闭）。其余成员是给模型看的文案与
/// 一对必须同时出现的参数的校验。
/// </para>
/// <para>
/// <b>阶梯是"执行期事实"，不是 schema 约束。</b> 上游把这句话写在两处注释里（<c>WIDER_MODES</c>
/// 上方与 <c>approveEscalation</c> 的第一处检查旁）：schema 是**注册表全局**的，而有效模式是
/// **每次调用各自**的真相。于是 schema 里那张 enum 只能是"封闭的升级目标词表"
/// （<see cref="Targets"/>），"这一次能不能升"只能在这里判。
/// </para>
/// <para>
/// <b>文案是接口的一部分。</b> 三个标记（<see cref="DenialMarker"/>／<see cref="HintMarker"/>／
/// <see cref="PermissionsDescription"/>）被两个执行族（bash 与文件系统）与 PTC 的程序执行共用：
/// 同一个词表让模型在"内核拒了一个 bash 文件效果"与"文件系统提供方拒了一次改动"两种情况下认出
/// **同一件事**。所以它们一字不改地照抄，并在判据里钉**整句**——上游那几条只判了片段
/// （<c>toThrow(/non-empty sentence/)</c>），整句写错前缀或加个尾巴照样绿。
/// </para>
/// </remarks>
public static class EscalationRules
{
    /// <summary>
    /// 封闭的升级目标词表：一次调用**有可能**升到的每一个模式（上游 <c>ESCALATION_TARGETS</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>两个值，不是三个。</b> <see cref="SandboxMode.ReadOnly"/> 是地板——没有任何东西会
    /// "升级"到只读。它因此**不进**这张表。
    /// </para>
    /// <para>
    /// <b>挂上了约束能力就公告全表，不按本次默认值裁剪。</b> 上游注释写明了理由：把 enum 裁成
    /// "比本部署默认值更宽的那几个"会让一个有效模式低于默认值的会话**无杆可拉**——
    /// 默认值是 <c>danger-full-access</c> 时全表被裁空，而那个被切窄的会话仍然受约束。
    /// </para>
    /// <para>
    /// <b>⚠️ 这一格曾经写错过。</b> 上一片（B3.9g）在 <c>RunCodeDefinition</c> 里从
    /// <c>SandboxModes.All</c> 投影，于是 <c>run_code</c> 的参数表公告了**三个**值——把只读也
    /// 公告成了一个可以请求的升级目标。它没被任何判据抓住，因为这张表的判据（上游那条
    /// <c>the target enum is the closed set</c>）住在 <c>escalation.spec.ts</c> 里、不在
    /// <c>ptc.spec.ts</c> 里，而 g 只搬了后者。这一片把表落到它该在的地方，并补上两侧的判据。
    /// </para>
    /// </remarks>
    public static readonly IReadOnlyList<SandboxMode> Targets =
    [
        SandboxMode.WorkspaceWrite,
        SandboxMode.DangerFullAccess,
    ];

    /// <summary>严格更宽的阶梯：有效模式是 <paramref name="mode"/> 的调用可以升到哪些模式。</summary>
    /// <param name="mode">这次调用的有效模式（会话切换 ?? 部署默认）。</param>
    /// <returns>严格更宽的模式；<b>没有更宽的模式时为 <see langword="null"/></b>。</returns>
    /// <remarks>
    /// <para>
    /// <b>为什么是函数而不是字典。</b> 上游那张表的键是字符串，于是"<c>danger-full-access</c>
    /// 没有更宽的模式"与"表里根本没有这个键"在上游是同一件事（<c>undefined</c>），而
    /// <c>WIDER_MODES['danger-full-access'] ?? []</c> 把两者都读成"一个目标都没有"。
    /// 本仓的模式是枚举，字典没有"缺键"这种可读的形状；返回 <see langword="null"/> 既保住了
    /// 那个区别（"空列表"与"没有这一格"在判据里分得开），也保住了 <see cref="ApproveAsync"/>
    /// 里那句 <c>?? []</c> 的语义。
    /// </para>
    /// <para>
    /// <b>最宽的模式返回 <see langword="null"/> 而不是空列表。</b> 上游的判据正是这么断言的
    /// （<c>toBeUndefined</c>）——写成空列表会让"阶梯到顶"与"这一步不给你任何目标"同形。
    /// </para>
    /// </remarks>
    public static IReadOnlyList<SandboxMode>? WiderModes(SandboxMode mode) => mode switch
    {
        SandboxMode.ReadOnly => [SandboxMode.WorkspaceWrite, SandboxMode.DangerFullAccess],
        SandboxMode.WorkspaceWrite => [SandboxMode.DangerFullAccess],
        _ => null,
    };

    /// <summary>
    /// 校验一对 schema 表达不出来的参数：<c>sandbox_permissions</c> 与 <c>justification</c>
    /// 必须同行，且理由不能是空白（上游 <c>validateEscalationArgs</c>）。
    /// </summary>
    /// <param name="sandboxPermissions">模型给的 <c>sandbox_permissions</c>；没给时为 <see langword="null"/>。</param>
    /// <param name="justification">模型给的 <c>justification</c>；没给时为 <see langword="null"/>。</param>
    /// <exception cref="InvalidOperationException">配对不成立，或理由为空白。</exception>
    /// <remarks>
    /// <para>
    /// <b>"没给"与"给了空串"是两件事。</b> 上游判的是 <c>!== undefined</c>，所以空串算"给了"——
    /// 一个空的 <c>sandbox_permissions</c> 仍然要求一句理由。本仓用 <see langword="null"/>
    /// 表达"没给"，语义逐字对齐。
    /// </para>
    /// <para>
    /// <b>空白按 JS 的 <c>trim()</c> 判，不按 .NET 的 <see cref="string.Trim()"/>。</b>
    /// 两者在四个字符上分歧且方向相反：只有 U+FEFF（BOM）的一句话，上游**算空白**（抛），
    /// .NET 的 <c>Trim()</c> 会把它留下、于是那句话成了"非空理由"。判据
    /// <c>TreatsOnlyABomJustificationAsBlank</c> 钉这一格；<see cref="JsText"/> 是这条语义
    /// 在本仓的唯一实现。
    /// </para>
    /// </remarks>
    public static void ValidateArguments(string? sandboxPermissions, string? justification)
    {
        if (sandboxPermissions is not null && justification is null)
        {
            throw new InvalidOperationException(
                "invalid escalation: sandbox_permissions requires a justification");
        }

        if (justification is not null && sandboxPermissions is null)
        {
            throw new InvalidOperationException(
                "invalid escalation: justification is only valid together with sandbox_permissions");
        }

        if (justification is not null && JsText.Trim(justification).Length == 0)
        {
            throw new InvalidOperationException("invalid justification: expected a non-empty sentence");
        }
    }

    /// <summary>给模型看的拒绝标记：一句话点名是在哪个模式下被拒的（上游 <c>sandboxDenialMarker</c>）。</summary>
    /// <param name="mode">被拒那次调用的有效模式。</param>
    /// <returns>标记行，逐字。</returns>
    public static string DenialMarker(SandboxMode mode) =>
        $"[sandbox: file access denied under {SandboxModes.ToWire(mode)} mode]";

    /// <summary>
    /// 同轮升级提示：只有组合公告了升级字段时才随拒绝一起出现（上游 <c>escalationHintMarker</c>）。
    /// </summary>
    /// <param name="subject">这一族的动作名词（bash 是 <c>command</c>，文件系统是 <c>operation</c>）。</param>
    /// <returns>提示行，逐字（含那个长破折号）。</returns>
    /// <remarks>
    /// <b>为什么提示要随拒绝一起带出来。</b> 上游注释：提示要活在**决策点**，否则被许可的那次
    /// 重试就要靠模型记得工具描述里写过什么。
    /// </remarks>
    public static string HintMarker(string subject) =>
        "[sandbox: escalation available — retry this exact " + subject
        + " once with sandbox_permissions (the narrowest wider mode that suffices) + justification;"
        + " the approval prompt asks the user]";

    /// <summary><c>sandbox_permissions</c> 参数的描述（上游 <c>sandboxPermissionsDescription</c>）。</summary>
    /// <param name="subject">这一族的动作名词。</param>
    /// <returns>参数描述，逐字。</returns>
    public static string PermissionsDescription(string subject) =>
        "The narrowest wider sandbox mode for a one-shot retry of the exact " + subject
        + " the sandbox just denied; the retry asks the user for approval.";

    /// <summary>
    /// 在执行之前把一次沙箱升级请求走完审批（上游 <c>approveEscalation</c>）。
    /// </summary>
    /// <param name="request">要判的那次升级。</param>
    /// <param name="approval">工具层手上的审批原料。</param>
    /// <returns>批准下来的模式，只对**问了的那一次调用**有效。</returns>
    /// <exception cref="InvalidOperationException">目标不严格更宽、缺审批通道、缺代理、或人没批准。</exception>
    /// <remarks>
    /// <para>
    /// <b>顺序是契约，而且是失败关闭的：</b> ① 重复有效模式 ⇒ 直接返回，**不问**；
    /// ② 不严格更宽（含词表外的目标）⇒ 抛，**不问**；③ 没有审批服务 ⇒ 抛；④ 没有代理 ⇒ 抛；
    /// ⑤ 问，然后按四种结局各给一句自己的文案。把 ③④ 挪到 ⑤ 之后、或者把 ② 挪到 ⑤ 之后，
    /// 都会让"问了一次不该问的"变成常态——上游那几条判据都是用 <c>ask</c> 一次都没被叫过来钉这件事的。
    /// </para>
    /// <para>
    /// <b>"重复有效模式"用**线格式字符串**比，不用枚举比。</b> 上游比的是
    /// <c>mode === effectiveMode</c>（两个字符串）；本仓把有效模式投影成线格式再比。
    /// 后果只有一处可观测：有效模式是词表之外的枚举值时，<see cref="SandboxModes.ToWire"/>
    /// 在这里就抛（<see cref="ArgumentOutOfRangeException"/>），而不是在这里"认出重复"。
    /// 判据 <c>RefusesAnOutOfRangeEffectiveModeInsteadOfInventingAWireSpelling</c> 钉它。
    /// </para>
    /// </remarks>
    public static async Task<SandboxMode> ApproveAsync(EscalationRequest request, EscalationApproval approval)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(approval);

        var requested = request.RequestedMode;
        var effective = SandboxModes.ToWire(request.EffectiveMode);

        // ① 重复当前模式：不需要审批，也不该问人（问一次"要不要保持现状"只会教模型乱试）。
        if (string.Equals(requested, effective, StringComparison.Ordinal))
        {
            return request.EffectiveMode;
        }

        // ② 严格更宽是**执行期**检查，刻意不是 schema 约束（enum 是封闭目标词表，
        //    有效模式是每次调用的真相）。
        var wider = WiderModes(request.EffectiveMode);
        if (!SandboxModes.TryParse(requested, out var target) || wider is null || !wider.Contains(target))
        {
            throw new InvalidOperationException(
                $"sandbox escalation to \"{requested}\" is not strictly wider than"
                + $" this call's current \"{effective}\" mode");
        }

        // ③④ 缺通道 / 缺代理：两句不同的文案，因为模型该做的下一件事不同。
        if (approval.Approver is null)
        {
            throw new InvalidOperationException(
                $"sandbox escalation to \"{requested}\" requires approval,"
                + " but no approval service is composed");
        }

        if (approval.Agent is null)
        {
            throw new InvalidOperationException(
                $"sandbox escalation to \"{requested}\" requires approval,"
                + " but the call has no agent to route it through");
        }

        // 自足的审计理由：审批/asked 会把它存起来，而目标模式是这份授权的身份的一部分。
        var outcome = await approval.Approver.AskAsync(new EscalationAsk
        {
            Agent = approval.Agent,
            ToolName = approval.ToolName,
            CallId = approval.CallId,
            Reason = $"escalate sandbox to {requested}: {request.Justification}",
            DisplayReason = new EscalationDisplayReason
            {
                En = $"Allow this operation with {requested} permissions: {request.Justification}",
                Zh = $"允许本次操作使用 {requested} 权限：{request.Justification}",
            },
            Signal = approval.Signal,
        }).ConfigureAwait(false);

        return outcome switch
        {
            // schema 的 enum 已经把目标钉在封闭词表里，上面那句检查又证明了它严格更宽。
            ApprovalOutcome.AllowedOnce => target,
            ApprovalOutcome.Rejected => throw new InvalidOperationException(
                $"the user rejected escalating this {request.Subject} to \"{requested}\";"
                + " it stays denied, so stop and explain instead of working around it"),
            ApprovalOutcome.Cancelled => throw new InvalidOperationException(
                $"approval for escalating to \"{requested}\" was cancelled"),
            ApprovalOutcome.Unavailable => throw new InvalidOperationException(
                $"sandbox escalation to \"{requested}\" requires approval,"
                + " but no approval channel is available"),

            // 上游的 `assertNever`：四种结局之外的值在 JS 里编不出来，在 C# 里一个转型就能造出来。
            _ => throw new InvalidOperationException(
                $"unknown approval outcome: {(int)outcome} is not part of the closed vocabulary"),
        };
    }
}
