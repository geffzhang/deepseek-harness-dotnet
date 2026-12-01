namespace Dsh.Acp;

using Dsh.Session;

/// <summary>
/// 一条 ACP prompt 从准入到结算的**同步状态骨架**（不含异步队列与通知）。
/// </summary>
/// <remarks>
/// 把已经落地的零件按上游顺序接起来：槽 → 入队 → 回合认领 → 错误归因 →
/// 取消 → 完成门 → 结算。这里刻意不碰 agent、连接与输出队列，判的是
/// **组合后的语义**：取消之后迟到的失败不能改写 cancelled，
/// 别的回合的 end 不能串到当前 prompt 上，结算只发生一次。
/// </remarks>
public sealed class AcpPromptLifecycle
{
    private readonly AcpPromptSlot _slot = new();
    private AcpPromptSlot.Lease? _lease;
    private AcpSettlementOutcome? _settlement;

    /// <summary>当前 prompt 认领的回合。</summary>
    public AcpTurnCorrelation Turns { get; private set; } = new();

    /// <summary>归给当前 prompt 的 agent 错误。</summary>
    public AcpAgentErrorState AgentErrors { get; private set; } = new();

    /// <summary>归给当前 prompt 的 assistant 输出失败。</summary>
    public AcpOutputErrorState OutputErrors { get; private set; } = new();

    /// <summary>消息是否已经真正入队。</summary>
    public bool MessageQueued { get; private set; }

    /// <summary>是否收到显式取消（含 JSON-RPC 请求取消）。</summary>
    public bool CancellationRequested { get; private set; }

    /// <summary>准入是否已被 abort。</summary>
    public bool AdmissionAborted { get; private set; }

    /// <summary>首次取消是不是从 idle 发起的。</summary>
    public bool CancelStartedIdle { get; private set; }

    /// <summary>是否已开始结算。</summary>
    public bool SettlementStarted => _settlement is not null;

    /// <summary>占用槽并开始一条新 prompt。</summary>
    /// <exception cref="AcpRequestException">上一条 prompt 还没结算。</exception>
    public void Enter()
    {
        _lease = _slot.Enter();
        Turns = new AcpTurnCorrelation();
        AgentErrors = new AcpAgentErrorState();
        OutputErrors = new AcpOutputErrorState();
        MessageQueued = false;
        CancellationRequested = false;
        AdmissionAborted = false;
        CancelStartedIdle = false;
        _settlement = null;
    }

    /// <summary>消息已被 agent 接收。</summary>
    public void MarkQueued() => MessageQueued = true;

    /// <summary>观察一次 agent 错误。</summary>
    public bool ObserveAgentError(string failure) =>
        AgentErrors.ObserveAgentError(_lease is not null, MessageQueued, failure);

    /// <summary>观察一次输出投递失败。</summary>
    public bool ObserveOutputError(int eventTurn, string failure) =>
        OutputErrors.ObserveFailure(_lease is not null, Turns.Turn, eventTurn, failure);

    /// <summary>观察一次回合结束。</summary>
    public bool ObserveTurnEnd(int eventTurn, TurnEndReason reason) => Turns.OnTurnEnd(eventTurn, reason);

    /// <summary>请求取消；返回该做的动作。</summary>
    public AcpCancelDecision Cancel(bool agentIdle)
    {
        var decision = AcpCancelPolicy.Decide(_lease is not null, MessageQueued, AdmissionAborted, agentIdle);
        CancellationRequested = true;
        AdmissionAborted = true;
        CancelStartedIdle = decision.CancelStartedIdle;
        return decision;
    }

    /// <summary>观察代理状态，看取消是否完成。</summary>
    public bool ObserveAgentStatus(bool statusIdle) =>
        AcpCancelCompletionGate.ShouldComplete(
            _lease is not null, MessageQueued, AdmissionAborted, statusIdle, CancelStartedIdle);

    /// <summary>结算这条 prompt；重复调用返回同一结果，不会重复释放槽。</summary>
    public AcpSettlementOutcome Settle()
    {
        if (_settlement is not null)
        {
            return _settlement;
        }

        _settlement = AcpSettlementPolicy.Decide(
            CancellationRequested, OutputErrors.Error, AgentErrors.Error, Turns.EndReason);
        _lease?.Dispose();
        _lease = null;
        return _settlement;
    }
}
