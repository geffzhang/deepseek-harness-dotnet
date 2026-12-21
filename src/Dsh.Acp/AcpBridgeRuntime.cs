namespace Dsh.Acp;

using System.Linq;
using System.Text.Json.Nodes;
using Dsh.AgentLoop;
using Dsh.Approval;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Sdk.Protocol;
using Dsh.Session;

// `Dsh.Session` 既是命名空间又是类名，模式匹配里用别名消歧（与 SdkEventBridge 同款）。
using SessionEntity = Dsh.Session.Session;

/// <summary>
/// ACP 桥的**生产装配层**：把 Cordis 上下文里的真实服务接到 <see cref="AcpBridgeHost"/>，
/// 让此前零生产消费者的投影与两个 drainer 走真实路径（上游 <c>index.ts::apply</c> 的装配位）。
/// </summary>
/// <remarks>
/// <para>
/// 七件真实接线：
/// ① <c>session/event</c> → <see cref="AcpSessionOwnership.Dispatch"/> 所有权门 →
///    <see cref="AcpOutputTail"/>（内部真实调用 <see cref="AcpUpdates"/> 与
///    <see cref="AcpAssistantContent.AssistantBlockToAcpAsync"/>，image 走真实 readImage）；
/// ② <c>deliveryDrainer</c> = <see cref="AcpOutputTail.DrainAsync"/>（等在途投递真实排空）；
/// ③ <c>descendantDrainer</c> = <see cref="AgentRegistry.DrainDescendantsAsync"/>（按 owned
///    session 取回真实 <see cref="IAgent"/> 再排空子代理森林）；
/// ④ §1059：<c>approval/request</c> → 代理所有权门 → 先排空在途投递，再经
///    <see cref="AcpClientRequestChannel"/> 真发 <c>session/request_permission</c>，
///    客户端应答映射回 <see cref="ApprovalOutcome"/>；
/// ⑤ §1060：<c>llm/adapters-updated</c> → 当前活跃会话逐个
///    <see cref="AcpBridgeHost.NotifyTopologyChanged"/>（上游 <c>record.topologyChanged()</c>），
///    重新发现完整 config options 后发一条 ordered <c>session/update</c>；
/// ⑥ §1061：本代理的 <c>agent/error</c> → 在途 prompt 的错误认领 → 结算时压过执行器 stopReason
///    （上游 <c>onAgentError</c> / <c>settleAfterQuiescence</c>）；
/// ⑦ §1062：本代理的 <c>agent/status</c> → 取消完成门 → 取消的 prompt 等到代理真 idle 才结算
///    <c>stopReason: cancelled</c>（上游 <c>onAgentStatus</c> / <c>cancellationDone</c>）；
/// ⑧ §1063：本代理的 <c>agent/inbox/claimed</c> → 回合归属 → 同回合的 <c>turn/end</c>
///    才结算这条 prompt（上游 <c>onInboxClaimed</c> / <c>inflight.turn</c>）；
/// ⑨ §1064：<c>session/event</c> 的 assistant 输出投影失败 → 当时 claimed turn 的回合号门 →
///    在途 prompt 的首个输出失败 → 结算时 <c>assistant output delivery failed:</c> 拒绝
///    （上游 <c>onSessionEvent</c> 的 <c>outputError ??=</c> / <c>edges.spec.ts:119</c>）。
/// ⑩ §1069：结算前 <c>subagents.waitForChildren</c> 的 children 布尔 → join 过后代就必须
///    重查 idle/seq，防止"刚等完就完成"的早退（上游 <c>children || !idleAt(idleSeq)</c>）。
/// </para>
/// <para>
/// <b>⚠️ 依赖倒置而非硬造：</b> 上游桥注释在 cordis 注入作用域内直接 <c>ctx.get</c>；本仓
/// <see cref="Dsh.Acp"/> 不引用 <see cref="Dsh.Sdk"/>（依赖方向），且会话/代理注册表是宿主
/// 装配时才知道的真对象。于是用三个显式委托接缝交给宿主提供真实现，判据用可记录的替身钉
/// "装配是否真接上"，不靠空引用或假成功。
/// </para>
/// <para>
/// <b>⚠️ 边界：</b> 这是装配层，不是进程入口；真正的 stdio 字节流由宿主的
/// <see cref="IJsonRpcInput"/>／<see cref="IJsonRpcOutput"/> 提供。本类负责把 Context 上的
/// 事件与注册表适配成桥所需的委托，并持有可卸载的订阅句柄。
/// </para>
/// </remarks>
public sealed class AcpBridgeRuntime : IDisposable, IAsyncDisposable
{
    private readonly IEffectHandle _eventSubscription;
    private readonly IEffectHandle _approvalSubscription;
    private readonly IEffectHandle _topologySubscription;
    private readonly IEffectHandle _errorSubscription;
    private readonly IEffectHandle _statusSubscription;
    private readonly IEffectHandle _claimSubscription;
    private readonly AcpPromptErrorRegistry _promptErrors;
    private readonly AcpCancelCompletionRegistry _cancelCompletions;
    private readonly AcpClaimedTurnRegistry _claimedTurns;
    private readonly AcpPendingSelectionRegistry _pendingSelections;
    private readonly AcpOutputFailureRegistry _outputFailures;
    private readonly AcpClientRequestChannel _clientRequests;
    private readonly AcpOutputTail _outputTail;
    private readonly Func<string, AcpModelControl>? _modelControlFactory;
    private readonly Func<SessionId, IAgent?> _agentOf;
    private readonly Func<IReadOnlyList<IAgent>, Task>? _drainDescendants;
    private readonly Func<IAgent, Task<bool>> _waitForChildren;
    private readonly Func<string, bool> _isCancelled;
    private readonly Func<string, Task> _cancellationDone;
    private readonly AcpBridgeHost _host;
    private bool _disposed;

    /// <summary>装配一座带真实事件与排空接缝的 ACP 桥。</summary>
    /// <param name="context">宿主 Cordis 上下文；<c>session/event</c> 由它发出。</param>
    /// <param name="input">宿主提供的 JSON-RPC 输入。</param>
    /// <param name="output">宿主提供的 JSON-RPC 输出。</param>
    /// <param name="sessionUpdateSink">真正的 wire 出口（前两个参数之外再给一份，桥与 runtime 共用）。</param>
    /// <param name="resolveOwner">按 sessionId 取回登记的真 <see cref="SessionEntity"/>；未登记返回 null。</param>
    /// <param name="agentOf">按 sessionId 取回活 <see cref="IAgent"/>；无代理返回 null。</param>
    /// <param name="drainDescendants">排空给定父代理的子代理森林；无此服务时可传 null。</param>
    /// <param name="imageStore">真实图片读回目录；缺席时 image 投递报 internal。</param>
    /// <param name="usageFacts">用量事实工厂；缺席时不报 usage_update。</param>
    /// <param name="promptExecutor">宿主提供的 prompt 执行器；缺席时 <c>session/prompt</c> fail loud。</param>
    /// <param name="imagePromptEnabled">acp-app 的 provider/model 配置经部署事实算出的图片输入能力位。</param>
    /// <param name="sessionListPageSize">acp-app 配置的 session/list 每页条数。</param>
    /// <param name="personaRenderer">acp-app 的 persona 模板渲染器；没有路由时不产出块。</param>
    /// <param name="modelControlFactory">按会话取路由控制器的宿主接缝；缺席时无人渲染 persona。</param>
    /// <param name="configOptionsFactory">session/new 的标准配置选项来源；缺席时回空数组。</param>
    /// <param name="loggedRequestHeader">session/resume 读已落盘请求头的宿主接缝；缺席时沿用旧的内存快照。</param>
    /// <param name="cancelAutonomousWork">无活跃 prompt 时取消会话自主工作的宿主接缝；缺席时无人取消。</param>
    /// <param name="agentIdle">取消瞬间代理是否已 idle（上游 cancelStartedIdle）；缺席时按 idle 立即完成。</param>
    /// <param name="deliveryServices">投影助手图片用的附件服务；缺席时从 <paramref name="imageStore"/> 造（不挂载则报 internal）。判据可注入门控读回以制造在途失败。</param>
    /// <param name="settleDrainer">结算前按 sessionId join 当前代理的子代理森林再排空在途输出尾的接缝；缺席时默认走 <see cref="SettleDrainAsync"/>。判据可注入以观察调用时机。</param>
    /// <param name="waitForChildren">结算前 waitForChildren 的 children 布尔接缝；返回 true 表示 join 过后代工作、必须重查 idle/seq。缺席时从 <paramref name="context"/> 以 strict:false 取 <see cref="ISubagentWaiter"/>，仍缺席则返回 false（对齐上游 <c>subagents?.waitForChildren</c>）。</param>
    /// <param name="isCancelled">上游 <c>isCancelled()</c>：取消是否已发出；默认读 <see cref="AcpCancelCompletionRegistry.IsAborted"/>。</param>
    /// <param name="cancellationDone">上游 <c>cancellationDone.promise</c>：取消完成信号，供等待竞速；默认读 <see cref="AcpCancelCompletionRegistry.CancellationTask"/>。</param>
    /// <param name="agentCreator">§1071 新建会话时把 <paramref name="agentOptions"/> 交给宿主 agent 工厂的接缝；缺席时跳过。</param>
    /// <param name="agentResumer">§1071 恢复会话时把 <paramref name="agentOptions"/> 交给宿主 agent 工厂的接缝；缺席时跳过。</param>
    /// <param name="agentOptions">profile 配置投影出的 provider/model；同时交给 create 与 resume 工厂。</param>
    /// <param name="closeFlusher">§1076：session/close 在释放代理句柄前对活会话的耐久屏障（上游 <c>ctx.sessions.flush(agent.session)</c>）；缺席时跳过。</param>
    /// <param name="isLiveElsewhere">§1079：该会话是否正被别处（含全局 <c>ctx.sessions</c>）持有；上游 list 过滤与 resume 入口门同查（<c>ctx.sessions.get(id) !== undefined</c>）；缺席时不判。</param>
    /// <param name="persistedHeaderStat">§1077：内存注册表缺席时向持久化后端点 stat 会话头的接缝（上游 <c>persistence.stat</c>）；缺席时只查内存注册表。</param>
    /// <param name="persistedHeaderList">§1078：<c>session/list</c> 向持久化后端列全量会话头的接缝（上游 <c>persistence.list</c>）；缺席时只列内存注册表。</param>
    /// <param name="admissionServices">§1093：prompt 图片持久化的附件与模型目录服务；缺席时图片入场按「无附件存储」拒绝。</param>
    public AcpBridgeRuntime(
        Context context,
        IJsonRpcInput input,
        IJsonRpcOutput output,
        Action<string, JsonObject> sessionUpdateSink,
        Func<SessionId, SessionEntity?> resolveOwner,
        Func<SessionId, IAgent?> agentOf,
        Func<IReadOnlyList<IAgent>, Task>? drainDescendants = null,
        AcpDirectoryImageStore? imageStore = null,
        Func<AcpUsageFacts?>? usageFacts = null,
        AcpPromptExecutor? promptExecutor = null,
        bool imagePromptEnabled = false,
        int sessionListPageSize = AcpSessionList.DefaultPageSize,
        Func<ModelSelection, string?>? personaRenderer = null,
        Func<string, AcpModelControl>? modelControlFactory = null,
        Func<string, Task<IReadOnlyList<AcpConfigOption>>>? configOptionsFactory = null,
        Func<string, EpochHeader?>? loggedRequestHeader = null,
        Action<string>? cancelAutonomousWork = null,
        Func<string, bool>? agentIdle = null,
        AcpDeliveryServices? deliveryServices = null,
        Func<string, Task>? settleDrainer = null,
        Func<IAgent, Task<bool>>? waitForChildren = null,
        Func<string, bool>? isCancelled = null,
        Func<string, Task>? cancellationDone = null,
        AcpAgentCreator? agentCreator = null,
        AcpAgentResumer? agentResumer = null,
        Dsh.AgentLoop.AgentOptions? agentOptions = null,
        Func<string, Task>? closeFlusher = null,
        Func<string, bool>? isLiveElsewhere = null,
        Func<string, CancellationToken, Task<AcpPersistedHeader?>>? persistedHeaderStat = null,
        Func<CancellationToken, Task<IReadOnlyList<AcpPersistedHeader>>>? persistedHeaderList = null,
        AcpAdmissionServices? admissionServices = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(sessionUpdateSink);
        ArgumentNullException.ThrowIfNull(resolveOwner);
        ArgumentNullException.ThrowIfNull(agentOf);

        // §1059：桥向客户端发 request 的关联通道与 session/update 共用同一个输出字节流；
        // 两种帧的区别只在 method 与有没有 id，不另开 writer。
        _agentOf = agentOf;
        // §1104：薄入口 claim 时把准入快照钉到代理真回合要用同一份控制器工厂。
        _modelControlFactory = modelControlFactory;
        _drainDescendants = drainDescendants;
        // §1069：上游 subagents?.waitForChildren 是可选服务——CLI ACP 栈只装 sessions/agents，
        // 没挂 subagents，缺席时退化成"没有 join 过孩子"，与 ?. 的 undefined 语义一致。
        // 桌面栈注册了 SubagentWaiter.Plugin，这里拿到真实现；判据也可从 options 覆盖。
        var subagents = context.Get<ISubagentWaiter>(SubagentWaiter.ServiceName, strict: false);
        _waitForChildren = waitForChildren
            ?? (subagents is not null ? subagents.WaitForChildrenAsync : static _ => Task.FromResult(false));
        _clientRequests = new AcpClientRequestChannel(output);
        _promptErrors = new AcpPromptErrorRegistry();
        _cancelCompletions = new AcpCancelCompletionRegistry();
        // §1070：上游 quiescence 的 cancellationDone 竞速直接读同一张完成门——它和 handler 的
        // §1062 尾部等待共享 Begin/Cancel/ObserveAgentStatus 的真相，判据可注入替身造竞速时序。
        _isCancelled = isCancelled ?? _cancelCompletions.IsAborted;
        _cancellationDone = cancellationDone ?? _cancelCompletions.CancellationTask;
        _claimedTurns = new AcpClaimedTurnRegistry();
        // §1104：准入快照与 claim 重钉共用同一份待钉表（薄入口与会话模块路径都读它）。
        _pendingSelections = new AcpPendingSelectionRegistry();
        _outputFailures = new AcpOutputFailureRegistry();
        // 上游 onSessionEvent 的 assistant 输出失败按"当时 inflight.turn"归当前 prompt；
        // claimed turn 由 ⑧ 那条订阅写入，失败回调在这里取当前值做回合号门。
        _outputTail = new AcpOutputTail(
            sessionUpdateSink,
            deliveryServices ?? (imageStore is null ? null : new AcpDeliveryServices(true, imageStore.ReadImage)),
            usageFacts,
            (sessionId, eventTurn, failure) =>
                _outputFailures.Observe(sessionId, eventTurn, _claimedTurns.Turn(sessionId), failure));

        // ② 在途投递排空接 outputTail；③ 后代排空接真实 AgentRegistry 适配器。
        // ⚠️ 桥自己的 sessionUpdateSink 是内部建的（写 output 的 prompt 响应帧）；
        //    outputTail 的出口是宿主给的 session/event 投影帧——两条不同来源，不传参给桥。
        _host = new AcpBridgeHost(
            input, output,
            imagePromptEnabled: imagePromptEnabled,
            configOptionsFactory: configOptionsFactory,
            promptExecutor: promptExecutor,
            deliveryDrainer: _outputTail.DrainAsync,
            admissionServices: admissionServices,
            descendantDrainer: drainDescendants is null
                ? null
                : owned => DrainOwnedAgents(owned, agentOf, drainDescendants),
            sessionListPageSize: sessionListPageSize,
            personaRenderer: personaRenderer,
            modelControlFactory: modelControlFactory,
            loggedRequestHeader: loggedRequestHeader,
            idleCancellation: cancelAutonomousWork,
            clientRequests: _clientRequests,
            promptErrors: _promptErrors,
            cancelCompletions: _cancelCompletions,
            agentIdle: agentIdle,
            claimedTurns: _claimedTurns,
            outputFailures: _outputFailures,
            // 生产路径结算前先 join 当前 session 的子代理森林，再排空输出尾（上游
            // settleAfterQuiescence 的 waitForChildren → outputTail 顺序）；子代理在途产生的
            // assistant 事件因此能在本轮 Take 之前被 Observe 并归到本 prompt。与整桥卸载的
            // deliveryDrainer 共用同一条输出尾。判据可注入自定义 drainer 观察调用时机。
            settleDrainer: settleDrainer ?? SettleDrainAsync,
            agentCreator: agentCreator,
            agentResumer: agentResumer,
            agentOptions: agentOptions,
            closeFlusher: closeFlusher,
            isLiveElsewhere: isLiveElsewhere,
            persistedHeaderStat: persistedHeaderStat,
            persistedHeaderList: persistedHeaderList,
            outputTail: _outputTail,
            // §1101：close 活动排空的 whenIdle 从 owned 会话的活代理取；
            // 未登记/无代理时按已完成处理（薄入口没有可等待的代理）。
            agentWhenIdle: id => _agentOf(new SessionId(id))?.WhenIdleAsync() ?? Task.CompletedTask,
            agentOf: id => _agentOf(new SessionId(id)),
            pendingSelections: _pendingSelections);

        // ① c.on('session/event') → 所有权门 → 输出尾（上游 index.ts:135-138）。
        _eventSubscription = context.On(
            SessionStore.EventEvent,
            args => OnSessionEvent(args, resolveOwner));

        // ④ approval/request → ownedRecord + callId 门 → 真 wire（上游 index.ts:159-177）。
        // 全局监听：ApprovalService 用 ScopedCarrier 只把"这个代理的提问"送给有权应答者；
        // 本桥仍要自己按 agentOf 做引用相等，挡掉同 id 冒充者。
        _approvalSubscription = context.On(
            ApprovalService.RequestEvent,
            args => OnApprovalRequest(args, agentOf));

        // ⑤ llm/adapters-updated → 当前活跃会话逐个 topologyChanged（上游 index.ts:152-154）。
        // ⚠️ 这里只 fan-out 到 sessions 表里的活跃记录：已 close 的会话虽留在持久化表，
        //    但上游的 sessions Map 已经删掉它，不能再发 config_option_update。
        _topologySubscription = context.On(
            LlmRuntime.AdaptersUpdatedEvent,
            _ => OnAdaptersUpdated());

        // ⑥ agent/error → 只认领桥拥有的代理、且消息已经入队的在途 prompt（上游 index.ts:144-146）。
        _errorSubscription = context.On(
            AgentEventNames.Error,
            args => OnAgentError(args, agentOf));

        // ⑦ agent/status → 只认领桥拥有的代理，推进取消完成门（上游 index.ts:148-150）。
        _statusSubscription = context.On(
            AgentEventNames.Status,
            args => OnAgentStatus(args, agentOf));

        // ⑧ agent/inbox/claimed → 桥拥有的代理 → 在途 prompt 的回合归属（上游 index.ts:140-142）。
        _claimSubscription = context.On(
            AgentInboxEvents.Claimed,
            args => OnInboxClaimed(args, agentOf));
    }

    /// <summary>这座 runtime 装配的桥（宿主用它驱动 handler 与卸载）。</summary>
    public AcpBridgeHost Host => _host;

    /// <summary>输出尾（判据可直接观察排在途投递、验证串行与失败归因）。</summary>
    public AcpOutputTail OutputTail => _outputTail;

    /// <summary>
    /// 在途 prompt 错误表（宿主与判据可观察认领结果；卸载后应不再被事件写入）。
    /// </summary>
    public AcpPromptErrorRegistry PromptErrors => _promptErrors;

    /// <summary>
    /// 取消完成归属表（宿主与判据可观察取消是否被代理回 idle 结算）。
    /// </summary>
    public AcpCancelCompletionRegistry CancelCompletions => _cancelCompletions;

    /// <summary>
    /// 回合归属表（宿主与判据可观察 claim 是否落到在途 prompt、以及同回合的终局）。
    /// </summary>
    public AcpClaimedTurnRegistry ClaimedTurns => _claimedTurns;

    /// <summary>
    /// §1104：待钉住选择表（宿主与判据可观察准入快照是否被 claim 取走）。
    /// </summary>
    public AcpPendingSelectionRegistry PendingSelections => _pendingSelections;

    /// <summary>
    /// 输出失败归属表（宿主与判据可观察 assistant 投影失败是否归到同回合的在途 prompt）。
    /// </summary>
    public AcpOutputFailureRegistry OutputFailures => _outputFailures;

    private object? OnSessionEvent(
        object?[] args,
        Func<SessionId, SessionEntity?> resolveOwner)
    {
        if (args.Length < 2
            || args[0] is not SessionEntity session
            || args[1] is not SessionEvent @event)
        {
            return null;
        }

        // 上游 gate：sessions.get(id)?.ownsSession(session) === true 才投影；同 id 不同引用挡掉。
        // §1080：已登记会话模块时按 record.ownsSession(session) 判；薄入口未登记时退回旧参考门。
        // §1081：绑过生命周期接缝的会话模块直接走 onSessionEvent；薄入口仍走旧投影分派。
        if (_host.OwnedSession(session.Id.ToString()) is { } owned)
        {
            if (!owned.OwnsSession(session)) return null;
            if (owned.IsLifecycleBound)
            {
                owned.OnSessionEvent(session, @event);
            }
            else
            {
                DispatchProjected(session, @event);
            }
            return null;
        }

        if (!AcpSessionOwnership.Dispatch(session, resolveOwner, _ => DispatchProjected(session, @event)))
        {
            return null;
        }

        return null;
    }

    private void DispatchProjected(SessionEntity session, SessionEvent @event)
    {
        var sessionId = session.Id.ToString();
        switch (@event)
        {
            case AssistantMessageEvent assistant:
                _ = _outputTail.DeliverAsync(sessionId, assistant);
                break;
            case ToolCallEvent toolCall:
                _ = _outputTail.DeliverToolCallAsync(sessionId, toolCall);
                break;
            case ToolResultEvent toolResult:
                _ = _outputTail.DeliverToolResultAsync(sessionId, toolResult);
                break;
            case TurnEndEvent turnEnd:
                // 上游 onSessionEvent 的 inflight.turn 门：同回合的 end 才归这条 prompt，
                // 并清掉即时 agent 错误（§1104）。
                _promptErrors.ObserveTurnEnd(sessionId, turnEnd.Turn, _claimedTurns.Turn(sessionId));
                _claimedTurns.ObserveTurnEnd(sessionId, turnEnd.Turn, turnEnd.Reason);
                _modelControlFactory?.Invoke(sessionId)?.ReleaseTurn(unchecked((int)turnEnd.Turn));
                break;
            default:
                // 其余事件本仓无对应 wire 投影，保持静默（与 §432 边界一致）。
                break;
        }
    }

    /// <summary>
    /// 审批瀑布上的 ACP 应答者：只有桥拥有的这个代理、且带工具调用身份时才提问；
    /// 其余情况交回 <c>next</c>（上游的 <c>return next()</c>）。
    /// </summary>
    private object? OnApprovalRequest(object?[] args, Func<SessionId, IAgent?> agentOf)
    {
        if (args.Length < 2
            || args[0] is not ApprovalRequest request
            || args[^1] is not Func<object?> next)
        {
            return null;
        }

        // 上游 ownedRecord(agent) 与 callId 门短路在 ask 之前：不提问、也不放行。
        if (request.CallId is null
            || !AcpOwnershipGate.Owns(agentOf(request.Agent.Id), request.Agent))
        {
            return next();
        }

        return AskPermissionAsync(request);
    }

    private object? OnAdaptersUpdated()
    {
        if (_disposed) return null;

        foreach (var sessionId in _host.Sessions.ActiveSessionIds())
        {
            // 上游 record.topologyChanged() 是 fire-and-forget：发现过程带超时、失败自吞，
            // 不能让 provider 目录的毛病拖住 emit 方（LlmRuntime 的 EmitContained）。
            _host.NotifyTopologyChanged(sessionId);
        }

        return null;
    }

    /// <summary>
    /// 把本代理的失败认领到那条已入队的在途 prompt（上游 <c>onAgentError</c>）。
    /// </summary>
    /// <remarks>
    /// <b>两道门短路在认领之前：</b> 先看代理是不是桥登记的那一个（同 id 冒充者挡掉），
    /// 再看错误链文本。入队门由 <see cref="AcpPromptErrorRegistry.Observe"/> 内部的
    /// <c>messageQueued</c> 把守——准入期或别的会话的错误不会串到当前 prompt 上。
    /// </remarks>
    private object? OnAgentError(object?[] args, Func<SessionId, IAgent?> agentOf)
    {
        if (_disposed
            || args.Length < 1
            || args[0] is not AgentErrorPayload payload)
        {
            return null;
        }

        // §1081：已登记并绑接缝的会话模块走上游 onAgentError；薄入口或未登记时仍走桥级归属表。
        // 上游 ownedRecord(agent)?.onAgentError(error)：不是本会话拥有的那个代理不认领。
        if (_host.OwnedSession(payload.Agent.Id.ToString()) is { IsLifecycleBound: true } owned)
        {
            if (!owned.Owns(payload.Agent)) return null;
            owned.OnAgentError(payload.Error);
            return null;
        }

        // 上游 ownedRecord(agent)?.onAgentError(error)：不是桥拥有的代理不认领。
        if (!AcpOwnershipGate.Owns(agentOf(payload.Agent.Id), payload.Agent))
        {
            return null;
        }

        _promptErrors.Observe(
            payload.Agent.Id.ToString(),
            AcpPromptErrorRegistry.Describe(payload.Error));
        return null;
    }

    /// <summary>
    /// 把本代理的状态迁移认领到那条在途取消（上游 <c>onAgentStatus</c> → <c>cancellationDone</c>）。
    /// </summary>
    /// <remarks>
    /// <b>所有权门在前：</b> 只有桥登记的那一个代理回 idle 才能推进完成；同 id 冒充者的
    /// 状态迁移不认领。<see cref="AcpCancelCompletionRegistry.ObserveAgentStatus"/> 内部再用
    /// <see cref="AcpCancelCompletionGate.ShouldComplete"/>（已入队 + 已 abort + idle 或 idle-start）
    /// 钉住"这次状态真的该结算取消"。
    /// </remarks>
    private object? OnAgentStatus(object?[] args, Func<SessionId, IAgent?> agentOf)
    {
        if (_disposed
            || args.Length < 1
            || args[0] is not AgentStatusPayload payload)
        {
            return null;
        }

        // §1081：已登记并绑接缝的会话模块走上游 onAgentStatus（取消完成门）。
        if (_host.OwnedSession(payload.Agent.Id.ToString()) is { IsLifecycleBound: true } owned)
        {
            if (!owned.Owns(payload.Agent)) return null;
            owned.OnAgentStatus(payload.Status);
            return null;
        }

        if (!AcpOwnershipGate.Owns(agentOf(payload.Agent.Id), payload.Agent))
        {
            return null;
        }

        _cancelCompletions.ObserveAgentStatus(
            payload.Agent.Id.ToString(),
            payload.Status == AgentStatus.Idle);
        return null;
    }

    /// <summary>
    /// 把本代理的 inbox claim 绑到在途 prompt（上游 <c>onInboxClaimed</c> 的 turn 关联）。
    /// </summary>
    /// <remarks>所有权门在前：只有桥登记的那一个代理的 claim 才能改这条 prompt 的回合。</remarks>
    private object? OnInboxClaimed(object?[] args, Func<SessionId, IAgent?> agentOf)
    {
        if (_disposed
            || args.Length < 1
            || args[0] is not AgentInboxClaimedPayload payload)
        {
            return null;
        }

        // §1081：已登记并绑接缝的会话模块走上游 onInboxClaimed（回合归属）。
        if (_host.OwnedSession(payload.Agent.Id.ToString()) is { IsLifecycleBound: true } owned)
        {
            if (!owned.Owns(payload.Agent)) return null;
            owned.OnInboxClaimed(payload.Turn);
            return null;
        }

        if (!AcpOwnershipGate.Owns(agentOf(payload.Agent.Id), payload.Agent))
        {
            return null;
        }

        var sessionId = payload.Agent.Id.ToString();
        _claimedTurns.Claim(sessionId, payload.Turn);
        // §1104：薄入口 claim 同样把准入快照取走并钉到代理真回合（上游 onInboxClaimed）。
        if (_pendingSelections.Take(sessionId) is { } selection)
        {
            _modelControlFactory?.Invoke(sessionId)?.PinTurn(unchecked((int)payload.Turn), selection);
        }
        return null;
    }

    private async Task<ApprovalOutcome> AskPermissionAsync(ApprovalRequest request)
    {
        return await AcpPermissionPolicy.RequestAsync(
            request.Agent.Id,
            request.CallId,
            async wireRequest =>
            {
                // 上游先 record.drainUpdates() 再发请求：工具调用与更新帧不能顺序倒置。
                // §1080：已登记会话模块时取它的 drainUpdates；薄入口退回桥输出尾（同一对象）。
                var owned = _host.OwnedSession(request.Agent.Id.ToString());
                if (owned is not null)
                {
                    await owned.DrainUpdatesAsync().ConfigureAwait(false);
                }
                else
                {
                    await _outputTail.DrainAsync().ConfigureAwait(false);
                }
                var answer = await _clientRequests.RequestAsync(
                    AcpPermissionWire.RequestMethod,
                    AcpPermissionWire.ToRequestParameters(wireRequest)).ConfigureAwait(false);
                return AcpPermissionWire.ParseAnswer(answer);
            }).ConfigureAwait(false);
    }

    /// <summary>结算前按上游 settleAfterQuiescence 的 idle+seq + cancellationDone 形状排空：每一处
    /// 等待都与 <c>cancellationDone</c> 竞速，取消一发出就跳出循环、末尾再等取消真正完成；没取消
    /// 时等代理进 idle、取 seq 快照、join 子代理森林并读 children 布尔、复检 status/seq；只有
    /// "没 join 过孩子且状态稳定"才排输出尾，再复检一次。子代理在 join 期间产生的 assistant
    /// 事件因此能在本轮 Take 之前被 Observe；没有代理可 join 时只排空输出尾。</summary>
    /// <remarks>上游的三个 <c>Promise.race([..., cancelled])</c> 与三个
    /// <c>if (isCancelled()) break</c> 已逐格接进循环；<c>joined</c> 为真等价于 <c>continue</c>。
    /// 真代理在 WhenIdleAsync 里等；双测夹具直接完成时循环末尾让出一次避免饿死测试线程。</remarks>
    private async Task SettleDrainAsync(string sessionId)
    {
        var agent = _agentOf(new SessionId(sessionId));
        var cancelled = _cancellationDone(sessionId);
        if (agent is null || _drainDescendants is null)
        {
            await Task.WhenAny(_outputTail.DrainAsync(), cancelled).ConfigureAwait(false);
            return;
        }

        while (true)
        {
            // 上游 race ①：whenIdle vs cancelled；取消一发出立刻跳出，不等代理 idle。
            await Task.WhenAny(agent.WhenIdleAsync(), cancelled).ConfigureAwait(false);
            if (_isCancelled(sessionId)) break;
            var idleSeq = agent.Session.Seq;

            // 上游 race ②：waitForChildren vs cancelled。本仓把 join 拆成 descendants + children
            // 两格；两格各与 cancelled 竞速，任一格上取消发出都立刻 break。
            await Task.WhenAny(_drainDescendants([agent]), cancelled).ConfigureAwait(false);
            if (_isCancelled(sessionId)) break;

            var joined = false;
            var childrenTask = _waitForChildren(agent);
            await Task.WhenAny(childrenTask, cancelled).ConfigureAwait(false);
            if (!_isCancelled(sessionId))
            {
                joined = await childrenTask.ConfigureAwait(false);
            }
            if (_isCancelled(sessionId)) break;

            if (!joined && agent.Status == AgentStatus.Idle && agent.Session.Seq.Equals(idleSeq))
            {
                await _outputTail.DrainAsync().ConfigureAwait(false);
                // 上游第三处：drain 后 `isCancelled() || idleAt(idleSeq)` 才 break。
                if (_isCancelled(sessionId)
                    || (agent.Status == AgentStatus.Idle && agent.Session.Seq.Equals(idleSeq)))
                {
                    break;
                }
            }

            await Task.Yield();
        }

        // 上游尾部：取消结算前必须等 cancellationDone 真完成（代理回 idle 或 idle-start），
        // 不能因为竞速赢在 isCancelled 就提前 Take。
        if (_isCancelled(sessionId)) await cancelled.ConfigureAwait(false);
    }

    private static async Task DrainOwnedAgents(
        IReadOnlyList<string> owned,
        Func<SessionId, IAgent?> agentOf,
        Func<IReadOnlyList<IAgent>, Task> drainDescendants)
    {
        var parents = new List<IAgent>(owned.Count);
        foreach (var id in owned)
        {
            var agent = agentOf(new SessionId(id));
            if (agent is not null)
            {
                parents.Add(agent);
            }
        }

        if (parents.Count > 0)
        {
            await drainDescendants(parents).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed) return;
        _claimSubscription.Dispose();
        _statusSubscription.Dispose();
        _errorSubscription.Dispose();
        _topologySubscription.Dispose();
        _approvalSubscription.Dispose();
        _eventSubscription.Dispose();
        _clientRequests.CancelAll();
        _host.Dispose();
        _disposed = true;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _claimSubscription.Dispose();
        _statusSubscription.Dispose();
        _errorSubscription.Dispose();
        _topologySubscription.Dispose();
        _approvalSubscription.Dispose();
        _eventSubscription.Dispose();
        _clientRequests.CancelAll();
        await _host.DisposeAsync().ConfigureAwait(false);
        _disposed = true;
    }
}
