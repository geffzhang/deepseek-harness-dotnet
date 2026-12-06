namespace Dsh.AgentLoop;

using System.Text.Json.Nodes;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Llm;
using Dsh.Scope;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.Tools;

// ⚠️ `Dsh.SystemPrompt` 是**命名空间**，而它里面那个类也叫 `SystemPrompt`——
// 直接 `using Dsh.SystemPrompt;` 会让 `SystemPrompt` 这个名字在两个意思之间摇摆
// （CS0118）。别名把"那个类"钉死成 `PromptService`，而 `PromptAssembly`／
// `AssembleContext`／`PromptRender` 仍按原名进来。
using Dsh.SystemPrompt;
using PromptService = Dsh.SystemPrompt.SystemPrompt;

/// <summary>
/// 驱动器已经建好、可以发出去的那一次请求（上游 <c>buildRequest</c> 的返回值）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它把"请求"与"请求的元数据"放在一起。</b> 上游 <c>buildRequest</c> 返回的是
/// <c>GenerateOptions</c>，而元数据（provider、model）已经在那份 options 里了；
/// 但"这次请求带的是哪个已绑定的调用"不在里面——那是 <c>preparedCall</c>，
/// 上游在 <c>step()</c> 里分开用（<c>preparedCall?.stream(request) ?? llm.stream(request)</c>）。
/// 本仓把两者放在一起，因为**"用哪条路发"是这次请求的一部分**：
/// 发请求的人不该自己再决定"这次是走绑定那代还是走服务本身"。
/// </para>
/// <para>
/// <b>请求本身是不可变的。</b> 上游那个 <c>deepFreeze</c> 把头与边界消息冻起来，
/// 于是"改请求内容"会**大声地抛**而不是静默地改（上游那条判据：
/// "a mutation attempt on the frozen request content throws into the step (loud, not silent)"）。
/// 本仓用不可变集合兑现这个契约（<c>C075</c> 登过账）。
/// </para>
/// </remarks>
public sealed record BuiltRequest
{
    /// <summary>派生好的请求（已经打上代理循环的标记）。</summary>
    public required GenerateOptions Options { get; init; }

    /// <summary>已绑定的调用；这条路由没注册适配器时为 <see langword="null"/>。</summary>
    public PreparedLlmCall? PreparedCall { get; init; }
}

/// <summary>
/// 默认驱动器：把一个会话推过回合与步的边界（上游 <c>ReactLoopAgent</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它现在是整条循环，不再有"跑一步"那道假缝。</b> 上游那个类 705 行里有两半：相位机＋
/// 驱动道（<c>status</c>／<c>setPhase</c>／五个入站入口／<c>runMaintenance</c>／
/// <c>wakeDriver</c>／<c>whenIdle</c>／<c>kick</c>）与回合本体（<c>turn</c>／<c>step</c>／
/// <c>prepareRequest</c>／<c>buildRequest</c>）。§235 落前半边时把 <c>step()</c> 留在一道
/// <c>IAgentTurnRunner</c> 缝后面（好让判据不必知道 chunk 的形状），§237 把它接回来：
/// **那道缝在 <c>src</c> 里从来没有实现过**，一个只被假对象实现的能力面等于一条从未
/// 成功走过的路径（<c>C325</c> 同族）。模型那半边现在的接缝是
/// <see cref="ILlmCallSource"/>——那是"服务能做什么"，不是"这一步怎么跑"。
/// </para>
/// <para>
/// <b>相位是可变的抽象记录，不是联合。</b> 上游在原地改 <c>phase.turn</c>／
/// <c>phase.step</c>／<c>phase.abort</c>，值类型联合改不动自己——见 <see cref="AgentPhase"/>。
/// </para>
/// <para>
/// <b><c>whenIdle</c> 的双读必须照抄。</b> 它等的是"**新**活动"：一个驱动器在
/// <c>activityDone</c> 上等待期间可能又起了另一个（闩住的重放），所以要
/// <c>do { await (activity = activityDone) } while (activity != activityDone)</c>。
/// 写成"await activityDone 一次"会漏掉"等待期间被替换掉的那一个"。
/// </para>
/// </remarks>
public sealed class ReactLoopAgent : IAgent
{
    private readonly Context _loopCtx;
    private readonly AgentEvents _dispatch;
    private readonly Scope _scope;

    private AgentPhase _phase;
    private Task _activityDone = Task.CompletedTask;

    /// <summary>这个循环实例是否已经记过它自己的请求头锚点（上游 <c>requestHeaderLogged</c>）。</summary>
    /// <remarks>
    /// <b>它不是"会话里有没有头"。</b> 一个恢复出来的代理，日志里**已经有**头，
    /// 但这个实例**自己**还没记过——于是它第一次发请求时走的是"续跑"那一支
    /// （<c>reason: 'resume'</c>），而那个头是它这次落的。
    /// 两者混为一谈的症状是：恢复出来的代理第一次请求被记成 <c>initial</c>，
    /// 于是日志里出现两个"最初的头"。
    /// </remarks>
    private bool _requestHeaderLogged;

    /// <summary>上一次建请求时的表面代数（上游 <c>requestSurfaceGeneration</c>）。</summary>
    private long _requestSurfaceGeneration;

    /// <summary>这条代理生命周期里的第几次模型尝试（上游 <c>assistantAttemptCounter</c>，从 1 起）。</summary>
    /// <remarks>
    /// <b>它按"尝试"数，不按"步"数。</b> 一次重试会再 +1——同一个步里失败两次就有两个
    /// <c>attemptId</c>，否则两次尝试的帧会在订阅方那边合成一条。
    /// </remarks>
    private long _assistantAttemptCounter;

    /// <summary>下一个实时帧的序号（上游 <c>assistantStreamRevision</c>）。</summary>
    /// <remarks>
    /// <b>它跨尝试连续。</b> 上游那个计数器是代理级的（<c>() =&gt; ++this.assistantStreamRevision</c>），
    /// 于是订阅方看到的是一个单调序列，而不是"每次尝试都从 0 重来"——后者会让"帧 3 到了"
    /// 在两条尝试之间变得有歧义。
    /// </remarks>
    private int _assistantStreamRevision;

    /// <summary>已经被彻底冻结过的消息身份（上游那个 <c>WeakSet&lt;Message&gt;</c>）。</summary>
    /// <remarks>
    /// <b>按引用记，不按值记。</b> C# 的 <c>Message</c> 是 record（值相等），
    /// 所以两个内容相同但身份不同的消息在 <c>HashSet</c> 里长得一样——
    /// 而上游那个 <c>WeakSet</c> 记的是**身份**。用 <see cref="ReferenceEqualityComparer"/>
    /// 才是同一个意思。
    /// </remarks>
    private readonly HashSet<Message> _frozenMessages = new(ReferenceEqualityComparer.Instance);

    private readonly RuntimeContextProjection _runtimeContext;
    private readonly SystemPromptProjection _systemPromptProjection;

    /// <summary>构造一个驱动器。</summary>
    /// <param name="loopCtx">循环所在的上下文（服务与通知都从它拿）。</param>
    /// <param name="id">会话身份。</param>
    /// <param name="options">代理选项。</param>
    /// <param name="session">它驱动的会话。</param>
    /// <param name="projections">投影注册表（读 <c>inbox</c> 与 <c>turnBoundary</c> 单元）。</param>
    /// <param name="config">循环配置（工具派发要从它读并行上限）。</param>
    /// <param name="llm">模型服务那扇门（<c>prepareCall</c> ＋ <c>stream</c>）。</param>
    /// <param name="systemPrompt">提示词装配器。</param>
    /// <exception cref="ArgumentNullException">任一参数为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <b>配置是显式交进来的，不是从上下文里取的。</b> 上游那句是
    /// <c>this.loopCtx.agentLoop.config.maxParallelToolCalls.get()</c>——它读的是插件配置的**活视图**
    /// （每批工具调用读一次，改配置对下一批立刻生效）。本仓没有那层"插件配置住进上下文"的机制，
    /// 于是照 <see cref="ToolCallScheduler"/> 的先例把它交进来；调度器每批调一次
    /// <c>Func&lt;int&gt;</c>，所以"读活的"这一格仍由调用方决定。
    /// </remarks>
    public ReactLoopAgent(
        Context loopCtx,
        SessionId id,
        AgentOptions options,
        Session session,
        SessionProjectionRegistry projections,
        AgentLoopConfig config,
        ILlmCallSource llm,
        PromptService systemPrompt)
    {
        ArgumentNullException.ThrowIfNull(loopCtx);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(projections);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(llm);
        ArgumentNullException.ThrowIfNull(systemPrompt);

        _loopCtx = loopCtx;
        Id = id;
        Options = options;
        Session = session;
        Config = config;
        Llm = llm;
        SystemPrompt = systemPrompt;
        _dispatch = AgentEvents.For(loopCtx, this);
        _scope = Scope.Mint(loopCtx, this);
        Inbox = new ReactLoopInbox(projections, session, new AgentEventDispatch(_scope.Ctx, this));
        _runtimeContext = new RuntimeContextProjection(_scope.Ctx, session);
        _systemPromptProjection = new SystemPromptProjection(session);

        // 上游从 `turnBoundary` 投影里读出上一个回合号，于是恢复出来的代理接着数，
        // 而不是从 1 重来（`lastTurn ?? 0`）。
        _phase = new IdleAgentPhase(LastTurnOf(projections, session));
        _requestSurfaceGeneration = session.Surface.ContentGeneration;
    }

    /// <inheritdoc />
    public SessionId Id { get; }

    /// <inheritdoc />
    public AgentOptions Options { get; }

    /// <inheritdoc />
    public Session Session { get; }

    /// <inheritdoc />
    public IInbox Inbox { get; }

    /// <inheritdoc />
    public Context Ctx => _scope.Ctx;

    /// <summary>这个驱动器的代理作用域（工厂的反向拆除要它）。</summary>
    /// <remarks>
    /// <para>
    /// <b>为什么是 <see langword="internal"/> 而不是公开。</b> 上游 <c>prepare()</c> 用两处：
    /// 把 <c>scope.rawDispose</c> 交给工厂自己的 fiber（"在原 fiber 上收养这个作用域，
    /// 这样它不可能比 teardown 先卸载"），以及在 teardown 里 <c>await machine.scope.dispose()</c>。
    /// 两处都在同一个程序集里，而"谁能拆这个作用域"是一个能力问题——
    /// 公开出去等于把拆除权交给任何拿到代理的人，那与 <see cref="AgentHandle"/> 的整条论证冲突。
    /// </para>
    /// <para>
    /// <b>它不该被当成"上下文访问器"。</b> 想注册作用域内的东西请用 <see cref="Ctx"/>；
    /// 这个属性只回答"这条生命周期的拆除边界是哪一个"。
    /// </para>
    /// </remarks>
    internal Scope Scope => _scope;

    /// <summary>循环配置（工具派发的并行上限从这里读）。</summary>
    public AgentLoopConfig Config { get; }

    /// <summary>模型服务那扇门。</summary>
    public ILlmCallSource Llm { get; }

    /// <summary>提示词装配器。</summary>
    public PromptService SystemPrompt { get; }

    /// <summary>这个循环实例是否已经记过它自己的请求头锚点（判据与内省用）。</summary>
    public bool RequestHeaderLogged => _requestHeaderLogged;

    /// <summary>上一次建请求时的表面代数（判据与内省用）。</summary>
    public long RequestSurfaceGeneration => _requestSurfaceGeneration;

    /// <inheritdoc />
    public AgentStatus Status =>
        _phase is IdleAgentPhase or MaintenanceAgentPhase ? AgentStatus.Idle : AgentStatus.Running;

    /// <summary>当前相位（判据与内省用）。</summary>
    public AgentPhase Phase => _phase;

    /// <inheritdoc />
    public void Send(UserMessage message, InboxTarget target, bool wakeup)
    {
        ArgumentNullException.ThrowIfNull(message);

        // 唤醒输入不能加入一个已经被中止的活动，所以它开下一回合。
        // ⚠️ 这个分类必须在**插入之前**算出来：一个重入的取消（投影观察者里发生的）
        // 会让信号中止，而那时再分类就把这条消息说成"进这一回合"了。
        var wakingAfterAbort = wakeup
            && _phase is not IdleAgentPhase
            && _phase.Signal is { IsCancellationRequested: true };

        var resolvedTarget = wakingAfterAbort ? InboxTarget.NextTurn : target;
        _ = Inbox.Splice(resolvedTarget, int.MaxValue, 0, [message]);
        if (wakeup)
        {
            WakeDriver(wakingAfterAbort);
        }
    }

    /// <inheritdoc />
    public void Followup(UserMessage message) => Send(message, InboxTarget.NextTurn, true);

    /// <inheritdoc />
    public void Steer(UserMessage message) => Send(message, InboxTarget.NextStep, true);

    /// <inheritdoc />
    public void Inject(UserMessage message) => Send(message, InboxTarget.NextStep, false);

    /// <inheritdoc />
    public void Cancel(AgentCancelCause cause, CancelOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(cause);

        if (options?.KeepInbox != true)
        {
            Inbox.Clear();
            if (_phase is not IdleAgentPhase)
            {
                _phase.WakeRequested = false;
            }
        }

        if (_phase is not IdleAgentPhase)
        {
            Abort(_phase, cause);
        }
    }

    /// <inheritdoc />
    public async Task<T> RunMaintenanceAsync<T>(Func<CancellationToken, Task<T>> task)
    {
        ArgumentNullException.ThrowIfNull(task);

        if (_phase is not IdleAgentPhase)
        {
            throw new InvalidOperationException($"agent \"{Id.Value}\" already has active work");
        }

        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var abort = new CancellationTokenSource();
        var maintenance = new MaintenanceAgentPhase(abort, _phase.LastTurn, false);
        SetPhase(maintenance);
        _activityDone = done.Task;

        try
        {
            return await task(abort.Token).ConfigureAwait(false);
        }
        finally
        {
            SetPhase(new IdleAgentPhase(maintenance.LastTurn));
            if (maintenance.AbortCause is not { Kind: "disposed" }
                && maintenance.WakeRequested
                && Inbox.HasPending)
            {
                WakeDriver();
            }

            done.TrySetResult();
        }
    }

    /// <inheritdoc />
    public async Task WhenIdleAsync()
    {
        // ⚠️ 双读：等的是"**新**活动"。一个驱动器在等待期间可能又起了另一个（闩住的重放），
        // 单读会漏掉"等待期间被替换掉的那一个"——上游的 do/while 就是这个意思。
        Task activity;
        do
        {
            await (activity = _activityDone).ConfigureAwait(false);
        }
        while (activity != _activityDone);
    }

    /// <summary>
    /// 起一个驱动器，或者把唤醒闩在维护任务／一个被中止的活动后面。
    /// </summary>
    /// <param name="wakeAfterAbort">
    /// <see cref="Send"/> 的分类结果（"被中止之后的那次唤醒"），在插入之前算出来，
    /// 好让重入的取消改不了它。
    /// </param>
    /// <remarks>
    /// <b>闩的规则有两处不对称。</b> 维护中与"中止后的唤醒"会闩住（等收敛时重放），
    /// 而 <b>disposed 从不闩</b>——拆卸时不该等一个模型回合。
    /// </remarks>
    private void WakeDriver(bool wakeAfterAbort = false)
    {
        if (_phase is not IdleAgentPhase)
        {
            // 维护中的驱动器与被中止的驱动器送不出这次唤醒：闩住它，等收敛时重放。
            // 活着的驱动器自己会认领队列里的活；拆卸从不闩，所以拆卸不等任何模型回合。
            if (_phase.AbortCause is not { Kind: "disposed" }
                && (_phase is MaintenanceAgentPhase || wakeAfterAbort))
            {
                _phase.WakeRequested = true;
            }

            return;
        }

        var driver = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _activityDone = driver.Task;
        SetPhase(new RunningAgentPhase(new CancellationTokenSource(), _phase.LastTurn, 0, false));
        _ = KickAsync(driver);
    }

    /// <summary>驱动器的循环：一直跑到没有回合要跑了。</summary>
    /// <param name="driver">驱动器这一趟的完成凭据。</param>
    /// <remarks>
    /// <b>失败与取消都在驱动器边界收住。</b> 它们已经被报过了（<c>agent/error</c>／
    /// <c>turn/end</c>），这里再抛一次会让"驱动器的失败"变成调用方的失败。
    /// </remarks>
    private async Task KickAsync(TaskCompletionSource driver)
    {
        try
        {
            while (await TurnAsync().ConfigureAwait(false))
            {
            }
        }
        catch (Exception)
        {
            // 已报过的失败与取消在驱动器边界收住。
        }
        finally
        {
            if (_phase is RunningAgentPhase running)
            {
                var wakeRequested = running.WakeRequested;
                var turn = running.Turn;
                SetPhase(new IdleAgentPhase(turn));
                if (wakeRequested && Inbox.HasPending)
                {
                    WakeDriver();
                }
            }

            driver.TrySetResult();
        }
    }

    /// <summary>开一个回合。</summary>
    /// <returns>还要不要再开一个回合。</returns>
    /// <exception cref="InvalidOperationException">没有驱动器预留就开回合。</exception>
    private async Task<bool> TurnAsync()
    {
        if (_phase is not RunningAgentPhase phase)
        {
            throw new InvalidOperationException($"agent \"{Id.Value}\": turn without driver reservation");
        }

        var signal = phase.Abort.Token;
        signal.ThrowIfCancellationRequested();
        var turn = phase.Turn + 1;
        Session.Append(new TurnStartEvent(turn));
        phase.Turn = turn;

        TurnEndReason? turnEnds = null;
        var target = InboxTarget.NextTurn;
        try
        {
            while (true)
            {
                signal.ThrowIfCancellationRequested();
                var step = phase.Step + 1;

                var claimed = Inbox.Claim(target, turn);

                // ⚠️ claim 之后还要查一次信号。上游 `preStep` 里 claim 与前步瀑布之间就有这么一次
                // `signal.throwIfAborted()`：claim 会发 `agent/inbox/claimed` 通知，而那个通知的
                // 监听器可以**重入**地取消。没有这一次检查，重入取消会被当成"步还没开始"，
                // 回合照常落一条 `step/start`。
                signal.ThrowIfCancellationRequested();

                var prepared = await DecideStepAsync(turn, step, claimed, signal).ConfigureAwait(false);

                // ⚠️ 瀑布之后还要查一次信号。上游 `preStep` 末尾就是这么写的：
                // `signal.throwIfAborted()` 落在 `decision.kind === 'reject'` **之前**。
                // 没有这一次检查，"中止"与"被策略拦住"就分不清了——前步监听器一边否决
                // 一边把回合取消时，回合会以 blocked 收口，而**中止**的那一格被吞掉。
                signal.ThrowIfCancellationRequested();

                if (prepared.Rejected)
                {
                    turnEnds = new BlockedTurnEnd();
                    return false;
                }

                var enter = prepared.Enter!;
                var messages = enter.Messages;

                // 一条被移除的唤醒消息、或一个被改写成空的"进入"决定，**仍然占住**最初的
                // 回合边界——只是它不花一次模型调用。
                if (phase.Step == 0 && messages.Count == 0)
                {
                    turnEnds = new CompletedTurnEnd();
                    return false;
                }

                signal.ThrowIfCancellationRequested();
                Session.Append(new StepStartEvent(turn, step));
                phase.Step = step;

                try
                {
                    // ⚠️ 请求是在**步已经开了之后**才建的。上游那个顺序是
                    // `step/start` → `prepareRequest` → `buildRequest` → dispatch：
                    // 一次请求失败时，回合日志里已经有"这一步开了"，于是读者看得见
                    // "哪一步发的请求没成功"，而不是"这一步根本没发生"。
                    //
                    // ⚠️ 建请求在 `StepAsync` 的**循环里面**，因为它每次重试都要重建一次。
                    var stepEnd = await StepAsync(turn, step, signal, prepared).ConfigureAwait(false);

                    // max-tokens 是**黏**的：任何一步撞了上限，后面的正常步骤不许把回合结局降级。
                    if (turnEnds is not MaxTokensTurnEnd)
                    {
                        turnEnds = stepEnd;
                    }
                }
                finally
                {
                    Session.Append(new StepEndEvent(turn, step));
                }

                signal.ThrowIfCancellationRequested();
                if (turnEnds is not null && Inbox.NextStep.Count == 0)
                {
                    await _dispatch.SerialTurnStoppingAsync(turn, signal).ConfigureAwait(false);
                    signal.ThrowIfCancellationRequested();
                }

                // ⚠️ **收口之后要再看一次队列**，不能把两次检查合成一次。
                // `agent/turn-stopping` 的监听器可以 `steer()` 出下一步——上游正是靠
                // 那一次"还没 break"的窗口让它在**同一个回合**里再走一步。合并成一次时，
                // 那次 steer 会落到 next-step 里、回合照样收口，然后驱动器**新开一个回合**：
                // 日志上是两条 `turn/end`，而 max-tokens 的黏性跟着丢在回合边界上。
                if (turnEnds is not null && Inbox.NextStep.Count == 0)
                {
                    break;
                }

                target = InboxTarget.NextStep;
            }
        }
        catch (Exception) when (signal.IsCancellationRequested)
        {
            // ⚠️ 上游 `turn()` 的 catch 看的是"**信号有没有被中止**"，不是"抛的是什么异常"：
            // 上游那个 `abortedCancelCause(signal)` 只问 `signal.aborted`，而上游那个 mock
            // 适配器在中止时抛的是**普通** `Error('aborted')`（不是 AbortError），
            // 上游那条判据同时断言 `agent/error` 为空。
            //
            // 按异常类型分类（只把 `OperationCanceledException` 当中止）会把这一格记成
            // "错误回合"，还多发一条上游没有的 `agent/error`。
            turnEnds = new AbortedTurnEnd(phase.AbortCause ?? new LegacyAgentCancel());
            throw;
        }
        catch (Exception error)
        {
            // 每一次失败都是结构化的：`LlmError` 保留它的事实，其余压成 `errorChain` 文本
            // 归到 `UNKNOWN` 码下。
            turnEnds = new ErrorTurnEnd(
                error is LlmError llm
                    ? llm.Failure
                    : new LlmFailure(ErrorChain(error), LlmErrorCodes.Unknown));
            ThrowError(turn, step: phase.Step, error);
        }
        finally
        {
            Session.Append(new TurnEndEvent(turn, turnEnds ?? new CompletedTurnEnd()));
        }

        if (!Inbox.HasPending)
        {
            return false;
        }

        // 一个**新的**信号源让旧信号源上闩的门失效：活着的驱动器自己认领队列。
        phase.Abort = new CancellationTokenSource();
        phase.WakeRequested = false;
        phase.Step = 0;
        return true;
    }

    /// <summary>
    /// 跑一步：建请求、消费流、结算、按结局决定这一步有没有结束（上游 <c>ReactLoopAgent.step</c>）。
    /// </summary>
    /// <param name="turn">回合号。</param>
    /// <param name="step">步号。</param>
    /// <param name="signal">这一回合的控制信号。</param>
    /// <param name="prepared">这一步的决定（装配好的提示词 ＋ 进入的消息）。</param>
    /// <returns>这一步的终局；<see langword="null"/> 表示"这一步没结束，还要再走一步"。</returns>
    /// <remarks>
    /// <para>
    /// <b>那个 <c>while (true)</c> 转的是"同一步的多次尝试"，不是"多个步"。</b> 只有两种事会
    /// <c>continue</c>：一次失败被 <c>agent/request-error</c> 瀑布判成"重试"。重试**不换步**——
    /// 日志里没有第二条 <c>step/start</c>，但会有第二个 <c>attemptId</c> 与第二条
    /// <c>assistant/attempt</c>。
    /// </para>
    /// <para>
    /// <b>请求每次尝试都重建，提示词与用户消息只在第一次提交。</b> 这不是优化：重试时按"当时的事实"
    /// 重算配置（头可能变了），而把用户消息再提交一遍会让历史里出现两条同样的话。
    /// </para>
    /// <para>
    /// <b>三种"没有提交可见消息"的尝试要分开。</b> ① 流还没开始就失败（<c>!started</c>）：一条帧
    /// 都不发，异常原样上抛；② 流开始后失败、且信号已中止：把已经交付的前缀定型成一条
    /// <c>interrupted</c> 的助手消息（没有可见前缀时退成 <c>assistant/attempt</c>）；
    /// ③ 流正常结束但 <c>finish</c> 是 error／aborted：结算 <c>assistant/attempt</c>，
    /// 然后问瀑布要不要重试。
    /// </para>
    /// <para>
    /// <b>结算失败要包成 <see cref="AggregateException"/>，而且两个失败都要在。</b>
    /// 只抛后者会把"模型那边出的事"从诊断里抹掉；只抛前者会让调用方以为这条尝试没落盘。
    /// </para>
    /// <para>
    /// <b>装配失败（<see cref="AssistantStreamAttempt.Blocks"/> 抛）走的是"放弃"。</b> 那时候一条
    /// 持久事件都没提交，发"放弃"帧是订阅方唯一的收口信号。
    /// </para>
    /// </remarks>
    private async Task<TurnEndReason?> StepAsync(
        long turn,
        long step,
        CancellationToken signal,
        PreparedStep prepared)
    {
        if (_phase is not RunningAgentPhase)
        {
            throw new InvalidOperationException($"agent \"{Id.Value}\": step outside running phase");
        }

        signal.ThrowIfCancellationRequested();

        var assembly = prepared.Assembly;
        var enter = prepared.Enter!;
        var firstAttempt = true;
        while (true)
        {
            var request = await BuildStepRequestAsync(turn, step, signal, assembly, enter, firstAttempt)
                .ConfigureAwait(false);
            firstAttempt = false;

            var live = new AssistantStreamAttempt(
                Session.Id,
                ++_assistantAttemptCounter,
                () => ++_assistantStreamRevision,
                turn,
                step,
                _dispatch.EmitAssistantStream);

            var started = false;
            try
            {
                // ⚠️ 两条路都在：绑定了就走那一代适配器，没绑定（或准备被容忍地失败了）
                // 就走服务本身。上游那句是 `preparedCall?.stream(request) ?? llm.stream(request)`。
                var stream = request.PreparedCall is { } preparedCall
                    ? preparedCall.Stream(request.Options)
                    : Llm.StreamAsync(request.Options);

                signal.ThrowIfCancellationRequested();
                live.Start();
                started = true;
                await foreach (var chunk in stream.ConfigureAwait(false))
                {
                    // ⚠️ 检查在**收下 chunk 之后、交给尝试之前**：上游那个顺序让"取消到达"
                    // 一定先于"这一条进了流"，否则被取消的那一帧会出现在日志里。
                    signal.ThrowIfCancellationRequested();
                    live.Push(chunk);
                }

                signal.ThrowIfCancellationRequested();
            }
            catch (Exception error)
            {
                // 还没发过开始帧的尝试没有"已开始"可言：一条帧都不留，异常原样交给驱动道
                // （上游 `if (!started) throw error`）。
                if (!started)
                {
                    throw;
                }

                try
                {
                    if (signal.IsCancellationRequested)
                    {
                        SettleInterrupted(live, turn, step, request.Options);
                    }
                    else
                    {
                        SettleAttempt(live, turn, step);
                    }
                }
                catch (Exception settlementError)
                {
                    throw new AggregateException(
                        "Assistant stream failed and its durable settlement was rejected",
                        error,
                        settlementError);
                }

                throw;
            }

            try
            {
                var failure = FinishFailureOf(live.Finish);
                if (failure is not null)
                {
                    SettleAttempt(live, turn, step);

                    // 瀑布的最内层是"不重试"：没有任何监听器时，这个失败原样抛出去。
                    var action = await _dispatch.RequestErrorAsync(
                        turn,
                        step,
                        request.Options.Provider,
                        failure,
                        request.PreparedCall?.RetryPolicy,
                        signal,
                        () => Task.FromResult(RequestErrorAction.NoRetry)).ConfigureAwait(false);

                    // ⚠️ 瀑布之后还要查一次信号。上游那一次检查落在"是不是重试"**之前**：
                    // 一个监听器一边说重试、一边取消时，回合要以中止收口，而不是再发一次请求。
                    signal.ThrowIfCancellationRequested();

                    if (action is not RetryRequestErrorAction)
                    {
                        throw new LlmError(failure.Message, failure.Code, failure);
                    }

                    continue;
                }

                var message = Messages.CreateAssistantMessage(
                    live.Blocks(),
                    request.Options.Provider,
                    request.Options.Model,
                    live.ReplayState);

                live.Settle(
                    AssistantSettlement.Message,
                    () => Session.Append(new AssistantMessageEvent(
                        turn,
                        step,
                        message,
                        live.Stream,
                        live.Usage)
                    {
                        SurfaceOp = SurfaceOp.Append,
                    }).Seq);

                // 撞上限是**黏**的：它不许被后面正常走完的步降级，所以它是这一步自己的终局。
                if (live.Finish is MaxTokensFinish)
                {
                    return new MaxTokensTurnEnd();
                }

                var toolCalls = message.Content.OfType<ToolCallBlock>().ToArray();
                if (toolCalls.Length == 0)
                {
                    return new CompletedTurnEnd();
                }

                // 有调用就**必须**派发：不派发会让这一步既没有终局也没有新内容，驱动器于是原地打转。
                var concluded = await DispatchToolCallsAsync(turn, step, toolCalls, signal)
                    .ConfigureAwait(false);
                return concluded ? new CompletedTurnEnd() : null;
            }
            catch
            {
                // 一条持久事件都没提交（或者提交被拒）时，订阅方靠这一帧收口。
                if (!live.Ended)
                {
                    live.Abandon();
                }

                throw;
            }
        }
    }

    /// <summary>失败型的结束原因里那份结构化事实；正常结束时为 <see langword="null"/>。</summary>
    /// <param name="finish">这次尝试的结束原因。</param>
    /// <returns>失败事实；<c>stop</c>／<c>tool-calls</c>／<c>max-tokens</c> 时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>"失败"与"撞上限"是两件事，不能都走瀑布。</b> 撞上限会让模型把话说完，重发一次只会
    /// 再撞一次；而被中止／出错的那一次重发是有意义的。
    /// </remarks>
    private static LlmFailure? FinishFailureOf(FinishReason finish) => finish switch
    {
        ErrorFinish error => error.Failure,
        AbortedFinish aborted => aborted.Failure,
        _ => null,
    };

    /// <summary>把"被打断的那一段可见前缀"定型成一条助手消息，没有前缀时退成一次尝试。</summary>
    /// <param name="live">这次尝试。</param>
    /// <param name="turn">回合号。</param>
    /// <param name="step">步号。</param>
    /// <param name="options">这一趟的请求（取 provider／model）。</param>
    /// <remarks>
    /// <b>退化的条件是"前缀为空"，不是"文本为空"。</b> 只收到一个工具调用的参数片段时，
    /// 前缀里已经有一个（未完成的）工具调用块——那时候写一条消息是对的：它记录了模型本来
    /// 要干什么。反过来，一条纯 <c>assistant/message</c> 的空消息会让派生历史里多出一个空回合。
    /// </remarks>
    private void SettleInterrupted(
        AssistantStreamAttempt live,
        long turn,
        long step,
        GenerateOptions options)
    {
        var content = live.InterruptedBlocks();
        if (content.Count == 0)
        {
            SettleAttempt(live, turn, step);
            return;
        }

        live.Settle(
            AssistantSettlement.Message,
            () => Session.Append(new AssistantMessageEvent(
                turn,
                step,
                Messages.CreateAssistantMessage(
                    content,
                    options.Provider,
                    options.Model,
                    live.ReplayState),
                live.Stream,
                live.Usage)
            {
                SurfaceOp = SurfaceOp.Append,
                Interrupted = true,
            }).Seq);
    }

    /// <summary>结算成"这次尝试没留下可见消息"（上游 <c>assistant/attempt</c>）。</summary>
    /// <param name="live">这次尝试。</param>
    /// <param name="turn">回合号。</param>
    /// <param name="step">步号。</param>
    private void SettleAttempt(AssistantStreamAttempt live, long turn, long step) =>
        live.Settle(
            AssistantSettlement.Attempt,
            () => Session.Append(new AssistantAttemptEvent(turn, step, live.Stream)).Seq);

    /// <summary>把这一步的调用交给调度器，并把它们产生的上下文排进下一步。</summary>
    /// <param name="turn">回合号。</param>
    /// <param name="step">步号。</param>
    /// <param name="toolCalls">模型给的调用，按模型顺序。</param>
    /// <param name="signal">这一步的控制信号。</param>
    /// <returns>这批调用里有没有一条要求结束回合。</returns>
    /// <exception cref="InvalidOperationException">没有装载工具运行时。</exception>
    /// <remarks>
    /// <para>
    /// <b>接缝从上下文里取，缺了就抛。</b> 上游是 <c>ctx.tools</c>（硬依赖），而"模型要跑工具、
    /// 但这个进程没装工具运行时"是真的装配错误——降级成"当作没有调用"会让这一步静默失去全部
    /// 副作用（<c>C325</c> 同族的第二半）。
    /// </para>
    /// <para>
    /// <b>取消要桥一次。</b> 相位上的取消是 <see cref="CancellationTokenSource"/>，而工具侧收的是
    /// 带"为什么"的 <see cref="AbortSignal"/>；桥接信号在相位取消时立刻中止，理由是一条
    /// <see cref="OperationCanceledException"/>。注册**必须**摘掉（<c>using</c>）：它是强引用，
    /// 一次会话里几千次工具调用就是几千个永不摘下的回调。
    /// </para>
    /// </remarks>
    private async Task<bool> DispatchToolCallsAsync(
        long turn,
        long step,
        IReadOnlyList<ToolCallBlock> toolCalls,
        CancellationToken signal)
    {
        var seam = _loopCtx.Get<IToolSchedulerSeam>(ToolRuntime.SchedulerServiceName)
            ?? throw new InvalidOperationException(
                $"agent \"{Id.Value}\": tool calls require the tools service; load the tools plugin first");

        var controller = new AbortController();
        using var registration = signal.Register(
            static state => ((AbortController)state!).Abort(new OperationCanceledException()),
            controller);

        var scheduler = new ToolCallScheduler(seam, Session, this, () => Config.MaxParallelToolCalls);
        return await scheduler.ExecuteAsync(
            turn,
            step,
            toolCalls,
            controller.Signal,
            context => Inbox.Splice(InboxTarget.NextStep, Inbox.NextStep.Count, 0, [context]))
            .ConfigureAwait(false);
    }

    /// <summary>建出这一步要发的那次请求（上游 <c>step()</c> 的前半段）。</summary>
    /// <param name="turn">回合号。</param>
    /// <param name="step">步号。</param>
    /// <param name="signal">这一回合的控制信号。</param>
    /// <param name="assembly">这一步装配好的提示词。</param>
    /// <param name="enter">这一步进入的决定。</param>
    /// <param name="firstAttempt">这是不是这一步的第一次尝试。</param>
    /// <returns>建好的请求。</returns>
    /// <remarks>
    /// <para>
    /// <b>上游那个顺序不能改：准备 → 刷新上下文 → 提交提示词 → 提交用户消息 → 建请求。</b>
    /// 每一段之间都有一次信号检查，而"检查在哪"就是可观测的边界。
    /// </para>
    /// <para>
    /// <b>提示词与用户消息的提交都在第一次尝试里。</b> 上游那个 <c>firstAttempt</c>
    /// 标志管着两件事：<c>system/message</c> 与 <c>user/message</c> 都只提交一次
    /// （重试时**不**重提），而请求每次都重建。
    /// </para>
    /// <para>
    /// <b>运行时上下文提交的位置是"历史尾部"，不是"消息前面"。</b> 上游那两段：
    /// 第一次尝试时把这一趟的消息（含运行时上下文那条）依次提交，
    /// 然后**如果上下文还没被提交过**，再单独提交一条。
    /// 于是上下文落在历史尾部，而不是插在用户消息之前。
    /// </para>
    /// </remarks>
    private async Task<BuiltRequest> BuildStepRequestAsync(
        long turn,
        long step,
        CancellationToken signal,
        PromptAssembly assembly,
        EnterPreStep enter,
        bool firstAttempt)
    {
        var prepared = await PrepareRequestAsync(turn, step, signal).ConfigureAwait(false);

        // 上游：`refreshContext` 再取一次当前上下文，然后重新投影。
        // 为什么是"再取一次"：装配是**步开始时**的事，而这中间过了瀑布（可能改了提示词），
        // 所以上下文要重新物化一次。
        var current = SystemPrompt.RefreshContext(assembly, AssembleContextFor(signal));
        var sections = PromptRender.RenderContextSections(current);
        var context = _runtimeContext.Project(PromptRender.JoinContextSections(sections), sections);
        signal.ThrowIfCancellationRequested();

        // ⚠️ `firstAttempt && …` 那个前半句是"重试不许换序列"。上游写的是
        // `firstAttempt && decision.startsRequestSeries === true`：重试沿用同一条序列，
        // 否则日志里会出现两个"序列开始"，而第二次的那个头其实什么都没变。
        var startsRequestSeries = firstAttempt && enter.StartsRequestSeries == true;
        var commits = _systemPromptProjection.Project(
            PromptRender.RenderPrompt(assembly),
            new SystemPromptDecisionInput(
                InHistory: prepared.PreparedCall?.SystemPromptUpdate == SystemPromptUpdate.InHistory,
                StartsSeries: startsRequestSeries
                    || _requestSurfaceGeneration != Session.Surface.ContentGeneration
                    || (prepared.PreparedCall?.ToolUpdate is null && ToolsChanged(current.Tools))));

        foreach (var commit in commits)
        {
            Session.Append(new SystemMessageEvent(
                turn,
                step,
                commit.Message)
            {
                SurfaceOp = commit.SurfaceOp,
                SourceEventSeqs = commit.SourceEventSeqs,
            });
        }

        // 用户消息只在第一次尝试提交；重试不重提（上游那个 `firstAttempt` 标志管着这一格）。
        var contextAdmitted = false;
        if (firstAttempt)
        {
            foreach (var message in enter.Messages)
            {
                if (message.Source.Kind == RuntimeContextMessageSource.KindValue)
                {
                    if (context is not null && !contextAdmitted)
                    {
                        Session.Append(new UserMessageEvent(context)
                        {
                            SurfaceOp = SurfaceOp.Append,
                        });
                        contextAdmitted = true;
                    }
                }
                else
                {
                    Session.Append(new UserMessageEvent(message)
                    {
                        SurfaceOp = SurfaceOp.Append,
                    });
                }
            }
        }

        // ⚠️ 这一条**不在** `firstAttempt` 里面，而且 `contextAdmitted` 每次尝试都从
        // `false` 重新开始——于是重试会把运行时上下文**再**提交一条。上游逐字如此
        // （`let contextAdmitted = false` 是循环体内的局部量）：重试意味着模型的视野要按
        // 当时的事实重来一遍，而那一步之前的上下文已经进历史了。照抄，不"顺手修好"。
        if (context is not null && !contextAdmitted)
        {
            Session.Append(new UserMessageEvent(context)
            {
                SurfaceOp = SurfaceOp.Append,
            });
        }

        var request = BuildRequest(
            prepared.Config,
            prepared.PreparedCall,
            current.Tools,
            (turn, step),
            startsRequestSeries,
            signal);

        return new BuiltRequest
        {
            Options = request,
            PreparedCall = prepared.PreparedCall,
        };
    }

    /// <summary>装配出来的工具表与已记的那个头是不是不一样。</summary>
    /// <param name="tools">装配出来的工具声明。</param>
    /// <returns>不一样则为真。</returns>
    /// <remarks>
    /// <b>没有已记的头时是"没变"。</b> 上游那句是 <c>if (baseline === undefined) return false</c>——
    /// 因为"还没有头"意味着这次请求会**记**一个头，那已经是"变了"，
    /// 而那个"变了"由头本身承担，不该在这里再算一遍。
    /// </remarks>
    private bool ToolsChanged(IReadOnlyList<ToolSchema> tools)
    {
        var baseline = Session.RequestHeader();
        if (baseline is null)
        {
            return false;
        }

        return !SessionRequestHeader.HeaderEquals(
            baseline,
            SessionRequestHeader.CanonicalHeader(new EpochHeader
            {
                Config = baseline.Config,
                AdapterDefaults = baseline.AdapterDefaults,
                Tools = tools.Count > 0 ? tools : null,
            }));
    }

    /// <summary>提议一步：领到的消息送进前步瀑布，听众可以否决或改写。</summary>
    /// <param name="turn">回合号。</param>
    /// <param name="step">步号。</param>
    /// <param name="claimed">这一步领到的消息。</param>
    /// <param name="signal">这一回合的控制信号。</param>
    /// <returns>决定与这一步装配好的提示词。</returns>
    /// <remarks>
    /// <para>
    /// <b>装配在瀑布**之前**，而运行时上下文在瀑布**之内**。</b> 上游那个 <c>preStep</c>
    /// 是这个顺序：先 <c>assemble</c> 出提示词，再进 <c>agent/pre-step</c> 瀑布，
    /// 而瀑布的**最内层**行为才把运行时上下文并进消息（<c>[...claimed, context]</c>）。
    /// </para>
    /// <para>
    /// <b>为什么上下文要留在最内层。</b> 因为那是"没人改就照原样进入"的默认路径：
    /// 一个监听器否决了这一步，那个上下文就**不该**被投进会话；
    /// 一个监听器整批换掉了消息，那个上下文也不该再出现一次。
    /// 提前并进去的话，"被否决的那一步"会先把上下文写进日志。
    /// </para>
    /// <para>
    /// <b>上下文并进的是"这一步要送进模型的消息"，而它自己还要单独落一次日志。</b>
    /// 上游那两件事在两个地方做：消息侧并进去（<c>decision.messages</c>），
    /// 持久侧由 <c>step()</c> 里的 <c>session.append('user/message', context)</c> 落。
    /// 本仓把"并进去"留在这一格，把"落盘"留给 <c>step()</c> 那半边（§237）。
    /// </para>
    /// </remarks>
    private async Task<PreparedStep> DecideStepAsync(
        long turn,
        long step,
        IReadOnlyList<UserMessage> claimed,
        CancellationToken signal)
    {
        var assembly = SystemPrompt.Assemble(AssembleContextFor(signal));

        var decision = await _dispatch.PreStepAsync(
            turn,
            step,
            claimed,
            signal,
            () =>
            {
                var sections = PromptRender.RenderContextSections(assembly);
                var context = _runtimeContext.Project(
                    PromptRender.JoinContextSections(sections),
                    sections);
                return Task.FromResult<PreStepDecision>(
                    new EnterPreStep(context is null ? claimed : [.. claimed, context]));
            }).ConfigureAwait(false);

        signal.ThrowIfCancellationRequested();

        return decision is RejectPreStep
            ? new PreparedStep(assembly)
            : new PreparedStep(assembly, (EnterPreStep)decision);
    }

    /// <summary>装配上下文：把"是谁在问"和"这次能不能停"交给提示词装配器。</summary>
    /// <param name="signal">这一回合的控制信号。</param>
    /// <returns>装配上下文。</returns>
    /// <remarks>
    /// <b>它带上作用域与信号。</b> 上游那个 <c>assembleContextFor(this, signal)</c>
    /// 就是这两件事：作用域让装配器看见这个代理的分区与工具，信号让装配器能知道
    /// "这次装配该不该继续"。
    /// </remarks>
    private AssembleContext AssembleContextFor(CancellationToken signal) =>
        new()
        {
            Scope = _scope.Key,
            Signal = signal,
            Agent = this,
        };

    /// <summary>解析请求配置，并把它绑到某个精确适配器上。</summary>
    /// <param name="turn">回合号。</param>
    /// <param name="step">步号。</param>
    /// <param name="signal">这一回合的控制信号。</param>
    /// <returns>最终配置与（可能没有的）已绑定调用。</returns>
    /// <exception cref="InvalidOperationException">提议的配置既没有 provider 也没有 model。</exception>
    /// <remarks>
    /// <para>
    /// <b>顺序是契约。</b> 上游那三段：先算种子 → 进 <c>agent/request</c> 瀑布 →
    /// 绑适配器。三段各有一次信号检查，而"检查"的位置就是可观测的边界。
    /// </para>
    /// <para>
    /// <b>只有 <c>NO_ADAPTER</c> 被放过。</b> 中间件可以替一条没注册的路由服务
    /// （<c>llm/stream</c> 监听器能短路消费它），于是"没注册"不该把整步判死——
    /// 驱动器改用提议本身当配置，让那次 dispatch 去短路。
    /// 但**别的原因**（中间件自己抛的、凭据无效的）照旧往上抛：
    /// 上游那句话是 <c>if (!(error instanceof LlmError) || error.code !== 'NO_ADAPTER') throw error</c>。
    /// </para>
    /// <para>
    /// <b>"没有 provider/model"是它自己的错，不是监听器的错。</b> 一个连 provider 都没设的代理
    /// 发了请求 ⇒ 那条请求一定发不出去 ⇒ 报一句清楚的错，而不是"NO_ADAPTER"。
    /// 上游那条判据（<c>contract-regressions.spec.ts:440</c>）就是这么说的。
    /// </para>
    /// </remarks>
    private async Task<PreparedRequest> PrepareRequestAsync(
        long turn,
        long step,
        CancellationToken signal)
    {
        var route = new LlmCallConfig
        {
            Provider = Options.Provider ?? string.Empty,
            Model = Options.Model ?? string.Empty,
        };

        var seed = RequestProposal.Resolve(
            Session.RequestHeader(),
            _requestHeaderLogged,
            route,
            Options.ReasoningEffort,
            Options.MaxTokens);

        var proposed = await _dispatch.RequestAsync(turn, step, signal, () => Task.FromResult(seed))
            .ConfigureAwait(false);
        signal.ThrowIfCancellationRequested();

        if (string.IsNullOrEmpty(proposed.Provider) || string.IsNullOrEmpty(proposed.Model))
        {
            throw new InvalidOperationException(
                $"agent \"{Id.Value}\" has no provider/model: set AgentOptions.provider and AgentOptions.model or supply both via the agent/request waterfall");
        }

        PreparedLlmCall? preparedCall = null;
        try
        {
            preparedCall = await Llm.PrepareCallAsync(proposed, signal).ConfigureAwait(false);
        }
        catch (LlmError error) when (error.Code == ILlmCallSource.NoAdapterCode)
        {
            // 中间件可能服务一条没注册的路由；终局派发仍然需要一个适配器，
            // 于是这里用提议本身当配置，让那次 dispatch 去短路。
        }

        signal.ThrowIfCancellationRequested();
        return new PreparedRequest
        {
            Config = preparedCall?.Config ?? proposed,
            PreparedCall = preparedCall,
        };
    }

    /// <summary>记下这次请求的头、上下文与工具变更，然后把请求本身派生出来。</summary>
    /// <param name="config">适配器物化之后的最终配置。</param>
    /// <param name="preparedCall">已绑定的调用（可缺席）。</param>
    /// <param name="tools">装配出来的工具声明（规范顺序）。</param>
    /// <param name="position">这次请求的位置（回合号与步号）。</param>
    /// <param name="startsRequestSeries">这次请求是否开始一段新的请求序列。</param>
    /// <param name="signal">这一回合的控制信号。</param>
    /// <returns>派生好的请求。</returns>
    /// <remarks>
    /// <para>
    /// <b>头的四种理由是互斥的，顺序是契约。</b> 上游那三支：
    /// 没记过 ⇒ <c>initial</c>（有旧头时是 <c>resume</c>）；
    /// 记过但头变了 ⇒ <c>change</c>；头没变但要开新序列 ⇒ <c>series</c>。
    /// 写成三条独立的 <c>if</c> 会让"头变了**而且**要开新序列"落成 <c>change</c>
    /// ——而上游那支是把两件事**都**记下来的（<c>reason: 'change'</c> ＋
    /// <c>startsSeries: true</c>）。少记 <c>startsSeries</c> 的症状是：
    /// 日志里少一个"序列开始"的标记，于是表面不换代、下一步的提示词接着上一段追加。
    /// </para>
    /// <para>
    /// <b>工具增删要挂在头序号上，而**移除**那条不挂。</b> 上游：新增带
    /// <c>headerSeq</c>（它说的是"新头里的哪一条"），移除不带（它说的是"旧头里少的那一条"）。
    /// </para>
    /// <para>
    /// <b>请求上下文逐字段比，只在变了的时候记。</b> 四个字段（provider、model、
    /// 上下文窗口、提示词更新路由）任一不同就记一条 <c>request/context</c>。
    /// </para>
    /// </remarks>
    private GenerateOptions BuildRequest(
        LlmCallConfig config,
        PreparedLlmCall? preparedCall,
        IReadOnlyList<ToolSchema> tools,
        (long Turn, long Step) position,
        bool startsRequestSeries,
        CancellationToken signal)
    {
        var header = SessionRequestHeader.CanonicalHeader(new EpochHeader
        {
            Config = config,
            AdapterDefaults = preparedCall?.AdapterDefaults,
            Tools = tools.Count > 0 ? tools : null,
        });

        var baseline = Session.RequestHeader();
        var surfaceGeneration = Session.Surface.ContentGeneration;
        var startsSeries = startsRequestSeries || _requestSurfaceGeneration != surfaceGeneration;

        SessionSeq? headerSeq = null;
        if (!_requestHeaderLogged)
        {
            // 第一个请求头之前的那次压缩，也必须标出一段新序列。
            headerSeq = Session.Append(new RequestHeaderEvent(
                header,
                baseline is null ? RequestHeaderReason.Initial : RequestHeaderReason.Resume,
                startsSeries)).Seq;
            _requestHeaderLogged = true;
        }
        else if (baseline is null || !SessionRequestHeader.HeaderEquals(baseline, header))
        {
            headerSeq = Session.Append(new RequestHeaderEvent(
                header,
                RequestHeaderReason.Change,
                startsSeries)).Seq;
        }
        else if (startsSeries)
        {
            Session.Append(new RequestHeaderEvent(
                header,
                RequestHeaderReason.Series));
        }

        if (baseline is not null && headerSeq is { } seq)
        {
            LogToolChanges(baseline, tools, position, seq);
        }

        _requestSurfaceGeneration = surfaceGeneration;

        var contextWindow = preparedCall?.Context?.ContextWindow;
        var systemPromptUpdate = preparedCall?.SystemPromptUpdate;
        var requestContext = new RequestContext(
            config.Provider,
            config.Model,
            contextWindow,
            systemPromptUpdate);

        var previousContext = Session.RequestContext();
        if (previousContext is null
            || previousContext.Provider != requestContext.Provider
            || previousContext.Model != requestContext.Model
            || previousContext.ContextWindow != requestContext.ContextWindow
            || previousContext.SystemPromptUpdate != requestContext.SystemPromptUpdate)
        {
            Session.Append(new RequestContextEvent(requestContext));
        }

        signal.ThrowIfCancellationRequested();

        var boundaryMessages = Session.DeriveMessages();
        foreach (var message in boundaryMessages)
        {
            if (_frozenMessages.Add(message))
            {
                // 已经冻结过的不再动：一个被替换掉的历史消息不该因为重发而再冻结一次。
            }
        }

        var request = new GenerateOptions
        {
            Provider = config.Provider,
            Model = config.Model,
            ReasoningEffort = config.ReasoningEffort,
            Temperature = config.Temperature,
            MaxTokens = config.MaxTokens,
            Stop = config.Stop,
            Messages = boundaryMessages,
            Tools = header.Tools,
            ToolHistory = Session.ToolHistory(),
            SessionId = Session.Id.Value,
            Signal = signal,
        };

        return AgentLoopRequests.Mark(request);
    }

    /// <summary>把工具表的增删记成一条开发者角色消息。</summary>
    /// <param name="baseline">上一次记下的头。</param>
    /// <param name="tools">这一次的工具声明。</param>
    /// <param name="position">这次请求的位置。</param>
    /// <param name="headerSeq">新头的序号（新增那条挂它）。</param>
    private void LogToolChanges(
        EpochHeader baseline,
        IReadOnlyList<ToolSchema> tools,
        (long Turn, long Step) position,
        SessionSeq headerSeq)
    {
        var previousNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tool in baseline.Tools ?? [])
        {
            previousNames.Add(tool.Name);
        }

        var currentNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tool in tools)
        {
            currentNames.Add(tool.Name);
        }

        var additions = new List<ContentBlock>();
        foreach (var tool in tools)
        {
            if (!previousNames.Contains(tool.Name))
            {
                additions.Add(new ToolAdditionBlock(tool.Name));
            }
        }

        var removals = new List<ContentBlock>();
        foreach (var tool in baseline.Tools ?? [])
        {
            if (!currentNames.Contains(tool.Name))
            {
                removals.Add(new ToolRemovalBlock(tool.Name));
            }
        }

        if (additions.Count == 0 && removals.Count == 0)
        {
            return;
        }

        var blocks = new List<ContentBlock>(additions.Count + removals.Count);
        blocks.AddRange(additions);
        blocks.AddRange(removals);

        Session.Append(new DeveloperMessageEvent(
            position.Turn,
            position.Step,
            Messages.CreateDeveloperMessage(blocks, new ToolRegistryMessageSource()),
            additions.Count > 0 ? headerSeq : null)
        {
            SurfaceOp = SurfaceOp.Append,
        });
    }

    /// <summary>报一次失败，然后把它原样抛出去（驱动器边界会收住它）。</summary>
    /// <param name="turn">失败浮现在哪一回合。</param>
    /// <param name="step">失败浮现在哪一步。</param>
    /// <param name="error">失败。</param>
    /// <exception cref="InvalidOperationException">永远抛。</exception>
    private void ThrowError(long turn, long step, Exception error)
    {
        _dispatch.EmitError(turn, step, error);
        throw error;
    }

    /// <summary>提交一个相位，并发布它对外可见的状态迁移。</summary>
    /// <param name="next">下一个相位。</param>
    /// <remarks>
    /// <b>只有状态真的变了才发通知。</b> 上游比的是"对外可见的状态"（idle／running），
    /// 不是相位本身：维护相位对外仍然是 idle，所以进维护**不发** <c>agent/status</c>。
    /// </remarks>
    private void SetPhase(AgentPhase next)
    {
        var previousStatus = Status;
        _phase = next;
        var status = Status;
        if (status != previousStatus)
        {
            _dispatch.EmitStatus(status);
        }
    }

    /// <summary>中止一个相位自己拥有的信号，并记下原因。</summary>
    /// <param name="phase">相位。</param>
    /// <param name="cause">调用方给的取消原因。</param>
    /// <remarks>
    /// <b>先到的原因赢。</b> 同一段活跃期间第二次取消不改变日志里那个原因——
    /// 上游那句话是 <c>signal.reason</c> 只写一次的效果，本仓靠"只写一次"实现它。
    /// </remarks>
    private static void Abort(AgentPhase phase, AgentCancelCause cause)
    {
        if (phase.AbortCause is not null)
        {
            return;
        }

        phase.AbortCause = cause;
        if (phase is RunningAgentPhase running)
        {
            running.Abort.Cancel();
        }
        else if (phase is MaintenanceAgentPhase maintenance)
        {
            maintenance.Abort.Cancel();
        }
    }

    /// <summary>把任意异常压成一行文本（上游 <c>errorChain</c>）。</summary>
    /// <param name="error">异常。</param>
    /// <returns>文本。</returns>
    private static string ErrorChain(Exception error) =>
        error is AggregateException aggregate
            ? string.Join(" -> ", aggregate.InnerExceptions.Select(ErrorChain))
            : error.Message;

    /// <summary>读投影里的上一个回合号。</summary>
    /// <param name="projections">投影注册表。</param>
    /// <param name="session">会话。</param>
    /// <returns>上一个回合号；没有投影状态时是 <c>0</c>。</returns>
    private static long LastTurnOf(SessionProjectionRegistry projections, Session session)
    {
        if (!projections.TryGetState(session, TurnBoundaryProjectionUnit.ProjectionKey, out var state)
            || state is not JsonObject map
            || map[TurnBoundaryProjectionUnit.LastTurn] is not JsonValue value
            || !value.TryGetValue<long>(out var lastTurn))
        {
            return 0;
        }

        return lastTurn;
    }
}
