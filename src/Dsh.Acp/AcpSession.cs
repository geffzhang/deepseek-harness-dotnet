namespace Dsh.Acp;

using System.Text.Json.Nodes;
using Dsh.AgentLoop;
using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Session;

/// <summary>
/// 宿主提供的 MCP 客户端挂载端点（上游 <c>agentCtx.plugin(McpClient, config)</c> 的等价物）。
/// </summary>
/// <param name="agentCtx">正在组合的 agent 作用域；客户端与工具归它所有。</param>
/// <param name="config">已校验的 stdio／HTTP 客户端配置。</param>
/// <returns>挂载完成。</returns>
/// <remarks>
/// 本仓尚未移植 <c>dsh-mcp-client</c>（无真实传输实现），端点因此是宿主接缝：
/// 缺席时组合期只做声明校验（对齐 <see cref="AcpMcp"/>「只做声明面，不打开任何传输」）。
/// 角逐该落 <c>AcpSession</c> 的 <see cref="AcpSession.ComposeSetup"/> 在发布前调用一次。
/// </remarks>
public delegate ValueTask AcpMcpPlugin(Context agentCtx, AcpMcpClientConfig config);

/// <summary>
/// 上游 <c>packages/acp/acp/src/session.ts::AcpSession</c> 的会话模块本体：
/// 持有一次组合产出的代理句柄（<c>AgentHandle</c>），在发布前完成
/// 「模型选择 install ＋ 声明的 MCP 服务挂载」的组合期装配，并承载
/// 该会话的配置与拓扑方法面（<c>configOptions</c>／<c>setConfig</c>／
/// <c>topologyChanged</c>／<c>ownsSession</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b><see cref="Owns"/> 与 <see cref="DisposeAsync"/> 是上游 <c>owns(agent)</c> 与
/// <c>disposeAgent()</c> 的那两格。</b> 上游 <c>AcpSession</c> 在构造里接下 <c>AgentHandle</c>
/// 并持有到 <c>close()</c>；本仓此前 <c>agents.CreateAsync</c> 的返回值被丢弃，
/// 句柄从未被任何消费者持有——这一版把它交给会话模块，<c>session/close</c> 时释放。
/// </para>
/// <para>
/// <b>§1080：配置与拓扑方法面。</b> 桥把该会话的 <see cref="AcpModelControl"/> 与
/// 输出尾（<see cref="AcpOutputTail"/>）在会话登记时交进本模块（<see cref="BindModelControl"/>）；
/// 此后 <c>session/new</c>／<c>session/resume</c> 的选项发现、<c>session/set_config_option</c>
/// 的变更、适配器拓扑变化后的 <c>config_option_update</c> 都走本模块的
/// <see cref="ConfigOptionsAsync"/>／<see cref="SetConfigAsync"/>／<see cref="TopologyChanged"/>：
/// 先过 <c>assertActive</c> 的 closing 门（<see cref="MarkClosing"/> 由 <c>session/close</c> 起点置位），
/// 拓扑通知按输出尾顺序排队，不阻塞调用方。<see cref="OwnsSession"/> 是上游
/// <c>ownsSession(session)</c> 的引用相等门，供 <c>session/event</c> 门优先按会话模块判定。
/// </para>
/// <para>
/// <b>⚠️ §1081 边界（时效标注）：</b> 上面「仍不是类本体全量等价」里点名的
/// <c>prompt</c>／<c>cancel</c>／<c>close</c> 编排与 <c>onSessionEvent</c>／<c>onInboxClaimed</c>／
/// <c>onAgentError</c>／<c>onAgentStatus</c> 已由 <see cref="PromptAsync"/>／<see cref="Cancel"/>／
/// <see cref="CloseAsync"/>／四个 <c>On*</c> 方法接走（都经 <see cref="BindLifecycle"/> 绑定的
/// 宿主接缝，见 <see cref="AcpSessionLifecycle"/>）。仍留在桥侧的分担是：
/// <c>settleAfterQuiescence</c> 的 idle/seq＋<c>cancellationDone</c> 竞速循环（运行时
/// <c>SettleDrainAsync</c> 经接缝 <see cref="AcpSessionLifecycle.SettleDrainer"/> 供两条路共用）、
/// assistant 投影失败归属的回合号门（输出尾回调＋<c>AcpOutputFailureRegistry</c>）、
/// 以及桥级的单飞/关闭协调表。未绑定生命周期接缝的会话（直连工厂判据）调用这些方法按
/// <c>session lifecycle is not bound</c> fail loud；薄入口（无 agent 工厂）仍由桥走同一份
/// <see cref="RunPromptAsync"/> 与旧接缝。
/// </para>
/// </remarks>
public sealed class AcpSession
{
    private readonly Func<Task> _disposeAgent;
    private readonly object _closeGate = new();
    private AcpModelControl? _modelControl;
    private AcpOutputTail? _outputTail;
    private AcpSessionLifecycle? _lifecycle;
    private Lazy<Task>? _closingTask;
    private volatile bool _closing;

    private AcpSession(string sessionId, AgentHandle handle)
    {
        SessionId = sessionId;
        Agent = handle.Agent;
        _disposeAgent = handle.Dispose;
    }

    /// <summary>本会话的身份（由 <c>session/new</c> 创建，或 <c>session/resume</c> 装载）。</summary>
    public string SessionId { get; }

    /// <summary>本会话拥有且已发布的代理。</summary>
    public IAgent Agent { get; }

    /// <summary>
    /// §1080：本会话的模型配置控制器（上游 <c>AcpSession.modelControl</c>）。
    /// 未由桥绑定控制器（薄入口／直连工厂的判据）时为 <see langword="null"/>。
    /// </summary>
    public AcpModelControl? ModelControl => _modelControl;

    /// <summary>上游 <c>owns(agent)</c>：只认恰好这一个代理实例。</summary>
    /// <param name="agent">被观察到的代理引用。</param>
    /// <returns>是否就是本会话拥有的那个实例。</returns>
    public bool Owns(IAgent agent) => ReferenceEquals(Agent, agent);

    /// <summary>
    /// 上游 <c>ownsSession(session)</c>：只认本会话代理所支撑的那一个会话引用
    /// （引用相等，不是同 id）。
    /// </summary>
    /// <param name="session">事件归属的会话。</param>
    /// <returns>是否就是本会话代理的会话。</returns>
    public bool OwnsSession(Session session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return ReferenceEquals(Agent.Session, session);
    }

    /// <summary>
    /// §1080：把桥为该会话建好的模型控制器（及输出尾）归到会话模块；只能绑定一次。
    /// </summary>
    /// <param name="control">桥的模型控制器（与组合期 install 的 <c>SelectionRef</c> 同一份）。</param>
    /// <param name="outputTail">桥的串行输出尾；拓扑变更通知排在它后面（缺席时只做选项发现）。</param>
    /// <remarks>
    /// 上游在 <c>AcpSession.create/resume</c> 内部构造控制器；本仓控制器由宿主工厂造好、
    /// 经桥传给工厂调用点（§1075 的选择 ref），会话登记时再归到会话模块这一格。
    /// 等价后果：同一会话的配置投影、变更与拓扑通知都经本会话的同一控制器。
    /// </remarks>
    public void BindModelControl(AcpModelControl control, AcpOutputTail? outputTail = null)
    {
        ArgumentNullException.ThrowIfNull(control);
        if (Interlocked.CompareExchange(ref _modelControl, control, null) is not null)
        {
            throw new InvalidOperationException("session model control is already bound");
        }

        _outputTail = outputTail;
    }

    /// <summary>
    /// §1081：桥登记本会话时把宿主生命周期接缝交进会话模块（上游构造期的 <c>ctx</c>／
    /// <c>notify</c> 与自持输出尾的等价物）；只能绑定一次。
    /// </summary>
    /// <param name="lifecycle">桥装配的生命周期接缝。</param>
    public void BindLifecycle(AcpSessionLifecycle lifecycle)
    {
        ArgumentNullException.ThrowIfNull(lifecycle);
        if (Interlocked.CompareExchange(ref _lifecycle, lifecycle, null) is not null)
        {
            throw new InvalidOperationException("session lifecycle is already bound");
        }
    }

    /// <summary>§1081：宿主生命周期接缝是否已经绑定（桥据此把该会话的路由切到会话方法）。</summary>
    public bool IsLifecycleBound => _lifecycle is not null;

    /// <summary>
    /// 上游 <c>prompt(params, imageEnabled, requestSignal)</c>：先过 closing 与同会话在途门，
    /// 再走准入、回合钉住、执行、quiescence 排空与结算；返回结算出的标准 <c>stopReason</c>。
    /// </summary>
    /// <param name="parameters"><c>session/prompt</c> 请求参数（含 <c>prompt</c> 内容块数组）。</param>
    /// <param name="cancellationToken">JSON-RPC 请求取消令牌。</param>
    /// <returns>标准 <c>stopReason</c> 字面量。</returns>
    /// <exception cref="AcpRequestException">
    /// 会话已进入关闭、已有在途 prompt、准入失败或结算被拒绝。
    /// </exception>
    public async Task<string> PromptAsync(JsonObject parameters, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        AssertActive();
        var lifecycle = RequireLifecycle();
        return await RunPromptAsync(this, lifecycle, SessionId, parameters, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// §1081：一条 prompt 的完整桥编排（上游 <c>AcpSession.prompt</c>）——同会话单飞槽、
    /// 准入错误映射、回合选择钉住、准入后置位、未结算前先排空、结算优先级、取消完成门与
    /// 消息/用量帧输出。已登记会话经 <see cref="PromptAsync"/> 进入（<paramref name="session"/>
    /// 为会话模块本体、用其绑定的控制器）；薄入口（无会话模块）传 <see langword="null"/>，
    /// 控制器走接缝工厂，两条路共用同一份编排。
    /// </summary>
    internal static async Task<string> RunPromptAsync(
        AcpSession? session,
        AcpSessionLifecycle lifecycle,
        string sessionId,
        JsonObject parameters,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(lifecycle);
        ArgumentNullException.ThrowIfNull(sessionId);
        ArgumentNullException.ThrowIfNull(parameters);

        // §1061–§1064：在途 prompt 从这一刻起认领同会话的 agent/error、取消完成与
        // claim→turn 归属、assistant 输出投递失败；准入失败的路径没有认领者。
        lifecycle.PromptErrors.Begin(sessionId);
        lifecycle.CancelCompletions.Begin(sessionId);
        lifecycle.ClaimedTurns.Begin(sessionId);
        lifecycle.OutputFailures.Begin(sessionId);
        var promptDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var promptToken = lifecycle.Cancellations.StartSingleFlight(
            sessionId, cancellationToken, promptDone.Task);
        // §1062：取消登记挂在令牌本身上——session/cancel、session/close 与整桥卸载
        // 三条入口都靠这个令牌收口，不会有一条绕过完成门；agentIdle 取取消瞬间快照。
        using var cancelRegistration = promptToken.Register(() =>
            lifecycle.CancelCompletions.Cancel(sessionId, lifecycle.AgentIdle?.Invoke(sessionId) ?? true));

        // §1103：上游 prompt 在准入前与准入后入队前各查一次 `ctx.agents.get(agent.id) === agent`。
        // 本仓以会话 id 取代理的接缝 + 既有引用相等门等价这两次查询；薄入口没有会话模块可比对，跳过。
        void AssertAgentOwned()
        {
            if (session is null || lifecycle.AgentOf is not { } agentOf)
            {
                return;
            }

            if (!AcpOwnershipGate.Owns(agentOf(sessionId), session.Agent))
            {
                throw AcpProtocolError.Internal(
                    "prompt was not queued: the agent was disposed outside the bridge");
            }
        }

        // §1108：错误信号先到时被放弃的 executor 仍要观察迟到异常，避免 UnobservedTaskException；
        // 它的返回值与异常都不许改写已经由 agentError 触发的结算。
        static void ObserveAbandonedExecutor(Task executorTask)
        {
            if (executorTask.IsCompleted)
            {
                _ = executorTask.Exception;
                return;
            }

            _ = executorTask.ContinueWith(
                static task => _ = task.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        AcpModelControl? control = null;
        int? pinnedTurn = null;
        long? claimedTurnForRelease = null;
        try
        {
            AcpPromptRequestGate.AdmitPrompt(parameters);

            // §1106：上游 prompt 在挂上 abort 监听后立刻复查 `requestSignal?.aborted === true`，
            // 准入完成又走 `if (inflight.admissionController.signal.aborted) { settle; return cancelled }`。
            // 请求令牌在准入前已取消时不再准入内容、不调执行器（上游 adapter 零请求），
            // 单飞槽与回合钉住仍由本方法 finally 释放。
            if (cancellationToken.IsCancellationRequested || promptToken.IsCancellationRequested)
            {
                lifecycle.PendingSelections.Clear(sessionId);
                return AcpCodec.Wire(AcpStopReason.Cancelled);
            }

            AssertAgentOwned();
            var executor = lifecycle.PromptExecutor;
            if (executor is null)
            {
                throw AcpProtocolError.Internal("session/prompt execution is not implemented");
            }

            control = session?.ModelControl ?? lifecycle.ModelControlFactory?.Invoke(sessionId);
            var turnSelection = control?.Selection.Current;
            if (control is not null && turnSelection is not null)
            {
                // §1104：上游 prompt 准入期只 snapshot 并放进 pendingSelections，真正 pinTurn
                // 在 claim 时用代理分配的回合号（见 OnInboxClaimed）。本仓形状差：薄入口没有
                // claim 事件，故先用本地回合钉住保住 mid-turn config 隔离；claim 到达时取走
                // 这份快照改用代理真回合重钉（见 OnInboxClaimed），两处钉住都在 finally 释放。
                lifecycle.PendingSelections.Set(sessionId, turnSelection);
                var turn = lifecycle.NextTurn(sessionId);
                control.PinTurn(turn, turnSelection);
                pinnedTurn = turn;
            }

            AcpPromptResult? result = null;
            try
            {
                var blocks = AcpPromptWireParser.Parse(parameters["prompt"]!.AsArray());
                var route = turnSelection is null
                    ? null
                    : new AcpAdmissionRoute(turnSelection.Provider, turnSelection.Model);
                var content = lifecycle.AdmissionServices is null
                    ? AcpPromptAdmission.Admit(blocks, lifecycle.ImagePromptEnabled)
                    : await AcpImageAdmission.AdmitAsync(
                        blocks, lifecycle.ImagePromptEnabled, route,
                        lifecycle.AdmissionServices, promptToken).ConfigureAwait(false);
                var prompt = AcpPromptWireParser.ToJsonArray(content);

                // §1106：上游 `admissionController.signal.throwIfAborted()` 在内容准入之后、
                // 写 messageId／入队之前；取消落在这个交接缝时不准入快照、不晚到执行器。
                if (promptToken.IsCancellationRequested)
                {
                    lifecycle.PendingSelections.Clear(sessionId);
                    return AcpCodec.Wire(AcpStopReason.Cancelled);
                }

                if (lifecycle.PersonaRenderer is not null && turnSelection is not null)
                {
                    var persona = lifecycle.PersonaRenderer(turnSelection);
                    if (!string.IsNullOrEmpty(persona))
                    {
                        prompt.Insert(0, new JsonObject { ["type"] = "text", ["text"] = persona });
                    }
                }
                // §1103：准入期间代理可能被宿主回收；上游在写 messageId/messageQueued 之前再查一次，
                // 避免把已保存的内容排进一个不再由本会话拥有的代理。
                AssertAgentOwned();

                // 走到这里消息已过准入并排进执行器，errorChain 才允许算到这条 prompt 上。
                lifecycle.PromptErrors.MarkQueued(sessionId);
                lifecycle.CancelCompletions.MarkQueued(sessionId);

                // §1108：上游 onAgentError 记下 agentError 后会主动 settleAfterQuiescence，
                // 不等 followup 之后的工作自己结束。本仓 executor 承担在途业务，若它挂住而
                // agent/error 已到达，就和这条错误信号竞速，直接进结算排空；放弃的 executor
                // 只观察迟到异常，不让它的返回值改写 turn failed。
                var agentErrorSignal = lifecycle.PromptErrors.ErrorSignal(sessionId);
                var executorTask = executor(sessionId, prompt, promptToken);
                if (await Task.WhenAny(executorTask, agentErrorSignal).ConfigureAwait(false) == executorTask)
                {
                    result = await executorTask.ConfigureAwait(false);
                }
                else
                {
                    ObserveAbandonedExecutor(executorTask);
                }
            }
            catch (AcpContentException error) when (error.Kind == AcpContentFailureKind.Invalid)
            {
                // §1105：上游 admissionFailure 的 AcpContentError 映射之前先丢未认领快照。
                lifecycle.PendingSelections.Clear(sessionId);
                throw AcpProtocolError.InvalidParams(error.Message);
            }
            catch (AcpContentException error)
            {
                lifecycle.PendingSelections.Clear(sessionId);
                throw AcpProtocolError.Internal(error.Message);
            }
            catch (NotSupportedException error)
            {
                lifecycle.PendingSelections.Clear(sessionId);
                throw AcpProtocolError.Internal(error.Message);
            }
            catch (AcpRequestException)
            {
                // §1105：上游 `if (admissionFailure instanceof RequestError) throw admissionFailure`——
                // 已经是协议面的错误（含 §1103 的 agent 身份门）原样透传，不二次包装。
                lifecycle.PendingSelections.Clear(sessionId);
                throw;
            }
            catch (OperationCanceledException) when (promptToken.IsCancellationRequested)
            {
                // §1106：上游取消走 `aborted` 分支，把 abort reason 吞掉后 resolve cancelled；
                // 不能让准入写前/写后检查或执行器抛出的 OCE 掉进 §1105 的通用兜底。
                lifecycle.PendingSelections.Clear(sessionId);
                if (lifecycle.AgentIdle is not null)
                {
                    await lifecycle.CancelCompletions.WaitAsync(sessionId).ConfigureAwait(false);
                }
                return AcpCodec.Wire(AcpStopReason.Cancelled);
            }
            catch (Exception error)
            {
                // §1105：上游 admissionFailure 兜底 `internalError('prompt was not queued: ' +
                // errorChain(error))`；followup 同步失败同因。清掉本 prompt 准入期暂存的快照，
                // 免得下一次 claim 把旧选择重钉到新回合（上游 followup catch 的 pendingSelections.delete）。
                lifecycle.PendingSelections.Clear(sessionId);
                throw AcpProtocolError.Internal(
                    $"prompt was not queued: {Dsh.Ai.HarnessErrors.RenderChain(error)}");
            }

            // §1108：错误信号先到时 executor 没有交回结果，agentError／turnEnd 会在下面的
            // 结算链里给出最终答案；没有结算事实时仍保持旧 fail-loud 语义。
            if (result is not null && string.IsNullOrEmpty(result.StopReason))
            {
                throw AcpProtocolError.Internal("prompt executor must return a stopReason");
            }

            // 上游 settleAfterQuiescence 在揭开最终结局前先 `await this.outputTail`：
            // executor 返回时 assistant 投影可能仍在途，此时输出失败表还没 Observe，
            // 直接 Take 会漏掉失败、误报正常 stopReason。§1065 接真排空接缝，先等在途投递
            // 排空再 Take，让在途失败归到这条 prompt。dispose 时整桥排空用的是同一条尾。
            if (lifecycle.SettleDrainer is not null)
            {
                // §1107：上游 settleAfterQuiescence 的每一格等待都与 `cancelled` 竞速，
                // 取消一发出就 break，不让挂住的 child wait 把会话单飞槽焊死
                // （turns.spec.ts:613-632）。运行时的默认排空器内部已经逐格竞速，
                // 但 SettleDrainer 是宿主接缝，注入的排空器未必；这一层再兜一次。
                // 未取消的 prompt 拿到的是永不完成的 CancellationTask，行为不变。
                var drain = lifecycle.SettleDrainer(sessionId);
                var cancelled = lifecycle.CancelCompletions.CancellationTask(sessionId);
                if (!cancelled.IsCompleted)
                {
                    var winner = await Task.WhenAny(drain, cancelled).ConfigureAwait(false);
                    // 取消优先于排空失败（§1106 的结算优先级）；排空赢下竞速才传播它的失败，
                    // 取消赢下时上游 break 后直接结算，挂住/迟到的排空不得改写 stop reason。
                    if (winner == drain && !promptToken.IsCancellationRequested)
                    {
                        await drain.ConfigureAwait(false);
                    }
                    else if (winner == cancelled)
                    {
                        // 被放弃的排空器迟到的失败仍要观察，避免 UnobservedTaskException；
                        // 但不许它改写已经按 cancelled 结算的结果。
                        _ = drain.ContinueWith(
                            static task => _ = task.Exception,
                            CancellationToken.None,
                            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                            TaskScheduler.Default);
                    }
                }
            }

            // 上游 settleAfterQuiescence：入队后才认领的 agent 错误压过执行器的正常 stopReason；
            // §1063：只有与 claim 同回合的 turn/end 才给出终局；取消仍优先于两者。
            // §1064：同回合 assistant 投影失败（outputError）优先于 agent 错误与终局，
            // 只在 cancel 之后；Decide 内部顺序是 cancel > outputError > agentError > turnEnd。
            var agentError = lifecycle.PromptErrors.Take(sessionId);
            // §1104：claim 时若把准入快照重钉到代理真回合，记录那个回合号，finally 一并释放。
            claimedTurnForRelease = lifecycle.ClaimedTurns.Turn(sessionId);
            var turnEnd = lifecycle.ClaimedTurns.Take(sessionId);
            var outputError = lifecycle.OutputFailures.Take(sessionId);
            // 被错误信号抢先结算时没有 executor 结果；结算事实缺失等价上游缺终局 → cancelled。
            var stopReason = result?.StopReason ?? AcpCodec.Wire(AcpStopReason.Cancelled);
            if (promptToken.IsCancellationRequested
                || outputError is not null || agentError is not null || turnEnd is not null)
            {
                // §1106：上游的 `isCancelled()` 在结算优先级里排第一——即使执行器已经
                // 交回正常 stopReason，只要令牌已取消就必须是 cancelled。
                var outcome = AcpSettlementPolicy.Decide(
                    promptToken.IsCancellationRequested, outputError, agentError, turnEnd);
                if (outcome.IsRejected)
                {
                    throw AcpProtocolError.Internal(outcome.RejectionMessage!);
                }
                // §1106：结算给出的 stopReason 就是最终答案——取消时没有 turnEnd 也要
                // 覆盖执行器的正常值（上游 `inflight.resolve('cancelled')` 不看 result）。
                if (outcome.StopReason is AcpStopReason mapped)
                {
                    stopReason = AcpCodec.Wire(mapped);
                }
            }

            // 上游 settleAfterQuiescence：取消一旦发生，要等 cancellationDone（代理真回 idle
            // 或从 idle 发起取消）才 resolve cancelled，不能跟着维护任务之后的 running 提前收口。
            // 完成门是"代理真回 idle"的门：只有宿主给了代理观察能力才可能结算，
            // 没有代理可观察的 handler 层装配不能拿它把取消挂住。
            if (promptToken.IsCancellationRequested)
            {
                if (lifecycle.AgentIdle is not null)
                {
                    await lifecycle.CancelCompletions.WaitAsync(sessionId).ConfigureAwait(false);
                }

                // §1109：上游 cancelPrompt 的 `done.resolve(this.outputTail)` 把输出尾当作
                // cancellationDone 的兑现值——Promise resolve 一个 thenable 会 adoption，
                // 所以 `await cancelled` 还要等这条 tail 排空。本仓完成门只等 idle，§1107
                // 的取消竞速又把整个 SettleDrainer 跳过，这里补回这一步：只等调用那一刻的
                // 快照尾，取消后新排入的 summary 既不等待，也不能改写已经决定的 cancelled。
                if (lifecycle.OutputTail is not null)
                {
                    await lifecycle.OutputTail.DrainAsync().ConfigureAwait(false);
                }
            }

            if (result?.MessageText is not null && lifecycle.SessionUpdateSink is not null)
            {
                lifecycle.SessionUpdateSink(sessionId, new JsonObject
                {
                    ["sessionUpdate"] = "agent_message_chunk",
                    ["content"] = new JsonObject
                    {
                        ["type"] = "text",
                        ["text"] = result.MessageText,
                    },
                    ["messageId"] = Guid.NewGuid().ToString("N"),
                });
            }

            if (result?.UsedTokens is int used && result?.ContextWindowSize is int size
                && lifecycle.SessionUpdateSink is not null)
            {
                lifecycle.SessionUpdateSink(sessionId, new JsonObject
                {
                    ["sessionUpdate"] = "usage_update",
                    ["used"] = used,
                    ["size"] = size,
                });
            }

            return stopReason;
        }
        finally
        {
            lifecycle.PromptErrors.End(sessionId);
            lifecycle.CancelCompletions.End(sessionId);
            lifecycle.ClaimedTurns.End(sessionId);
            lifecycle.OutputFailures.End(sessionId);
            // §1104：claim 重钉用过代理真回合时，本地回合与代理回合都释放（只匹配的那格生效）。
            if (control is not null)
            {
                if (pinnedTurn is int turn) control.ReleaseTurn(turn);
                if (claimedTurnForRelease is long claimed) control.ReleaseTurn(unchecked((int)claimed));
            }
            promptDone.TrySetResult();
            lifecycle.Cancellations.Finish(sessionId);
        }
    }

    /// <summary>
    /// 上游 <c>cancel()</c>：取消在途 prompt；没有在途 prompt 时交回宿主取消该会话的
    /// 自主工作（等价上游 <c>agent.cancel({ kind: 'user' })</c>）。
    /// </summary>
    public void Cancel()
    {
        var lifecycle = RequireLifecycle();
        if (!lifecycle.Cancellations.TryCancel(SessionId))
        {
            lifecycle.CancelAutonomousWork?.Invoke(SessionId);
        }
    }

    /// <summary>
    /// 上游 <c>close(detail)</c>：同一会话的 teardown 合并成一次——立即置 closing，
    /// 先保存选择快照并取消在途 prompt／自主工作，再按上游四段依次排空活动
    /// （在途退场＋代理 whenIdle＋输出尾）、排空子代理、flush 耐久面、释放代理句柄；
    /// 任一段失败都不短路后续段，最后按「1 条原样抛、多条聚合」上报并移出桥表。
    /// </summary>
    /// <param name="detail">取消在途 prompt 的细节（与上游入参同名同位）。</param>
    /// <returns>共享的 quiescent teardown 任务；重复调用返回同一个任务。</returns>
    public Task CloseAsync(string detail)
    {
        MarkClosing();
        var lifecycle = RequireLifecycle();
        lock (_closeGate)
        {
            _closingTask ??= new Lazy<Task>(
                () => CloseCoreAsync(lifecycle, detail), LazyThreadSafetyMode.ExecutionAndPublication);
            return _closingTask.Value;
        }
    }

    private async Task CloseCoreAsync(AcpSessionLifecycle lifecycle, string detail)
    {
        _ = detail;
        lifecycle.SaveSelection?.Invoke(SessionId);
        // §1101：上游 close 先在同步段 cancelPrompt(detail)（本仓为取消令牌），
        // 没有在途 prompt 或消息还没过准入入队时还要 agent.cancel({ kind: 'user' })。
        var queued = lifecycle.CancelCompletions.IsMessageQueued(SessionId);
        var cancelledActive = lifecycle.Cancellations.TryCancel(SessionId);
        if (!cancelledActive || !queued)
        {
            lifecycle.CancelAutonomousWork?.Invoke(SessionId);
        }
        try
        {
            async Task FlushAndDisposeAsync(string id)
            {
                var failures = new List<Exception>();
                // ① 活动排空：等在途 prompt 退场、代理 whenIdle、输出尾排空；失败只记账。
                try
                {
                    await lifecycle.Cancellations.CancelAndWaitAsync(id).ConfigureAwait(false);
                    if (lifecycle.AgentWhenIdle is not null)
                    {
                        await lifecycle.AgentWhenIdle(id).ConfigureAwait(false);
                    }
                    await DrainUpdatesAsync().ConfigureAwait(false);
                }
                catch (Exception error)
                {
                    failures.Add(AcpTeardownFailures.StageFailure(
                        AcpTeardownFailures.ActivityDrainFailurePrefix, error));
                }

                // ② 子代理森林排空；失败记 `subagent teardown failed`，不阻断后面两段。
                if (lifecycle.CloseSubagentDrainer is not null)
                {
                    try
                    {
                        await lifecycle.CloseSubagentDrainer(id).ConfigureAwait(false);
                    }
                    catch (Exception error)
                    {
                        failures.Add(AcpTeardownFailures.StageFailure(
                            AcpTeardownFailures.SubagentDrainFailurePrefix, error));
                    }
                }

                // ③ 持久化 flush；失败记 `ACP session persistence flush failed`。
                if (lifecycle.CloseFlusher is not null)
                {
                    try
                    {
                        await lifecycle.CloseFlusher(id).ConfigureAwait(false);
                    }
                    catch (Exception error)
                    {
                        failures.Add(AcpTeardownFailures.StageFailure(
                            AcpTeardownFailures.PersistenceFlushFailurePrefix, error));
                    }
                }

                // ④ 释放代理句柄；失败保留原始异常（上游 failures.push(error)）。
                try
                {
                    await DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception error)
                {
                    failures.Add(error);
                }
                finally
                {
                    // §1104：上游 close 在 disposeAgent 之后 pendingSelections.clear()——未认领的
                    // 准入快照不能跨会话存活。
                    lifecycle.PendingSelections.Clear(id);
                    lifecycle.ReleaseOwned?.Invoke(id);
                }

                var combined = AcpTeardownFailures.CombineFailures(failures);
                if (combined is not null) throw combined;
            }

            if (lifecycle.Closings is { } closings)
            {
                await closings.CloseAsync(SessionId, FlushAndDisposeAsync).ConfigureAwait(false);
            }
            else
            {
                await FlushAndDisposeAsync(SessionId).ConfigureAwait(false);
            }
        }
        finally
        {
            if (lifecycle.IsRegistered is { } registered && !registered(SessionId))
            {
                lifecycle.Cancellations.RetireSessionSlot(SessionId);
            }
        }
    }

    /// <summary>
    /// 上游 <c>onSessionEvent(session, event)</c>：只认本会话代理的会话引用；把
    /// assistant 消息、工具调用与工具结果事件排到串行输出尾；<c>turn/start</c> 在投影之前把
    /// 已有 claim 的回合换成重试 turn 并清掉旧终局（§1102）；<c>turn/end</c> 记下同一回合的
    /// 终局归属、释放该回合的模型选择钉住（上游 <c>finally</c> 的
    /// <c>modelControl.releaseTurn</c>）。
    /// </summary>
    /// <param name="session">事件归属的会话引用。</param>
    /// <param name="event">已提交的 durable 事件。</param>
    public void OnSessionEvent(Session session, SessionEvent @event)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(@event);
        if (!OwnsSession(session))
        {
            return;
        }

        var lifecycle = RequireLifecycle();
        // §1102：上游 turn/start 分支在 try 之前——重试回合换掉 claim 的回合号并清掉旧终局，
        // 未认领/已结算的回合按 ObserveTurnStart 的 claim 门 no-op。
        if (@event is TurnStartEvent turnStart)
        {
            lifecycle.ClaimedTurns.ObserveTurnStart(SessionId, turnStart.Turn);
        }

        try
        {
            if (@event is AssistantMessageEvent assistant)
            {
                var tail = _outputTail ?? lifecycle.OutputTail;
                if (tail is not null) _ = tail.DeliverAsync(SessionId, assistant);
            }
            else if (@event is ToolCallEvent toolCall)
            {
                var tail = _outputTail ?? lifecycle.OutputTail;
                if (tail is not null) _ = tail.DeliverToolCallAsync(SessionId, toolCall);
            }
            else if (@event is ToolResultEvent toolResult)
            {
                var tail = _outputTail ?? lifecycle.OutputTail;
                if (tail is not null) _ = tail.DeliverToolResultAsync(SessionId, toolResult);
            }
        }
        finally
        {
            if (@event is TurnEndEvent turnEnd)
            {
                // §1104：上游 finally 里同回合的 turn/end 清掉即时 agent 错误（
                // `inflight.agentError = undefined`），再记终局；不同回合的迟到 end 不改错误。
                lifecycle.PromptErrors.ObserveTurnEnd(
                    SessionId, turnEnd.Turn, lifecycle.ClaimedTurns.Turn(SessionId));
                lifecycle.ClaimedTurns.ObserveTurnEnd(SessionId, turnEnd.Turn, turnEnd.Reason);
                ModelControl?.ReleaseTurn(unchecked((int)turnEnd.Turn));
            }
        }
    }

    /// <summary>
    /// 上游 <c>onInboxClaimed(message, turn)</c>：把代理分配的回合绑到本会话在途的 prompt，
    /// 并把准入期暂存的 <c>pendingSelections</c> 取出（取一即删）钉到这个真回合上。
    /// </summary>
    /// <param name="turn">代理分配给被认领消息的回合号。</param>
    /// <remarks>
    /// 上游按 <c>message.id</c> 匹配 claimed 与 pending；本仓单飞按 sessionId 归属
    /// （见 <see cref="AcpPendingSelectionRegistry"/>）。取不到 pending（未准入或无路由）
    /// 时只做回合归属。模型控制未绑定（薄入口）时不钉住，但 pending 仍被取走，避免残留。
    /// </remarks>
    public void OnInboxClaimed(long turn)
    {
        var lifecycle = RequireLifecycle();
        lifecycle.ClaimedTurns.Claim(SessionId, turn);
        if (lifecycle.PendingSelections.Take(SessionId) is { } selection)
        {
            ModelControl?.PinTurn(unchecked((int)turn), selection);
        }
    }

    /// <summary>
    /// 上游 <c>onAgentError(error)</c>：把代理失败认领到本会话在途且已入队的 prompt
    /// （入队门与错误链文本由 <see cref="AcpPromptErrorRegistry"/> 把守）。
    /// </summary>
    /// <param name="error">同进程的原始失败。</param>
    public void OnAgentError(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        RequireLifecycle().PromptErrors.Observe(SessionId, AcpPromptErrorRegistry.Describe(error));
    }

    /// <summary>
    /// 上游 <c>onAgentStatus(status)</c>：把代理状态迁移交给本会话的取消完成门
    /// （只在已入队且已发出取消时，idle 或从 idle 发起的取消才完成）。
    /// </summary>
    /// <param name="status">发出的状态迁移。</param>
    public void OnAgentStatus(AgentStatus status)
    {
        RequireLifecycle().CancelCompletions.ObserveAgentStatus(
            SessionId, status == AgentStatus.Idle);
    }

    private AcpSessionLifecycle RequireLifecycle() =>
        _lifecycle ?? throw AcpProtocolError.Internal("session lifecycle is not bound");

    /// <summary>
    /// 上游 <c>assertActive</c> 的 closing 置位面：桥在 <c>session/close</c> 起点调用，
    /// 之后本会话的配置读写按上游 <c>session is closing</c> 拒绝、拓扑通知不再发布。
    /// </summary>
    public void MarkClosing() => _closing = true;

    /// <summary>
    /// 上游 <c>configOptions(signal)</c>：先过 closing 门，再投影当前全部标准配置选项。
    /// </summary>
    /// <param name="cancellationToken">可选请求取消（透传给控制器的目录与精确模型查询）。</param>
    /// <returns>model 选项，以及精确路由声明了推理强度时的 reasoning 选项。</returns>
    /// <exception cref="AcpRequestException">会话已进入关闭（<c>-32602</c> <c>session is closing</c>）。</exception>
    public ValueTask<IReadOnlyList<AcpConfigOption>> ConfigOptionsAsync(
        CancellationToken cancellationToken = default)
    {
        AssertActive();
        return RequireModelControl().OptionsAsync(cancellationToken);
    }

    /// <summary>
    /// 上游 <c>setConfig(configId, value, signal)</c>：先过 closing 门，再把一个标准选项
    /// 应用到后续回合。
    /// </summary>
    /// <param name="configId">已广告的标准选项 id。</param>
    /// <param name="value">不透明选择值。</param>
    /// <param name="cancellationToken">可选请求取消（透传给控制器的目录与精确模型查询）。</param>
    /// <returns>变更后的全部标准选项。</returns>
    /// <exception cref="AcpRequestException">会话已进入关闭（<c>-32602</c> <c>session is closing</c>）。</exception>
    /// <exception cref="AcpModelConfigException">值类型、路由、选项 id 或 effort 不合法。</exception>
    public ValueTask<IReadOnlyList<AcpConfigOption>> SetConfigAsync(
        string configId, object? value, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configId);
        AssertActive();
        return RequireModelControl().SetAsync(configId, value, cancellationToken);
    }

    /// <summary>
    /// 上游 <c>topologyChanged()</c>：后台重新发现完整配置选项，成功后把一条
    /// <c>config_option_update</c> 排到输出尾上（不阻塞调用方；已进入关闭则不再发布）。
    /// </summary>
    /// <remarks>
    /// 失败只吞掉（上游 <c>.catch(warn)</c>），不影响执行；选项发现完成后若会话已进入
    /// 关闭则不再排队。通知经 <see cref="AcpOutputTail"/> 的串行尾排出，因此排在此前
    /// 的助手/工具投影之后，后续 drain 也等它完成。
    /// </remarks>
    public void TopologyChanged()
    {
        if (_closing) return;
        var control = _modelControl;
        if (control is null) return;
        _ = PublishTopologyAsync(control);
    }

    /// <summary>上游 <c>drainUpdates()</c>：等在途更新排空；未绑定输出尾时是空操作。</summary>
    /// <returns>输出尾排空任务。</returns>
    public Task DrainUpdatesAsync() => _outputTail?.DrainAsync() ?? Task.CompletedTask;

    /// <summary>上游 <c>disposeAgent()</c>：释放本会话持有的代理句柄。</summary>
    public Task DisposeAsync() => _disposeAgent();

    /// <summary>
    /// §1096：把请求的 <see cref="CancellationToken"/> 桥成上游 <c>AbortSignal</c>
    /// （<c>AcpSession.create/resume</c> 把 <c>options.signal</c> 交给 <c>ctx.agents.create/resume</c>）。
    /// </summary>
    /// <remarks>
    /// <b>取消原因只能是 <see cref="OperationCanceledException"/>。</b> .NET 的令牌没有上游
    /// <c>AbortController.abort(reason)</c> 的自定义 reason（C# 与上游的一处形状差，同 §292 的
    /// <c>C284</c>）：取消时以 <see cref="OperationCanceledException"/> 作为中止原因，AgentLoop
    /// 的 <c>raceAbort</c> 会把它原样抛出。未取消的请求也产出非空中止信号（与上游始终传
    /// signal 同形）；创建/恢复一结束就摘掉令牌上的注册，不在请求令牌上留长寿回调。
    /// </remarks>
    private sealed class RequestSignal : IDisposable
    {
        private readonly AbortController _controller = new();
        private readonly CancellationTokenRegistration _registration;

        public RequestSignal(CancellationToken cancellationToken)
        {
            Signal = _controller.Signal;
            _registration = cancellationToken.CanBeCanceled
                ? cancellationToken.Register(
                    static state =>
                    {
                        var (controller, token) = ((AbortController Controller, CancellationToken Token))state!;
                        controller.Abort(new OperationCanceledException(token));
                    },
                    (_controller, cancellationToken))
                : default;
        }

        /// <summary>交给 <c>CreateAgentOptions.Signal</c>／<c>ResumeAgentOptions.Signal</c> 的中止信号。</summary>
        public AbortSignal Signal { get; }

        /// <summary>摘掉挂在请求令牌上的注册。</summary>
        public void Dispose() => _registration.Dispose();
    }

    private void AssertActive()
    {
        if (_closing)
        {
            throw AcpProtocolError.InvalidParams($"session is closing: {SessionId}");
        }
    }

    private AcpModelControl RequireModelControl() =>
        _modelControl ?? throw AcpProtocolError.Internal("session model control is not bound");

    private async Task PublishTopologyAsync(AcpModelControl control)
    {
        try
        {
            var options = await control.OptionsAsync().ConfigureAwait(false);
            if (_closing) return;
            var tail = _outputTail;
            if (tail is null) return;
            var update = new JsonObject
            {
                ["sessionUpdate"] = "config_option_update",
                ["configOptions"] = AcpConfigOptionWire.ToJsonArray(options),
            };
            await tail.DeliverUpdateAsync(SessionId, update).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 上游拓扑发现是旁支工作：失败或超时都不能影响主流程（.catch(warn)）。
        }
    }

    /// <summary>
    /// 上游 <c>AcpSession.create</c> 的组合形态：经真工厂创建代理并持有其句柄。
    /// </summary>
    /// <param name="ownerCtx">调用方（桥）上下文。</param>
    /// <param name="agents">提供 <see cref="AgentRegistry.CreateAsync"/> 的注册表。</param>
    /// <param name="sessionId">新会话身份。</param>
    /// <param name="cwd">会话主工作区（也是 stdio MCP 的 <c>cwd</c>）。</param>
    /// <param name="agentOptions">profile 投影出的循环选项。</param>
    /// <param name="mcpServers">本次 <c>session/new</c> 声明的 MCP 服务。</param>
    /// <param name="mcpPlugin">宿主 MCP 客户端挂载端点；缺席时只校验声明。</param>
    /// <param name="selection">§1075 会话级可变选择；提供时 install 的就是这一份 ref。</param>
    /// <param name="cancellationToken">§1096 请求取消；桥成 <c>CreateAgentOptions.Signal</c> 交给真工厂。</param>
    /// <returns>持有句柄的会话模块。</returns>
    public static async Task<AcpSession> CreateAsync(
        Context ownerCtx,
        AgentRegistry agents,
        string sessionId,
        string cwd,
        AgentOptions? agentOptions,
        IReadOnlyList<AcpMcpServer> mcpServers,
        AcpMcpPlugin? mcpPlugin = null,
        ModelSelectionRef? selection = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ownerCtx);
        ArgumentNullException.ThrowIfNull(agents);
        ArgumentNullException.ThrowIfNull(sessionId);
        ArgumentNullException.ThrowIfNull(cwd);
        ArgumentNullException.ThrowIfNull(mcpServers);

        using var requestSignal = new RequestSignal(cancellationToken);
        var handle = await agents.CreateAsync(
            ownerCtx,
            new CreateAgentOptions
            {
                SessionId = new SessionId(sessionId),
                Meta = new SessionCreationMeta { Cwd = cwd },
                AgentOptions = agentOptions,
                Signal = requestSignal.Signal,
                Setup = ComposeSetup(agentOptions, mcpServers, cwd, mcpPlugin, selection),
            }).ConfigureAwait(false);
        return new AcpSession(sessionId, handle);
    }

    /// <summary>
    /// 上游 <c>AcpSession.resume</c> 的组合形态：经真工厂恢复代理并持有其句柄。
    /// </summary>
    /// <param name="ownerCtx">调用方（桥）上下文。</param>
    /// <param name="agents">提供 <see cref="AgentRegistry.ResumeAsync"/> 的注册表。</param>
    /// <param name="sessionId">要恢复的已持久化会话身份。</param>
    /// <param name="cwd">请求主工作区（stdio MCP 的 <c>cwd</c>）。</param>
    /// <param name="agentOptions">profile 投影出的循环选项。</param>
    /// <param name="mcpServers">本次 <c>session/resume</c> 声明的 MCP 服务。</param>
    /// <param name="mcpPlugin">宿主 MCP 客户端挂载端点；缺席时只校验声明。</param>
    /// <param name="selection">§1075 会话级可变选择；提供时 install 的就是这一份 ref。</param>
    /// <param name="cancellationToken">§1096 请求取消；桥成 <c>ResumeAgentOptions.Signal</c> 交给真工厂。</param>
    /// <returns>持有句柄的会话模块。</returns>
    /// <remarks>
    /// §1076：上游 <c>AcpSession.resume</c> 在组合期用 <c>agent.session.requestHeader()</c>
    /// 重建所选路由，再装进 agent 作用域。这里经
    /// <see cref="ComposeSetup"/> 的 <c>restoreSelectionFromSession</c> 打开同一格：
    /// 恢复出的日志头优先，共享 ref 当前值（部署兜底）只作 fallback。
    /// </remarks>
    public static async Task<AcpSession> ResumeAsync(
        Context ownerCtx,
        AgentRegistry agents,
        string sessionId,
        string cwd,
        AgentOptions? agentOptions,
        IReadOnlyList<AcpMcpServer> mcpServers,
        AcpMcpPlugin? mcpPlugin = null,
        ModelSelectionRef? selection = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ownerCtx);
        ArgumentNullException.ThrowIfNull(agents);
        ArgumentNullException.ThrowIfNull(sessionId);
        ArgumentNullException.ThrowIfNull(cwd);
        ArgumentNullException.ThrowIfNull(mcpServers);

        using var requestSignal = new RequestSignal(cancellationToken);
        var handle = await agents.ResumeAsync(
            ownerCtx,
            new ResumeAgentOptions
            {
                ResumeSessionId = new SessionId(sessionId),
                AgentOptions = agentOptions,
                Signal = requestSignal.Signal,
                Setup = ComposeSetup(
                    agentOptions, mcpServers, cwd, mcpPlugin, selection, restoreSelectionFromSession: true),
            }).ConfigureAwait(false);
        return new AcpSession(sessionId, handle);
    }

    /// <summary>
    /// 上游 <c>AcpSession.create/resume</c> 的工厂 <c>setup</c> 回调：在 agent 的两个 id
    /// 发布<b>之前</b>依次完成两格——<c>modelControl.install(agentCtx)</c> 与
    /// <c>await mountAcpMcpServers(agentCtx, mcpServers, cwd)</c>。
    /// </summary>
    /// <param name="agentOptions">profile 投影出的循环选项；无路由时模型选择那一格缺席。</param>
    /// <param name="mcpServers">本次会话声明的 MCP 服务。</param>
    /// <param name="cwd">stdio MCP 的主工作区。</param>
    /// <param name="mcpPlugin">宿主 MCP 客户端挂载端点；缺席时只做声明校验。</param>
    /// <param name="selection">§1075 会话级可变选择；提供时安装这一份 ref 而非按 agentOptions 另造。</param>
    /// <param name="restoreSelectionFromSession">
    /// §1076：是否在组合期从恢复出的会话日志头重建所选路由（上游 <c>AcpSession.resume</c>）；
    /// 新建会话（创建）不读日志头，只看 ref 当前值／agentOptions 投影。
    /// </param>
    /// <returns>两格都缺席时为 null；否则是组合期装配回调。</returns>
    public static AgentSetup? ComposeSetup(
        AgentOptions? agentOptions,
        IReadOnlyList<AcpMcpServer> mcpServers,
        string cwd,
        AcpMcpPlugin? mcpPlugin = null,
        ModelSelectionRef? selection = null,
        bool restoreSelectionFromSession = false)
    {
        ArgumentNullException.ThrowIfNull(mcpServers);
        ArgumentNullException.ThrowIfNull(cwd);

        var selectionSetup = SelectionSetup(agentOptions, selection, restoreSelectionFromSession);
        if (selectionSetup is null && mcpServers.Count == 0)
        {
            return null;
        }

        return async (agentCtx, agent) =>
        {
            if (selectionSetup is not null)
            {
                await selectionSetup(agentCtx, agent).ConfigureAwait(false);
            }

            if (mcpServers.Count > 0)
            {
                // 上游先 resolveMcpConfigs(全部声明) 再逐个挂载：任一声明不合法时一个都不挂。
                // 校验由 AcpMcp 完成；宿主端点缺席时用不挂载的端点，仅做声明面。
                AcpMcpPlugin plugin = mcpPlugin ?? (static (_, _) => default);
                await AcpMcp.MountAcpMcpServersAsync(
                    config => plugin(agentCtx, config), mcpServers, cwd).ConfigureAwait(false);
            }

            return null;
        };
    }

    /// <summary>
    /// §1073：上游 <c>modelControl.install(agentCtx)</c> 一格——在 agent 的两个 id 发布
    /// <b>之前</b>把选择装进 agent 作用域，使该会话的提示词装配写 provider/model 变量、
    /// 请求改写走所选路由。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 上游装的是会话级可变选择（<c>set_config</c> 之后下一次请求跟着换路由）。§1075 起
    /// 桥把 <c>AcpModelControl.SelectionRef</c> 作为 <paramref name="selection"/> 传进来，
    /// 这里 install 的就是控制器自己持有的那一份 ref——<c>set_config_option</c> 写进同一对象，
    /// 下一回合的装配变量与请求改写读到新路由。调用方不提供时仍按 profile 的 agentOptions
    /// 另造一份最小 ref（直连工厂的判据/旧调用点路径）。
    /// </para>
    /// <para>
    /// install 句柄挂到 agentCtx 的 effect 上，随 agent 拆除幂等释放；与 <c>ModelSelectionInstaller</c>
    /// 内部三个监听器同寿命，不重复释放。
    /// </para>
    /// </remarks>
    private static AgentSetup? SelectionSetup(
        AgentOptions? agentOptions,
        ModelSelectionRef? selection,
        bool restoreSelectionFromSession)
    {
        var installed = selection;
        if (installed is null)
        {
            if (agentOptions is null
                || agentOptions.Provider is null
                || agentOptions.Model is null)
            {
                if (!restoreSelectionFromSession)
                {
                    return null;
                }

                // 恢复期即便没有部署兜底路由也要装：日志里可能还存着上一次的选择。
                installed = new ModelSelectionRef();
            }
            else
            {
                installed = new ModelSelectionRef
                {
                    Current = new ModelSelection
                    {
                        Provider = agentOptions.Provider,
                        Model = agentOptions.Model,
                        ReasoningEffort = agentOptions.ReasoningEffort,
                    },
                };
            }
        }

        return (agentCtx, agent) =>
        {
            if (restoreSelectionFromSession)
            {
                // 上游 resume 的 setup：selectionFor(agent.session.requestHeader(), fallback)。
                var restored = AcpSessionSelection.Restore(agent.Session.RequestHeader(), installed.Current);
                if (restored is not null)
                {
                    installed.Current = restored;
                }
            }

            var handle = ModelSelectionInstaller.Install(agentCtx, installed);
            _ = agentCtx.Effect(
                () => new Effect.Disposer(() =>
                {
                    handle.Dispose();
                    return ValueTask.CompletedTask;
                }),
                "acp.selection.setup");
            return Task.FromResult<IAgentSetupCommit?>(null);
        };
    }
}
