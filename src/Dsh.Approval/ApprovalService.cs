namespace Dsh.Approval;

using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Scope;
using Dsh.Session;
using Dsh.SystemPrompt;
using Dsh.Tools;

/// <summary>审批接缝：提问、取消、审计，以及逐会话的策略。缺应答者一律失败关闭。</summary>
/// <remarks>
/// <para>
/// <b>"批准"只对这一次动作有效。</b> 词表里没有"永远允许"——那不是漏了，而是这条接缝的立场：
/// 一次点击只兑现一次，长期放行要靠策略（<c>never</c> / <c>ask</c>）而不是靠回答。
/// </para>
/// <para>
/// <b>审计是**一对**事件，而且必须被回合包住。</b> 上游的理由写得很硬：回合是耐久日志的提交/重放边界，
/// 落在回合之间的事件与"崩溃尾巴"在重放时无法区分，会被静默丢弃。所以 <see cref="RequestAsync"/>
/// 的第一件事不是记账，而是拒绝"当前不在一个打开的回合里"。
/// </para>
/// </remarks>
public sealed class ApprovalService : IToolApprovalSeam
{
    /// <summary>服务表里的名字（上游 <c>super(ctx, 'approval')</c>）。</summary>
    public const string ServiceName = "approval";

    /// <summary>应答者链的事件名（上游 <c>'approval/request'</c>）。</summary>
    public const string RequestEvent = "approval/request";

    /// <summary>运行时上下文条目的名字（上游 <c>name: 'approval:policy'</c>）。</summary>
    public const string PolicyContextName = "approval:policy";

    /// <summary>模型可见的 <c>never</c> 声明（上游 <c>NEVER_SENTENCE</c>，逐字）。</summary>
    public const string NeverSentence =
        "Approval prompts are disabled in this session: actions that require approval are rejected automatically — "
        + "do not request sandbox escalation (do not set `sandbox_permissions`).";

    /// <summary>模型可见的 <c>ask</c> 声明（上游 <c>ASK_SENTENCE</c>，逐字）。</summary>
    public const string AskSentence =
        "Approval policy: ask. Operations that require approval may ask through the configured answerers; "
        + "without an available answerer, the request fails closed.";

    /// <summary>不在回合内提问时抛的那句话（上游逐字，含它给的三段理由）。</summary>
    private const string OutsideTurnMessage =
        "approval.request() outside an open turn: the approval/asked + approval/decided audit pair "
        + "must be turn-enclosed (a bare event between turns is crash-tail garbage on reload). "
        + "Ask from inside the turn that needs the decision.";

    /// <summary>越界的策略值在 append 之前抛的那句话（上游逐字，它把词表又写了一遍）。</summary>
    private const string PolicyVocabularyMessage = "approval policy must be one of \"ask\" or \"never\"";

    private readonly Context _ctx;
    private readonly ApprovalConfig _config;

    /// <summary>装载这个服务。</summary>
    /// <param name="ctx">插件上下文。</param>
    /// <param name="config">已规范化的配置。</param>
    /// <remarks>
    /// <b><c>systemPrompt</c> 是"有就贡献"的依赖，不是必需品。</b> 上游写的是
    /// <c>ctx.inject(['systemPrompt'], …)</c>：提示词服务不在场时这条服务照样能提问、能记账。
    /// 本仓照 `C294` 的处置分两条路：**在场就同步贡献、不在场才挂延迟注入**——
    /// 因为我们的 <c>AwaitAsync</c> 不等 <c>ctx.Inject</c> 出来的子 fiber，只挂延迟注入会在
    /// "装载完立刻装配"的那一小段时间里看不见这条上下文（冷构建首跑拿到 <c>null</c>）。
    /// </remarks>
    public ApprovalService(Context ctx, ApprovalConfig config)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(config);

        _ctx = ctx;
        _config = config;
        ctx.Provide(ServiceName, this);

        if (ctx.Get<SystemPrompt>(SystemPrompt.ServiceName, strict: false) is not null)
        {
            ContributeToPrompt(ctx);
        }
        else
        {
            _ = ctx.Inject(
                new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    [SystemPrompt.ServiceName] = null,
                },
                (scope, _) =>
                {
                    ContributeToPrompt(scope);
                    return Effect.None.Instance;
                },
                "approval/system-prompt");
        }
    }

    /// <summary>这个服务的插件声明（上游是 <c>class ApprovalService extends Service</c>）。</summary>
    /// <remarks>
    /// <b>本仓没有 <c>Service</c> 基类</b>（`C293` 同族的载体差）：服务名由
    /// <see cref="Context.Provide"/> 登记，配置 schema 挂在插件声明的第四格上。
    /// <c>inject</c> 这一格只写**必需**依赖——本服务没有（提示词是"有就贡献"），所以是空表。
    /// </remarks>
    public static readonly Plugin Plugin = new(
        static (ctx, config) =>
        {
            _ = new ApprovalService(ctx, ApprovalConfigSchema.Parse(config));
            return Effect.None.Instance;
        },
        "approval",
        new Dictionary<string, object?>(StringComparer.Ordinal),
        ApprovalConfigSchema.Node);

    /// <summary>记录一条策略覆盖（上游 <c>setApprovalPolicy</c>）。</summary>
    /// <param name="session">覆盖归属的会话。</param>
    /// <param name="policy">切换之后的策略。</param>
    /// <exception cref="ArgumentOutOfRangeException">策略不在封闭词表里。</exception>
    /// <remarks>
    /// <para>
    /// <b>先拒再写，而且拒的那一侧抛的是上游那句原话。</b> 越界的值只可能从强转进来
    /// （C# 的枚举没有封闭性），所以这个守卫是活的；而它的文案把词表又写了一遍
    /// （<c>"ask" or "never"</c>），于是那句话只能由判据钉住（`C244` 的形状）。
    /// 异常类型本身是另一处载体差：上游抛 <c>TypeError</c>，本仓抛
    /// <see cref="ArgumentOutOfRangeException"/>（`C297`）。
    /// </remarks>
    public static void SetApprovalPolicy(Session session, ApprovalPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!ApprovalPolicies.All.Contains(policy))
        {
            throw new ArgumentOutOfRangeException(nameof(policy), policy, PolicyVocabularyMessage);
        }

        session.Append(new ApprovalPolicyEvent(policy));
    }

    /// <summary>切换一个**活**代理的策略，并把这次转变排给它下一步（上游 <c>setPolicy</c>）。</summary>
    /// <param name="agent">策略正在改变的活代理。</param>
    /// <param name="policy">新的有效策略。</param>
    /// <remarks>
    /// <para>
    /// <b>值没变就是空操作，连通知都不发。</b> 上游先比再写；缺了这一步，一次"设成它已经是的那个值"
    /// 会往日志里堆一条 <c>approval/policy</c> 并给模型发一句"策略变了"——而它其实没变。
    /// </para>
    /// <para>
    /// <b>通知走 <see cref="IAgent.Inject"/>：排进下一次前步，而且不唤醒驱动器。</b>
    /// 上游的 <c>inject</c> 就是 <c>send(msg, 'next-step', /* wake */ false)</c>——正在跑的驱动器
    /// 在最近的步边界取走它，空闲的驱动器**不会**被它吵醒（那是 <c>steer</c> 与 <c>followup</c> 的差别）。
    /// 本仓 <see cref="IAgent.Inject"/> 的契约同文，但**它今天还没有真实现者**（`ReactLoopAgent` 未落）
    /// ⇒ "进了 next-step 那一队且不唤醒"这半只有假的代理能记录，真实现的判据随那一片补（`C298`）。
    /// </para>
    /// </remarks>
    public void SetPolicy(IAgent agent, ApprovalPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(agent);

        var previous = EffectivePolicy(agent.Session);
        if (previous == policy)
        {
            return;
        }

        SetApprovalPolicy(agent.Session, policy);
        agent.Inject(
            Messages.CreateUserMessage(
                [new TextBlock(
                    $"The approval policy changed from \"{ApprovalPolicies.ToWire(previous)}\" "
                    + $"to \"{ApprovalPolicies.ToWire(policy)}\" (changed by the user).")],
                new UserApprovalMessageSource()));
    }

    /// <summary>问应答者链，决定这一次只读请求（上游 <c>request</c>）。</summary>
    /// <param name="request">待决的提问（代理、工具身份、原因、信号）。</param>
    /// <returns>封闭的结局；<see cref="ApprovalOutcome.AllowedOnce"/> 是唯一的放行。</returns>
    /// <exception cref="InvalidOperationException">当前不在一个打开的回合里，或任一条审计事件在提交点之前失败。</exception>
    /// <remarks>
    /// <para>
    /// <b>三条归一化，全部是"往失败关闭那一侧"。</b> 信号已中止 ⇒ <c>cancelled</c>；
    /// 应答者抛错 ⇒ <c>unavailable</c>；应答者返回一个非词表的值 ⇒ <c>unavailable</c>。
    /// 上游的措辞是"a throwing answerer must fail the QUESTION closed, not the caller's tool call open"。
    /// </para>
    /// <para>
    /// <b>提交点之前的失败要抛，提交点之后的观察者失败要吞。</b> 前者是"这条审计没记上"，
    /// 返回一个没被记下的决定会破坏这一对；后者由 <see cref="Session.Append"/> 自己隔离
    /// （观察者抛错不影响日志增长），于是这里的 <c>Append</c> 调用不需要额外保护。
    /// 上游用"磁盘写失败"造前者的判据；本仓造不出那种失败面，改由重入守卫造（`C299`）。
    /// </para>
    /// </remarks>
    public async Task<ApprovalOutcome> RequestAsync(ApprovalRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var session = request.Agent.Session;
        if (!HasOpenTurn(session))
        {
            throw new InvalidOperationException(OutsideTurnMessage);
        }

        var id = new ApprovalRequestId(Guid.NewGuid().ToString("D"));
        session.Append(new ApprovalAskedEvent(id, request.ToolName, request.CallId, request.Reason));
        var outcome = await DecideAsync(request, session).ConfigureAwait(false);
        session.Append(new ApprovalDecidedEvent(id, outcome));
        return outcome;
    }

    /// <summary>部署级默认策略（上游 <c>ctx.approval.config.policy ?? 'ask'</c> 里那一格）。</summary>
    public ApprovalPolicy DefaultPolicy => _config.Policy;

    /// <summary>这个会话自己的策略覆盖，不叠部署默认值。</summary>
    /// <param name="session">供应覆盖的会话。</param>
    /// <returns>最后一条落盘的策略；没有覆盖时为 <see langword="null"/>。</returns>
    public ApprovalPolicy? OverrideOf(Session session)
    {
        ArgumentNullException.ThrowIfNull(session);

        for (var seq = session.Seq.Value - 1; seq >= 0; seq -= 1)
        {
            if (session.EventAt(new SessionSeq(seq)) is ApprovalPolicyEvent policy)
            {
                return policy.Policy;
            }
        }

        return null;
    }

    /// <summary>这个会话此刻的有效策略：它自己的覆盖值，否则部署默认值。</summary>
    /// <param name="session">应用策略的那个会话。</param>
    /// <returns>本次提问要在这个策略下结算。</returns>
    /// <remarks>
    /// <b>schema 已经把缺席的 <c>policy</c> 填成 <c>ask</c>，这里的兜底只为"直接构造"那条路。</b>
    /// 上游那句注释说得很准确：<c>??</c> 只用来收窄可选输入的**类型**，不是第二个默认值。
    /// </remarks>
    public ApprovalPolicy EffectivePolicy(Session session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return OverrideOf(session) ?? _config.Policy;
    }

    /// <summary>日志此刻是否停在一个打开的回合里（有 <c>turn/start</c> 且尚未被 <c>turn/end</c> 关掉）。</summary>
    /// <param name="session">要检查的日志。</param>
    /// <returns>在回合内则真。</returns>
    private static bool HasOpenTurn(Session session)
    {
        for (var seq = session.Seq.Value - 1; seq >= 0; seq -= 1)
        {
            var type = session.EventAt(new SessionSeq(seq))?.Type;
            if (string.Equals(type, SessionEventTypes.TurnStart, StringComparison.Ordinal))
            {
                return true;
            }

            if (string.Equals(type, SessionEventTypes.TurnEnd, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return false;
    }

    /// <summary>派发瀑布，容纳失败，并与请求信号竞速。</summary>
    /// <param name="request">被借用的公开请求。</param>
    /// <param name="session">请求代理的会话（策略查询用）。</param>
    /// <returns>归一化之后的封闭结局。</returns>
    private async Task<ApprovalOutcome> DecideAsync(ApprovalRequest request, Session session)
    {
        var signal = request.Signal;
        if (signal is { IsAborted: true })
        {
            return ApprovalOutcome.Cancelled;
        }

        // `never` 在这里判，**在派发之前**：一个 `prepend: true` 注册的应答者会排在任何
        // "闸门形状的监听器"前面，所以只有服务自己的请求路径能兑现"无论注册顺序都拒绝"。
        if (EffectivePolicy(session) == ApprovalPolicy.Never)
        {
            return ApprovalOutcome.Rejected;
        }

        var answer = DecideAgainstAnswerersAsync(request);
        if (signal is null)
        {
            return await answer.ConfigureAwait(false);
        }

        var settled = new TaskCompletionSource<ApprovalOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = signal.Token.Register(() => settled.TrySetResult(ApprovalOutcome.Cancelled));

        // 答案与信号竞速：先到的那一个赢。信号赢了之后这次结算就是一次"已结算的 no-op"，
        // 晚到的答案按构造被丢弃；`answer` 本身永不抛（它内部已经全部容纳），
        // 这里的 `t.Exception` 仍然读一次，免得将来有人改坏了内部容纳却没人看见。
        // ⚠️ 上游还有一条判据要求"晚到的拒绝不许漏成 unhandled rejection"——.NET 没有那个
        // 致命后果（未观测异常只是诊断），所以判据只判可观测的那一半（`C301`）。
        _ = answer.ContinueWith(
            completed =>
            {
                if (completed.Status == TaskStatus.RanToCompletion)
                {
                    settled.TrySetResult(completed.Result);
                }
                else
                {
                    _ = completed.Exception;
                    settled.TrySetResult(ApprovalOutcome.Unavailable);
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        return await settled.Task.ConfigureAwait(false);
    }

    /// <summary>派发应答者链并把结果归一化成封闭结局。</summary>
    /// <param name="request">被借用的公开请求。</param>
    /// <returns>归一化之后的结局，永不抛。</returns>
    /// <remarks>
    /// <para>
    /// <b>派发用 <see cref="ScopedCarrier"/> 把"这是哪个代理的提问"挂在分发上下文上。</b>
    /// 上游写的是 <c>scopeTarget(req.agent, req.agent)</c>：未打标的监听器全局收得到，
    /// 打了标的只在"它就是派发键或其祖先"时收得到。本仓的载体是 <see cref="ScopedCarrier"/>
    /// （`C249`），过滤器必须**显式**挂到分发上下文上。代价是监听器里读不到这个键
    /// （上游有 <c>carrierKeyOf(this)</c>，本仓的 <see cref="EventCallback"/> 只收参数数组），
    /// 于是"键是哪个对象"只能由它的后果判（`C300`）。
    /// </para>
    /// <para>
    /// <b>同步抛与异步抛走同一条容纳路径。</b> 上游为此特意把调用放进
    /// <c>Promise.resolve().then(...)</c> 里，注释写明"否则一个在第一个 await 之前就抛的监听器
    /// 会逃出容纳"。本仓的 <c>Waterfall</c> 是同步调用，所以 <c>try/catch</c> 天然把两种都接住——
    /// 但这条判据（同步抛的应答者 ⇒ <c>unavailable</c>）仍然必须存在，因为"天然"是当前实现的
    /// 性质，不是接口的承诺。
    /// </para>
    /// </remarks>
    private async Task<ApprovalOutcome> DecideAgainstAnswerersAsync(ApprovalRequest request)
    {
        object? raw;
        try
        {
            var carrier = ScopedCarrier.Target(request.Agent, request.Agent);
            raw = _ctx.Filtered(carrier.Admits).Waterfall(
                RequestEvent,
                [request],
                static () => Task.FromResult<object?>((object)ApprovalOutcome.Unavailable));
        }
        catch (Exception)
        {
            return ApprovalOutcome.Unavailable;
        }

        try
        {
            return await SettleAsync(raw).ConfigureAwait(false);
        }
        catch (Exception)
        {
            return ApprovalOutcome.Unavailable;
        }
    }

    /// <summary>把一条瀑布的返回值摊成封闭结局，非词表的值一律归一成 <c>unavailable</c>。</summary>
    /// <param name="value">最外层监听器的返回值。</param>
    /// <returns>归一化之后的结局。</returns>
    /// <remarks>
    /// <para>
    /// <b>四个分支，一个都不能省</b>（与 <c>AgentEvents.SettleAsync</c> 同一族理由）：
    /// 异步应答者的 <c>Task&lt;ApprovalOutcome&gt;</c> 与最内层的 <c>Task&lt;object?&gt;</c> 不协变；
    /// 同步返回一个结局是合法的；<c>Task</c> 没有值 ⇒ 没有决定 ⇒ 失败关闭；
    /// 别的类型（例如一条答 <c>"yes"</c> 的监听器）⇒ 同样失败关闭。
    /// </para>
    /// <para>
    /// <b>"非词表"包括强转出来的枚举值。</b> 上游的判据是 <c>OUTCOMES.includes(outcome)</c>，
    /// 照抄到这里就是 <see cref="ApprovalOutcomes.All"/> 的包含判定——一个
    /// <c>(ApprovalOutcome)7</c> 在 C# 里是合法值，但在词表之外。
    /// </para>
    /// </remarks>
    private static async Task<ApprovalOutcome> SettleAsync(object? value)
    {
        switch (value)
        {
            case Task<ApprovalOutcome> typed:
                return Normalize(await typed.ConfigureAwait(false));

            case Task<object?> boxed:
                // 装箱的那一路：`Task<object?>` 里可能装着一个结局，也可能装着任何东西
                // （上游那边它是"监听器返回了个不是结局的值"）——两种都按词表收口。
                return (await boxed.ConfigureAwait(false)) is ApprovalOutcome boxedOutcome
                    ? Normalize(boxedOutcome)
                    : ApprovalOutcome.Unavailable;

            case ApprovalOutcome direct:
                return Normalize(direct);

            case Task other:
                await other.ConfigureAwait(false);
                return ApprovalOutcome.Unavailable;

            default:
                return ApprovalOutcome.Unavailable;
        }
    }

    /// <summary>把一个值归一到封闭词表里；不在词表里就是失败关闭。</summary>
    /// <param name="outcome">应答者给的结局。</param>
    /// <returns>词表内的那个值，或 <see cref="ApprovalOutcome.Unavailable"/>。</returns>
    private static ApprovalOutcome Normalize(ApprovalOutcome outcome) =>
        ApprovalOutcomes.All.Contains(outcome) ? outcome : ApprovalOutcome.Unavailable;

    /// <summary>把"当前策略"这条运行时上下文贡献给提示词装配。</summary>
    /// <param name="scope">贡献挂在哪一层（插件自己的上下文，或延迟注入出来的作用域）。</param>
    /// <remarks>
    /// <para>
    /// <b>整份当前值排在保留历史之后</b>，所以切换策略不会重写系统提示词里那段稳定的缓存前缀。
    /// </para>
    /// <para>
    /// <b>没有会话的空装配贡献空正文，而不是"不贡献"。</b> 诊断与测试会跑一次裸 <c>assemble()</c>，
    /// 那时没有会话可陈述；空正文是"提供者活着、但此刻没有话要说"的唯一表达方式。
    /// </para>
    /// </remarks>
    private void ContributeToPrompt(Context scope)
    {
        if (scope.Get<SystemPrompt>(SystemPrompt.ServiceName, strict: false) is not { } prompt)
        {
            return;
        }

        _ = prompt.Context(
            new PromptContext
            {
                Name = PolicyContextName,
                Order = prompt.GetContextOrder("APPROVAL_POLICY"),
                Text = (Func<AssembleContext, string>)(context => context.Agent is { } subject
                    ? (EffectivePolicy(subject.Session) == ApprovalPolicy.Never ? NeverSentence : AskSentence)
                    : string.Empty),
            },
            scope);
    }

    /// <summary>把注册表那次"要问人"的调用转成一次审批提问（<see cref="IToolApprovalSeam"/>）。</summary>
    /// <param name="agent">发起调用的代理（作用域键）。</param>
    /// <param name="toolName">要跑的工具名。</param>
    /// <param name="callId">这次调用的 id。</param>
    /// <param name="reason">提问理由。</param>
    /// <param name="signal">这次调用的取消信号。</param>
    /// <returns>审批结局。</returns>
    /// <remarks>
    /// <para>
    /// <b>为什么要有这一层适配。</b> 上游的注册表 <c>ctx.get('approval')</c> 直接拿到服务本体，
    /// 因为那边 <c>Agent</c> 是一个到处都认识的具体类型；本仓的 <c>IAgent</c> 住在
    /// <c>Dsh.AgentLoop</c>，而它不认识工具层——于是注册表只能拿一个 <c>object</c> 键
    /// （`C309`）。这一格就是把那个键还原成 <c>IAgent</c> 的地方。
    /// </para>
    /// <para>
    /// <b>键不是 <see cref="IAgent"/> 时按 <see cref="ApprovalOutcome.Unavailable"/> 失败关闭。</b>
    /// 这不是"沉默放行"，而是"没有可路由的对象"——与"没有应答者"是同一件事的两种来源。
    /// 上游构造不出这种输入（它的键就是 <c>Agent</c>），本仓构造得出，因为作用域键本来就是
    /// 任意对象。
    /// </para>
    /// </remarks>
    async Task<ApprovalOutcome> IToolApprovalSeam.RequestToolApprovalAsync(
        object agent,
        string toolName,
        ToolCallId? callId,
        string? reason,
        AbortSignal? signal)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(toolName);

        if (agent is not IAgent subject)
        {
            return ApprovalOutcome.Unavailable;
        }

        return await RequestAsync(new ApprovalRequest
        {
            Agent = subject,
            ToolName = toolName,
            CallId = callId,
            Reason = reason,
            Signal = signal,
        }).ConfigureAwait(false);
    }
}
