namespace Dsh.AgentLoop;

using Dsh.Ai;
using Dsh.Session;

/// <summary>
/// 驱动器所处的相位（上游 <c>Phase</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它是可变的抽象记录，不是联合。</b> 上游那个 <c>Phase</c> 是三支字面量联合，但驱动器
/// **在原地改它**：<c>phase.turn = turn</c>、<c>phase.step = step</c>、<c>phase.abort = new
/// AbortController()</c>——值类型联合改不动自己，于是上游那份字面量联合其实只在**构造**时是联合。
/// 本仓照抄那个形状：抽象记录三子类（可空引用类型）＋ 运行时按相位分支。
/// </para>
/// <para>
/// <b>三支是封闭的。</b> 加第四支会在 <c>switch</c> 上立刻红（C# 15 的穷尽性只对
/// <c>switch</c> <b>表达式</b>成立，见本仓 §204 的老坑），而"加一态"在别处不是错。
/// </para>
/// <para>
/// <b>公共面只有四格。</b> <see cref="Kind"/> 是判别字段，<see cref="LastTurn"/> 是"上一个回合号"
/// （恢复出来的代理从它接着数），<see cref="WakeRequested"/> 是"有人敲过门但这一次没送出去"
/// ——三者都跨相位可读，别的（信号、回合号、步号）只在各自的相位里存在。
/// </para>
/// </remarks>
public abstract record AgentPhase
{
    /// <summary>相位的判别字段（上游 <c>kind</c>）。</summary>
    public abstract string Kind { get; }

    /// <summary>上一个回合号；下一个回合从它 +1 开始。</summary>
    public abstract long LastTurn { get; }

    /// <summary>有没有人敲过门、而这一次驱动器没能把它送出去。</summary>
    /// <remarks>
    /// <b>它在基类上，不在每个子类上。</b> 三个子类的差别是"能不能被闩"，而"闩"这一格
    /// 只有运行相位与维护相位有；把它做成抽象属性就得给空闲相位也配一个永远为假的
    /// setter（写进去的东西没人读），做成基类上的普通属性则三个相位共用一份。
    /// </remarks>
    public bool WakeRequested { get; internal set; }

    /// <summary>当前相位的控制信号；空闲相位没有信号（<see langword="null"/>）。</summary>
    public abstract CancellationToken? Signal { get; }

    /// <summary>
    /// 这个相位被中止时记下的原因（<see langword="null"/> 表示没被中止）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>为什么原因住在相位上，而不是信号上。</b> 上游的 <c>AbortController.abort(cause)</c>
    /// 把原因挂在信号上（<c>signal.reason</c>），随 <c>turn/end</c> 落盘。而 .NET 的
    /// <see cref="CancellationToken"/> **不带原因**——原因在
    /// <see cref="CancellationTokenSource"/> 上，而且只有取消方自己知道它。
    /// 于是本仓把原因记在**发起取消的那一侧**（驱动器自己），由它随 <c>turn/end</c> 落盘。
    /// </para>
    /// <para>
    /// <b>同一段活跃期间第二次取消不改变原因。</b> 上游那句注释写的是"先到的原因赢"——
    /// 日志里那个原因是第一个取消给的。本仓靠"只写一次"实现它（见
    /// <see cref="AgentPhase"/> 的使用者）。
    /// </para>
    /// </remarks>
    public AgentCancelCause? AbortCause { get; internal set; }
}

/// <summary>空闲相位：没有驱动器在跑。</summary>
public sealed record IdleAgentPhase : AgentPhase
{
    /// <summary>构造一个空闲相位。</summary>
    /// <param name="lastTurn">上一个回合号。</param>
    public IdleAgentPhase(long lastTurn)
    {
        LastTurn = lastTurn;
    }

    /// <inheritdoc />
    public override string Kind => "idle";

    /// <inheritdoc />
    public override long LastTurn { get; }

    /// <inheritdoc />
    public override CancellationToken? Signal => null;
}

/// <summary>运行相位：驱动器正在跑一个回合。</summary>
public sealed record RunningAgentPhase : AgentPhase
{
    /// <summary>构造一个运行相位。</summary>
    /// <param name="abort">这一轮的控制信号源。</param>
    /// <param name="turn">当前回合号。</param>
    /// <param name="step">当前步号（0 表示还没开步）。</param>
    /// <param name="wakeRequested">有没有人敲过门。</param>
    public RunningAgentPhase(CancellationTokenSource abort, long turn, long step, bool wakeRequested)
    {
        Abort = abort;
        Turn = turn;
        Step = step;
        WakeRequested = wakeRequested;
    }

    /// <summary>这一轮的控制信号源；换回合时整个换掉（新信号源 ⇒ 旧信号源上闩的门失效）。</summary>
    public CancellationTokenSource Abort { get; set; }

    /// <summary>当前回合号。</summary>
    public long Turn { get; set; }

    /// <summary>当前步号（0 表示还没开步）。</summary>
    public long Step { get; set; }

    /// <inheritdoc />
    public override string Kind => "running";

    /// <inheritdoc />
    public override long LastTurn => Turn;

    /// <inheritdoc />
    public override CancellationToken? Signal => Abort.Token;
}

/// <summary>维护相位：跑着一次非回合的维护任务。</summary>
public sealed record MaintenanceAgentPhase : AgentPhase
{
    /// <summary>构造一个维护相位。</summary>
    /// <param name="abort">维护任务的控制信号源。</param>
    /// <param name="lastTurn">上一个回合号。</param>
    /// <param name="wakeRequested">有没有人敲过门。</param>
    public MaintenanceAgentPhase(CancellationTokenSource abort, long lastTurn, bool wakeRequested)
    {
        Abort = abort;
        LastTurn = lastTurn;
        WakeRequested = wakeRequested;
    }

    /// <summary>维护任务的控制信号源。</summary>
    public CancellationTokenSource Abort { get; }

    /// <inheritdoc />
    public override string Kind => "maintenance";

    /// <inheritdoc />
    public override long LastTurn { get; }

    /// <inheritdoc />
    public override CancellationToken? Signal => Abort.Token;
}
