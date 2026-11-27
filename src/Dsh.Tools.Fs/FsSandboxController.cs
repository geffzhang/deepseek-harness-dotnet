namespace Dsh.Tools.Fs;

using Dsh.Tools;

using Dsh.Cordis;
using Dsh.Fs;
using Dsh.Sandbox;
using Dsh.Session;

/// <summary>
/// `write`／`edit` 共用的沙箱升级面（上游 <c>tool-fs/src/sandbox.ts</c>，131 行）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它由 <c>ctx.fs.sandboxMode</c> 这一个能力事实推出来</b>：后端报 <see langword="null"/>
/// （裸本地后端）⇒ 不宣告任何升级目标、也不解析策略；报了模式（沙箱后端）⇒ 宣告三个目标、
/// 并且**必须有** <c>sandboxPolicy</c>——缺了就抛，因为"围栏着却没有策略可解析"意味着每次调用
/// 都无法换算出模式。
/// </para>
/// <para>
/// <b>两个变更工具共用一份</b>，所以"bash 能升级、文件工具不能"这种不对称不会在这里长出来：
/// 词表与失败关闭的审批编排都在 L4 的 <see cref="EscalationRules"/>，本类只做接线。
/// </para>
/// </remarks>
public sealed class FsSandboxController
{
    private readonly Context _ctx;
    private readonly ISandboxPolicySeam? _policy;

    /// <summary>按当前挂载的后端造一个控制器。</summary>
    /// <param name="ctx">插件上下文。</param>
    /// <exception cref="InvalidOperationException">后端围栏，但没有 <c>sandboxPolicy</c>。</exception>
    public FsSandboxController(Context ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        _ctx = ctx;

        var defaultMode = ctx.Get<FileSystem>(FileSystem.ServiceName, strict: false)?.SandboxMode;
        EscalationModes = defaultMode is null ? [] : EscalationRules.Targets;
        _policy = defaultMode is null
            ? null
            : ctx.Get<ISandboxPolicySeam>(SandboxPolicyServiceName);

        if (defaultMode is not null && _policy is null)
        {
            throw new InvalidOperationException(
                "tool-fs: the mounted filesystem confines but sandboxPolicy is missing");
        }
    }

    /// <summary>策略服务的名字（上游 <c>ctx.get('sandboxPolicy')</c>）。</summary>
    public const string SandboxPolicyServiceName = "sandboxPolicy";

    /// <summary>审批通道的服务名（`C394`）；缺席时升级**失败关闭**，不会被静默忽略。</summary>
    public const string ApproverServiceName = "escalationApprover";

    /// <summary>这次组合宣告的升级目标；不围栏时为空。</summary>
    /// <remarks><b>空集就是"不宣告"</b>：工具的参数表里因此不会出现那两个字段，校验器在
    /// <c>execute</c> 之前就会拒掉它们——这比"宣告了再在运行时拒绝"干净。</remarks>
    public IReadOnlyList<SandboxMode> EscalationModes { get; }

    /// <summary>解析这次变更该盖哪个策略（上游 <c>resolvePolicy</c>）。</summary>
    /// <param name="toolName">变更工具的名字（审批留痕用）。</param>
    /// <param name="sandboxPermissions">模型请求的升级目标；<see langword="null"/> 表示没请求。</param>
    /// <param name="justification">升级理由；与上面成对出现。</param>
    /// <param name="exec">当前工具执行。</param>
    /// <returns>要盖到这次变更上的策略；不围栏的后端为 <see langword="null"/>。</returns>
    /// <exception cref="ArgumentException">升级参数不成对（<see cref="EscalationRules.ValidateArguments"/>）。</exception>
    /// <exception cref="InvalidOperationException">请求了升级，但这次组合里没有可升级的后端（`C394` 之前也包含"升级分支未接线"）。</exception>
    /// <remarks>
    /// <b>⚠️ 升级分支本片没接线（`C394`）。</b> 它要 <c>IEscalationApprover</c> 的服务实例
    /// （L4 的 <see cref="EscalationRules.ApproveAsync"/> 已经写好编排），而那个服务在本仓
    /// 还没有提供者。**现在请求升级会响亮失败**，而不是被静默忽略——一次"我要求放宽、
    /// 系统当作没听见、照样按只读拒"的调用，模型会以为重试有用。
    /// </remarks>
    public async Task<SandboxExecutionPolicy?> ResolvePolicyAsync(
        string toolName,
        string? sandboxPermissions,
        string? justification,
        ToolExecution exec)
    {
        ArgumentNullException.ThrowIfNull(toolName);
        ArgumentNullException.ThrowIfNull(exec);

        EscalationRules.ValidateArguments(sandboxPermissions, justification);

        var standing = _policy?.Resolve(exec.Agent);
        if (sandboxPermissions is null || justification is null)
        {
            return standing;
        }

        if (EscalationModes.Count == 0)
        {
            throw new InvalidOperationException(
                "sandbox_permissions is not available in this composition (no sandboxing filesystem to escalate)");
        }

        // ⚠️ **审批必须在任何执行之前走完**（上游同序）。`EscalationRules.ApproveAsync`
        //    自己负责：重复当前模式不问人、严格更宽检查、缺通道／缺代理失败关闭、
        //    以及把四种结局逐个映射成不同的原因。这里只负责把本层的事实交给它。
        var approver = _ctx.Get<IEscalationApprover>(ApproverServiceName, strict: false);
        var request = new EscalationRequest
        {
            RequestedMode = sandboxPermissions,
            Justification = justification,
            EffectiveMode = standing!.Mode,
            Subject = toolName,
        };
        var approval = new EscalationApproval
        {
            Approver = approver,
            Agent = exec.Agent,
            CallId = exec.CallId,
            ToolName = toolName,
            Signal = exec.Signal,
        };
        var approved = await EscalationRules.ApproveAsync(request, approval).ConfigureAwait(false);

        // 批准只盖**模式**这一格；工作区边界与会话身份仍来自原本那一份常驻策略，
        // 否则一次升级会顺手把调用限制到别的目录。
        return new SandboxExecutionPolicy(approved, standing.WorkspaceRoot, standing.SessionId);
    }

    /// <summary>把 provider 抛出的错误翻成模型看得懂的拒绝标记（上游 <c>mapError</c>）。</summary>
    /// <param name="error">变更时抛出的值。</param>
    /// <param name="policy">盖在这次调用上的策略（标记里要点名模式）。</param>
    /// <returns>沙箱拒绝 ⇒ 换过文案的 <see cref="FsError"/>；其余**原样返回同一个对象**。</returns>
    /// <remarks>
    /// <para>
    /// <b>保留结构化码，只换文案。</b> 上游注释：<c>ToolRuntime</c> 只为 <c>HarnessError</c>
    /// 填 <c>result.error</c>，用一个普通 <c>Error</c> 会把重试与观察者赖以分辨的码抹掉。
    /// </para>
    /// <para>
    /// <b>标记与 bash 逐字相同</b>（<see cref="EscalationRules.DenialMarker"/> ＋
    /// <see cref="EscalationRules.HintMarker"/>）：模型识别的是那段文本，两处各写一份会让
    /// "换了个工具就不认识这个标记了"。
    /// </para>
    /// </remarks>
    public Exception MapError(Exception error, SandboxExecutionPolicy? policy)
    {
        ArgumentNullException.ThrowIfNull(error);

        if (error is not FsError { Code: FsErrorCodes.SandboxDenied })
        {
            return error;
        }

        var mode = policy?.Mode ?? SandboxMode.WorkspaceWrite;
        return new FsError(
            EscalationRules.DenialMarker(mode) + "\n" + EscalationRules.HintMarker("operation"),
            FsErrorCodes.SandboxDenied,
            error);
    }
}
