namespace Dsh.AgentLoop;

using System.Text.Json.Nodes;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Scope;
using Dsh.Session;
using Dsh.Session.Projection;

/// <summary>
/// 驱动器的一步：**跑一步**（上游 <c>ReactLoopAgent.step</c> 的调用点）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它是"模型调用＋工具执行"那半边的事，驱动器自己只管边界。</b> 驱动器负责
/// <c>turn/start</c>／<c>step/start</c>／<c>step/end</c>／<c>turn/end</c> 四条边界与
/// 回合原因；模型调用、工具执行、提示词提交那些是这一步的活。
/// </para>
/// <para>
/// <b>返回 <see langword="null"/> 表示"还没有终局，还要继续"。</b> 上游有三种非空终局：
/// completed（走完了）、max-tokens（撞了输出上限）、blocked（被策略拦住）。
/// 驱动器把 completed 与 max-tokens 记成回合原因，blocked 由驱动器自己判（它在前步就拒了）。
/// </para>
/// </remarks>
public interface IAgentTurnRunner
{
    /// <summary>跑一步。</summary>
    /// <param name="turn">回合号。</param>
    /// <param name="step">步号。</param>
    /// <param name="signal">这一回合的控制信号。</param>
    /// <param name="messages">这一趟要送进模型的消息。</param>
    /// <returns>这一步的终局；<see langword="null"/> 表示"没有终局，还要继续"。</returns>
    Task<TurnEndReason?> RunStepAsync(
        long turn,
        long step,
        CancellationToken signal,
        IReadOnlyList<UserMessage> messages);
}

/// <summary>
/// 默认驱动器：把一个会话推过回合与步的边界（上游 <c>ReactLoopAgent</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一片只落"边界"那半边。</b> 上游那个类 705 行里有两半：相位机＋驱动道
/// （<c>status</c>／<c>setPhase</c>／五个入站入口／<c>runMaintenance</c>／<c>wakeDriver</c>／
/// <c>whenIdle</c>／<c>kick</c>）与回合本体（<c>turn</c>／<c>step</c>／
/// <c>prepareRequest</c>／<c>buildRequest</c>）。这一片落前半边与 <c>turn</c> 的边界部分，
/// 模型调用那半边（<c>step</c>）经 <see cref="IAgentTurnRunner"/> 这道缝接进来——
/// 缝上只有"跑一步"这一件事，所以接上它不需要知道任何模型的细节。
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

    /// <summary>构造一个驱动器。</summary>
    /// <param name="loopCtx">循环所在的上下文（服务与通知都从它拿）。</param>
    /// <param name="id">会话身份。</param>
    /// <param name="options">代理选项。</param>
    /// <param name="session">它驱动的会话。</param>
    /// <param name="projections">投影注册表（读 <c>inbox</c> 与 <c>turnBoundary</c> 单元）。</param>
    /// <param name="runner">跑一步的那道缝。</param>
    /// <exception cref="ArgumentNullException">任一参数为 <see langword="null"/>。</exception>
    public ReactLoopAgent(
        Context loopCtx,
        SessionId id,
        AgentOptions options,
        Session session,
        SessionProjectionRegistry projections,
        IAgentTurnRunner runner)
    {
        ArgumentNullException.ThrowIfNull(loopCtx);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(projections);
        ArgumentNullException.ThrowIfNull(runner);

        _loopCtx = loopCtx;
        Id = id;
        Options = options;
        Session = session;
        Runner = runner;
        _dispatch = AgentEvents.For(loopCtx, this);
        _scope = Scope.Mint(loopCtx, this);
        Inbox = new ReactLoopInbox(projections, session, new AgentEventDispatch(_scope.Ctx));

        // 上游从 `turnBoundary` 投影里读出上一个回合号，于是恢复出来的代理接着数，
        // 而不是从 1 重来（`lastTurn ?? 0`）。
        _phase = new IdleAgentPhase(LastTurnOf(projections, session));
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

    /// <summary>跑一步的那道缝。</summary>
    public IAgentTurnRunner Runner { get; }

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

                var decision = await DecideStepAsync(turn, step, claimed, signal).ConfigureAwait(false);

                // ⚠️ 瀑布之后还要查一次信号。上游 `preStep` 末尾就是这么写的：
                // `signal.throwIfAborted()` 落在 `decision.kind === 'reject'` **之前**。
                // 没有这一次检查，"中止"与"被策略拦住"就分不清了——前步监听器一边否决
                // 一边把回合取消时，回合会以 blocked 收口，而**中止**的那一格被吞掉。
                signal.ThrowIfCancellationRequested();

                if (decision is RejectPreStep)
                {
                    turnEnds = new BlockedTurnEnd();
                    return false;
                }

                var messages = ((EnterPreStep)decision).Messages;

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
                    var stepEnd = await Runner.RunStepAsync(turn, step, signal, messages)
                        .ConfigureAwait(false);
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

    /// <summary>提议一步：领到的消息送进前步瀑布，听众可以否决或改写。</summary>
    /// <param name="turn">回合号。</param>
    /// <param name="step">步号。</param>
    /// <param name="claimed">这一步领到的消息。</param>
    /// <param name="signal">这一回合的控制信号。</param>
    /// <returns>决定。</returns>
    private Task<PreStepDecision> DecideStepAsync(
        long turn,
        long step,
        IReadOnlyList<UserMessage> claimed,
        CancellationToken signal) =>
        _dispatch.PreStepAsync(turn, step, claimed, signal, () =>
            Task.FromResult<PreStepDecision>(new EnterPreStep(claimed)));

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
