namespace Dsh.Sandbox.Policy;

using System.Text.Json.Nodes;

using Dsh.Cordis;
using Dsh.Session;
using Dsh.Session.Format;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;

using PromptService = Dsh.SystemPrompt.SystemPrompt;

/// <summary>
/// 沙箱策略的家（上游 <c>ctx.sandboxPolicy</c>）：部署级后备值 ＋ 逐会话解析那条
/// "有效模式 = 批准覆盖 ＞ 会话覆盖 ＞ 部署默认"的优先级链。
/// </summary>
/// <remarks>
/// <para>
/// <b>它是"谁来执行"的下游、也是"这一调用受什么约束"的上游。</b> 上游注释把界限写得清楚：
/// 执行侧（文件系统、一次性 bash、终端后端）从这里读**同一份**解析结果，而每个后端保留
/// 自己的执行方言、每个工具保留自己的拒绝与升级指引。所以这个类里**不能**出现"哪些能力被挂上了"
/// 的判断——那属于执行侧。
/// </para>
/// <para>
/// <b>会话状态在每个操作边界读一次，执行器保持无会话。</b> 上游原话："The service reads session
/// state once at each operation boundary; executors and providers remain session-free."
/// 于是一个调用方把策略解析完再往下传，执行器不需要知道 <c>Session</c> 是什么。
/// </para>
/// </remarks>
public sealed class SandboxPolicyService : ISandboxPolicyResolver
{
    /// <summary>服务名（<c>ctx.get('sandboxPolicy')</c>）。</summary>
    public const string ServiceName = "sandboxPolicy";

    /// <summary>运行时上下文的名字（上游 <c>name: 'sandbox:policy'</c>）。</summary>
    public const string PolicyContextName = "sandbox:policy";

    /// <summary>
    /// 作为 cordis 插件加载（上游 <c>SandboxPolicyService</c> 的 <c>static inject</c> ＋ 构造期
    /// <c>super(ctx, 'sandboxPolicy')</c>）。
    /// </summary>
    /// <remarks>
    /// <b><c>inject</c> 与 <c>config</c> 都不能省。</b> 少 <c>inject</c> 的话，投影注册表还没装好
    /// 就要注册单元（构造函数里那句话会抛）；少 <c>config</c> 的话，<c>mode: 'yolo'</c> 会一路
    /// 走到构造函数里才被 <see cref="SandboxPolicyConfigSchema.Parse"/> 拒——而内核在
    /// <c>Fiber.ResolveConfig</c> 里已经有一层校验，删掉它就没有"加载期失败"这条路径了。
    /// </remarks>
    public static readonly Plugin Plugin = new(
        static (ctx, config) =>
        {
            _ = new SandboxPolicyService(ctx, SandboxPolicyConfigSchema.Parse(config));
            return Effect.None.Instance;
        },
        "sandbox-policy",
        new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [SessionProjectionRegistry.ServiceName] = null,
        },
        SandboxPolicyConfigSchema.Node);

    private readonly SessionProjectionRegistry _projections;

    /// <summary>构造服务、注册投影单元，并在 <c>systemPrompt</c> 到位后贡献一条运行时上下文。</summary>
    /// <param name="ctx">挂载上下文；服务和两条注册的生命周期都跟着它的 fiber。</param>
    /// <param name="config">已规范化的部署配置。</param>
    /// <exception cref="ArgumentNullException"><paramref name="ctx"/> 或 <paramref name="config"/> 为 <see langword="null"/>。</exception>
    /// <exception cref="InvalidOperationException">工作区根不是绝对路径，或投影注册表没装。</exception>
    /// <remarks>
    /// <b>构造函数做三件事，而且顺序有讲究。</b> ① 解析并落定根（相对路径要在**加载**这一瞬间失败，
    /// 不能等到第一次 <see cref="Resolve"/>）；② 把自己提供成服务；③ 注册投影单元 ＋ 预约
    /// <c>systemPrompt</c>。把 ③ 挪到 ① 前面，一次坏的 <c>workspaceRoot</c> 会留下一个已经
    /// 注册好的单元，撤销它就得靠 fiber 回滚——而那条路径没有判据。
    /// </remarks>
    public SandboxPolicyService(Context ctx, SandboxPolicyConfig config)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(config);

        DefaultMode = config.Mode;
        WorkspaceRoot = ResolveWorkspaceRoot(config.WorkspaceRoot ?? Environment.CurrentDirectory);

        ctx.Provide(ServiceName, this);

        _projections = ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName)
            ?? throw new InvalidOperationException(
                "sandbox-policy requires the sessionProjections service; load SessionProjectionRegistry first");

        // caller: ctx —— 这次注册跟着本插件的 fiber 走，卸载时键一起消失。
        _ = _projections.Register(SandboxModeProjection.Instance, ctx);

        // 两条触发路径、一个动作：prompt 已经在场就**当场**贡献，不在场才挂延迟注入。
        //
        // ⚠️ 这不是"双闸门"，是补一个本仓特有的时序缺口：我们的
        // `await ctx.Plugin(...).AwaitAsync()` 只等**自己**那个 fiber，不等它 `ctx.Inject`
        // 出来的子 fiber（上游 cordis 的 await plugin 会把后代一起等）。于是只挂 Inject 时，
        // 装载完立刻装配会有一段时间看不到这条上下文——`RendersTheExactPolicy…` 在冷构建
        // 第一跑上就撞到过（`Actual: null`，第二跑又绿）。依赖在场时同步跑，正好是上游
        // `ctx.inject` 在依赖满足时的行为（`C295`）。
        if (ctx.Get<PromptService>(PromptService.ServiceName, strict: false) is not null)
        {
            ContributeToPrompt(ctx);
        }
        else
        {
            _ = ctx.Inject(
                new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    [PromptService.ServiceName] = null,
                },
                (scope, _) =>
                {
                    ContributeToPrompt(scope);
                    return Effect.None.Instance;
                },
                "sandbox-policy/system-prompt");
        }
    }

    /// <summary>部署默认模式——会话覆盖之下的那一层。</summary>
    public SandboxMode DefaultMode { get; }

    /// <summary>没有会话 <c>cwd</c> 时的绝对后备根。</summary>
    public string WorkspaceRoot { get; }

    /// <summary>
    /// 会话模式覆盖的**唯一**写路径：往日志里追加一条 <c>sandbox/mode</c>
    /// （上游 <c>setSandboxMode</c>）。
    /// </summary>
    /// <param name="session">覆盖值所属的会话。</param>
    /// <param name="mode">这个会话之后每一次受约束的调用跑在什么模式下（直到下一次切换）。</param>
    /// <exception cref="ArgumentNullException"><paramref name="session"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <b>切换**就是**那条事件，没有任何旁路写状态的方式。</b> 上游原话："the switch IS its event;
    /// nothing mutates mode state out of band"。副作用是覆盖值靠重放就能活过重启、两个会话永远
    /// 看不到对方的状态，也不需要外部配置存储。生效时机是**这个会话的下一次**受约束调用。
    /// </remarks>
    public static void SetSandboxMode(Session session, SandboxMode mode)
    {
        ArgumentNullException.ThrowIfNull(session);

        session.Append(new SandboxModeEvent(mode));
    }

    /// <summary>为一个能力调用解析出完整策略（上游 <c>resolve</c>）。</summary>
    /// <param name="request">可选的会话与已批准的模式覆盖；<see langword="null"/> 表示无代理调用。</param>
    /// <returns>解析出来的模式与绝对工作区根，带上调用方会话的身份（如果有）。</returns>
    /// <remarks>
    /// <para>
    /// <b>三级优先级，逐级 <c>??</c>：</b> 批准覆盖 ＞ 会话最后一条 <c>sandbox/mode</c> ＞ 部署默认。
    /// 上一级为 <see langword="null"/> 才往下走，所以"批准覆盖恰好等于默认值"与"没有批准覆盖"
    /// 在结果上相同、在路径上不同——这正是"先到的那一个赢"这类判据容易写错的地方。
    /// </para>
    /// <para>
    /// <b>会话 <c>cwd</c> 是它的工作区边界，配置的根只是后备。</b> 有会话就**一律**用会话的
    /// <c>cwd</c>，哪怕配置里写着别的根——否则一个部署级的根会静默覆盖掉每个会话自己的边界。
    /// </para>
    /// </remarks>
    /// <summary>L4 窄接口的实现：不带参数解析一次（上游 <c>sandboxPolicy.resolve()</c>）。</summary>
    /// <returns>这次调用的模式与工作区根。</returns>
    SandboxExecutionPolicy ISandboxPolicyResolver.Resolve() => Resolve(null);

    public SandboxExecutionPolicy Resolve(SandboxPolicyRequest? request = null)
    {
        request ??= new SandboxPolicyRequest();

        var session = request.Session;
        var mode = request.Mode
            ?? (session is null ? null : OverrideOf(session))
            ?? DefaultMode;
        var root = ResolveWorkspaceRoot(session?.Header.Cwd ?? WorkspaceRoot);

        return new SandboxExecutionPolicy(mode, root, session?.Id);
    }

    /// <summary>读会话覆盖值，但**不**叠部署默认（上游 <c>overrideOf</c>）。</summary>
    /// <param name="session">日志提供覆盖值的会话。</param>
    /// <returns>最后一条已记录的切换；一条都没有时是 <see langword="null"/>。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="session"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <b>它必须能与 <see cref="DefaultMode"/> 分开问。</b> 上游注释："Read the session override
    /// without applying the deployment default." 合成一个方法的话，"这个会话从没被切换过"
    /// 与"它被切成恰好等于默认值"就分不开了，而前者在 HMR 卸载之后应当消失、后者不应当。
    /// </remarks>
    public SandboxMode? OverrideOf(Session session)
    {
        ArgumentNullException.ThrowIfNull(session);

        if (!_projections.TryGetState(session, SandboxModeProjection.UnitKey, out var state))
        {
            return null;
        }

        // 状态是那三个拼法之一（schema 已保证）；认不出的拼法当"没有覆盖"而不是当默认值——
        // 静默落回默认值会把"日志里有第四种模式"这件事故改写成"它是只读"。
        return state is JsonValue value
            && value.TryGetValue<string>(out var wire)
            && SandboxModes.TryParse(wire, out var mode)
                ? mode
                : null;
    }

    /// <summary>把策略贡献成 <c>sandbox:policy</c> 运行时上下文（上游 <c>ctx.inject(['systemPrompt'], …)</c>）。</summary>
    /// <param name="caller">这次注册归谁：<c>systemPrompt</c> 已经在场时是插件自己的上下文，
    /// 延迟注入时是注入出来的子上下文。两种情况下卸载都会把它一起撤掉。</param>
    /// <remarks>
    /// <b>正文是"每次装配时求值"的提供者，不是常量。</b> 会话可以在两次装配之间切换模式，
    /// 而常量会把第一次装配的值钉死在整个进程上。上游把这条写进模块注释："replay reconstructs
    /// the same mode and root the enforcing consumers resolve without rewriting the stable system prompt"
    /// ——可变的策略进**运行时上下文**，稳定的那段系统提示词不动。
    /// </remarks>
    private void ContributeToPrompt(Context caller)
    {
        if (caller.Get<PromptService>(PromptService.ServiceName, strict: false) is not { } prompt)
        {
            return;
        }

        _ = prompt.Context(
            new PromptContext
            {
                Name = PolicyContextName,
                Order = prompt.GetContextOrder("SANDBOX_POLICY"),
                Text = PromptText.Dynamic(context =>
                    context.Agent is { } subject
                        ? SandboxPolicyPrompt.Render(Resolve(new SandboxPolicyRequest(subject.Session)))
                        : string.Empty),
            },
            caller);
    }

    /// <summary>保留执行世界的拼法：绝对性在这里判，归一化交给执行侧的主机。</summary>
    /// <param name="path">候选根。</param>
    /// <returns>原样的路径。</returns>
    /// <exception cref="InvalidOperationException">不是绝对路径。</exception>
    /// <remarks>
    /// <para>
    /// <b>只判绝对性、不做归一化。</b> 上游原话："Preserve execution-world spelling; enforcing
    /// providers resolve filesystem identity on their host." 判据 <c>/ws/../ws/./sub</c> 要求
    /// 原样返回——把 <c>..</c> 折掉会让"会话 <c>cwd</c> 指着符号链接的父目录"这一类路径
    /// 在策略层就被改写，而改写它的人并不知道执行侧会怎么解析身份。
    /// </para>
    /// <para>
    /// <b>绝对性判定用 <see cref="SessionFormatPaths.IsAbsolute"/>，不用 <see cref="Path.IsPathFullyQualified(string)"/>。</b>
    /// 后者在 Windows 上把 <c>/ws/x</c> 判成**非**绝对，而 JS 的 <c>path.isAbsolute</c> 判成绝对
    /// ——上游那条"保留绝对执行世界根"的判据用的正是 <c>/ws/../ws/./sub</c>。
    /// </para>
    /// </remarks>
    private static string ResolveWorkspaceRoot(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        if (!SessionFormatPaths.IsAbsolute(path))
        {
            throw new InvalidOperationException(
                "sandbox-policy: workspace root must be an absolute execution-world path");
        }

        return path;
    }
}
