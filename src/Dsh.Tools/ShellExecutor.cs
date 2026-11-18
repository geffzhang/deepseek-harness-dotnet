namespace Dsh.Tools;

using Dsh.Cordis;
using Dsh.Sandbox;
using Dsh.Session;

/// <summary>
/// <c>ctx.shell</c> 能力的服务接缝（上游 <c>dsh-shell</c> 的 <c>ShellExecutor</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这是「前台命令 ＋ 后台进程句柄」的一条统一入口。</b> 作业 id／归属／轮询／通知
/// 都归 <c>dsh-jobs</c>，本层只暴露进程句柄——这样执行器不必知道会话。
/// </para>
/// <para>
/// <b>「前台」是调用方等什么决定的，不是 spawn 决定的。</b> 等
/// <see cref="IShellExecution.ResultAsync"/> 就是前台跑；留着句柄就是后台跑。
/// 只等一会儿的调用方用 <see cref="ShellExpiryPolicy.None"/> 跑并自己限时，
/// 句柄在它停止等待后仍然有效。
/// </para>
/// <para>
/// 实现必须遵守：
/// <list type="bullet">
/// <item><see cref="IShellExecution.ResultAsync"/> <b>只为基础设施故障拒绝</b>；
/// 非零退出／超时杀／中止杀都以「有描述的结果」返回（<c>TimedOut</c>／<c>Aborted</c> 取第一因）。</item>
/// <item>句柄在准备完成后发布；<c>Done</c> 在进程关闭时结算、**永不拒绝**。</item>
/// <item><see cref="ShellExpiryPolicy.None"/> 不设截止时间；<see cref="ShellExpiryPolicy.Kill"/> 到期杀。</item>
/// </list>
/// </para>
/// </remarks>
public abstract class ShellExecutor
{
    /// <summary>注册到上下文时用的服务名（上游 <c>super(ctx, 'shell')</c>）。</summary>
    public const string ServiceName = "shell";

    /// <summary>本执行器默认施加的沙箱模式；不沙箱时为 <see langword="null"/>。</summary>
    /// <remarks>
    /// <b>默认是 <see langword="null"/> 而不是「随便挑一个」。</b> 基类不知情就不该假装
    /// 有沙箱——上层会把「没限制」当成「限制了」。
    /// </remarks>
    public virtual SandboxMode? SandboxMode => null;

    /// <summary>在执行前把实现自己的默认值与上限施加到请求上。</summary>
    /// <param name="request">调用方的请求；省略的字段取本实现的默认。</param>
    /// <returns>交给 <see cref="ExecuteAsync"/> 的完整规格。</returns>
    public abstract ShellExecSpec Resolve(ShellExecRequest request);

    /// <summary>在已解析的截止时间下准备并 spawn 命令。</summary>
    /// <param name="spec">来自 <see cref="Resolve"/> 的规格，**永远不是原始请求**。</param>
    /// <returns>已准备的句柄（含其结果投影）；准备期超时返回一个已结算、无输出的句柄。</returns>
    public abstract Task<IShellExecution> ExecuteAsync(ShellExecSpec spec);
}

/// <summary>调用方的执行**请求**：<c>Workdir</c> 与 <c>TimeoutMs</c> 可省略。</summary>
/// <param name="Command">要跑的命令行。</param>
/// <param name="Workdir">工作目录覆盖（缺省取实现配置）。</param>
/// <param name="TimeoutMs">超时覆盖（实现会设上限）。</param>
/// <param name="OnExpiry">到期策略，缺省 <see cref="ShellExpiryPolicy.Kill"/>。</param>
/// <param name="Signal">中止信号；实现会杀掉命令，已中止视为已触发。</param>
/// <param name="SandboxPolicy">本次调用的沙箱策略；沙箱执行器会给它默认值。</param>
public sealed record ShellExecRequest(
    string Command,
    string? Workdir = null,
    long? TimeoutMs = null,
    ShellExpiryPolicy? OnExpiry = null,
    CancellationToken Signal = default,
    SandboxExecutionPolicy? SandboxPolicy = null);

/// <summary>已解析的执行规格：必填字段由 <see cref="ShellExecutor.Resolve"/> 填好并设上限。</summary>
/// <param name="Command">命令行。</param>
/// <param name="Workdir">工作目录。</param>
/// <param name="TimeoutMs">超时毫秒（<see cref="ShellExpiryPolicy.None"/> 下不装定时器，只回显）。</param>
/// <param name="OnExpiry">到期策略。</param>
/// <param name="Signal">中止信号。</param>
/// <param name="SandboxPolicy">已解析的沙箱策略；不限制的执行器忽略它。</param>
public sealed record ShellExecSpec(
    string Command,
    string Workdir,
    long TimeoutMs,
    ShellExpiryPolicy OnExpiry,
    CancellationToken Signal,
    SandboxExecutionPolicy? SandboxPolicy);

/// <summary>截止时间到期时执行器做什么（上游 <c>ShellExpiryPolicy</c>）。</summary>
public enum ShellExpiryPolicy
{
    /// <summary>杀掉命令并把结果分类为 <c>TimedOut</c>（默认）。</summary>
    Kill,

    /// <summary>不装任何截止时间；只有调用方信号与 <see cref="ShellProcess.Kill"/> 能停。</summary>
    None,
}

/// <summary>后台进程的生命周期状态。</summary>
public enum ShellProcessStatus
{
    /// <summary>仍在运行。</summary>
    Running,

    /// <summary>已正常结束。</summary>
    Completed,

    /// <summary>已被杀死。</summary>
    Killed,
}

/// <summary>一次递增的 <see cref="ShellProcess.ReadOutput"/> 读取。</summary>
/// <param name="Delta">自上次读取以来产生的输出。</param>
/// <param name="Lossy">截断丢掉了 delta 无法包含的未读字节。</param>
public sealed record ShellProcessRead(string Delta, bool Lossy);

/// <summary>前台运行的结果，含准备期超时。</summary>
/// <param name="ExitCode">退出码；准备期到期或被信号杀死时为 <see langword="null"/>。</param>
/// <param name="Signal">终止信号名；无信号或准备期到期时为 <see langword="null"/>。</param>
/// <param name="TimedOut">执行器自己的超时是**第一因**（与 <paramref name="Aborted"/> 互斥）。</param>
/// <param name="Aborted">调用方信号是第一因（且不是执行器超时；与 <paramref name="TimedOut"/> 互斥）。</param>
/// <param name="TimeoutMs">本次实际生效的超时（默认／设上限之后）。</param>
/// <param name="Stdout">收集到的标准输出。</param>
/// <param name="Stderr">收集到的标准错误。</param>
public sealed record ShellRunResult(
    int? ExitCode,
    string? Signal,
    bool TimedOut,
    bool Aborted,
    long TimeoutMs,
    CollectedOutput Stdout,
    CollectedOutput Stderr);

/// <summary>收集到的输出，以及它是否被截断。</summary>
/// <param name="Text">文本。</param>
/// <param name="Truncated">是否因上限被截断。</param>
public sealed record CollectedOutput(string Text, bool Truncated);

/// <summary>后台进程句柄（上游 <c>ShellProcess</c>）。</summary>
public interface IShellProcess
{
    /// <summary>进程生命周期状态（恰好结算一次）。</summary>
    ShellProcessStatus Status { get; }

    /// <summary>结束后的退出码（<see langword="null"/> 表示被信号杀死或仍在运行）。</summary>
    int? ExitCode { get; }

    /// <summary>被信号杀死时的信号名。</summary>
    string? Signal { get; }

    /// <summary>底层进程结算时完成；**永不拒绝**（provider 拒绝结算为 <see cref="ShellProcessStatus.Killed"/>）。</summary>
    Task Done { get; }

    /// <summary>读取自上次以来产生的输出（**消费式**：连续读不重复投递）。</summary>
    /// <returns>本次增量。</returns>
    ShellProcessRead ReadOutput();

    /// <summary>终止 provider 管理的范围；已结束时返回 <see langword="false"/>（幂等）。</summary>
    /// <returns>是否真的杀掉了。</returns>
    bool Kill();
}

/// <summary>一次执行返回的唯一句柄：活的进程 ＋ 前台结果投影。</summary>
public interface IShellExecution : IShellProcess
{
    /// <summary>
    /// 前台投影：进程关闭时结算。**只为基础设施故障拒绝**；非零退出／超时杀／中止杀
    /// 都以有描述的结果返回。按需创建并记忆化。
    /// </summary>
    /// <returns>本次执行的已结算前台结果。</returns>
    Task<ShellRunResult> ResultAsync();
}
