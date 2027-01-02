namespace Dsh.AgentLoop;

using Dsh.Ai;
using Dsh.Session;

/// <summary>
/// 外部子代理的共享结算面（上游 <c>subagent/src/out-of-process.ts</c> 的
/// <c>settleRunResult</c> ＋ <c>subprocessRunHandle</c>）：把「永不 reject」的结算契约与
/// 「幂等 dispose」的发布契约收敛成一份，四个跨进程后端各自带 wire driver 组合它。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 为什么要有这一层。</b> 上游四家 provider（acp/codex/claude-code/dsh-sdk）在发布点
/// 都走同一对共享件：<c>attempt</c> 闭包做各家 wire 交互与诊断分类，共享 fold 负责
/// 「取消已本地结算 ⇒ <c>aborted</c>；其余拒绝经受纳的宿主诊断槽折叠为
/// <c>stopReason:'error'</c>＋字节受限的诊断；每条路径都移除 abort 监听」。
/// 本仓四家 driver（<see cref="AcpSubagentRunDriver"/> 等）曾把这段 fold 各自内联，
/// 导致取消语义在四家之间漂移（dispose 在飞回合的结算结局三家三样）；收敛后契约只有一份。
/// </para>
/// <para>
/// <b>形状差：上游 <c>toError</c> 无对应物。</b> 上游 catch 绑定是 <c>unknown</c>，要把
/// 非 Error 抛出值归一成 Error 才能进诊断槽；C# 只能抛 <see cref="Exception"/>，
/// 归一臂不存在。<c>toError</c> 的其余语义（原样传入诊断槽）由直接透传兑现。
/// </para>
/// <para>
/// <b>形状差：abort 监听的表达。</b> 上游传 <c>signal</c>＋<c>onAbort</c> 并在 fold 的
/// finally 里 <c>removeEventListener</c>；本仓调用方注册的是
/// <see cref="System.Threading.CancellationTokenRegistration"/>，共享件只收一个
/// 「移除监听」委托（对可空注册做幂等 <c>Dispose</c>），语义与上游逐条对应。
/// </para>
/// </remarks>
public static class SubagentRunSettlement
{
    /// <summary>
    /// 在接缝契约下结算一次跨进程运行的结果：<c>result</c> 发布后<b>永不 reject</b>
    /// （上游 <c>settleRunResult</c>）。
    /// </summary>
    /// <param name="attempt">回合尝试（通常与本地取消赛跑）；返回终局结果或抛出。</param>
    /// <param name="collectOutput">取消或失败赢得结算时 provider 暴露的输出快照。</param>
    /// <param name="collectDiagnostic">失败赢得结算时 provider 写的安全诊断快照。</param>
    /// <param name="cancelled">本地取消是否已在尝试结果被观察到之前结算。</param>
    /// <param name="onError">失败折叠为结束原因时的宿主诊断槽；槽内抛出被容纳。</param>
    /// <param name="removeAbortListener">移除请求取消监听；结算的每条路径都会调用。</param>
    /// <returns>终局结果（绝不是拒绝）。</returns>
    /// <remarks>
    /// <para>
    /// <b>取消在两条路径上获胜。</b> 尝试正常完成但取消已本地结算 ⇒
    /// <see cref="SubagentStopReason.Aborted"/>＋输出快照（provider 自己产出的终局被丢弃，
    /// 取消拥有结算权——上游注释「Cover a rejection already queued when cancellation
    /// arrives」的镜像：取消到达时排队中的拒绝同样折叠为 <c>aborted</c>）。
    /// </para>
    /// <para>
    /// <b>失败经受纳的诊断槽折叠。</b> 先问取消（竞态下取消仍赢），再把异常原样交给
    /// <paramref name="onError"/>——槽内抛出被吞（宿主诊断不能替代产品失败），最后取
    /// provider 诊断并施加与成功路径相同的字节上限。
    /// </para>
    /// </remarks>
    public static async Task<SubagentResult> SettleAsync(
        Func<Task<SubagentResult>> attempt,
        Func<IReadOnlyList<ContentBlock>> collectOutput,
        Func<string?> collectDiagnostic,
        Func<bool> cancelled,
        Action<Exception, SubagentStopReason>? onError,
        Action removeAbortListener)
    {
        ArgumentNullException.ThrowIfNull(attempt);
        ArgumentNullException.ThrowIfNull(collectOutput);
        ArgumentNullException.ThrowIfNull(collectDiagnostic);
        ArgumentNullException.ThrowIfNull(cancelled);
        ArgumentNullException.ThrowIfNull(removeAbortListener);
        try
        {
            var result = await attempt().ConfigureAwait(false);
            return cancelled()
                ? new SubagentResult(collectOutput(), SubagentStopReason.Aborted)
                : SubagentDiagnostics.Normalize(result);
        }
        catch (Exception error)
        {
            // 覆盖取消到达时已排队的拒绝：本地取消拥有结算权。
            if (cancelled())
            {
                return new SubagentResult(collectOutput(), SubagentStopReason.Aborted);
            }

            // 把发布后的传输失败折叠为结束原因，同时保留诊断；槽内抛出被容纳。
            try
            {
                onError?.Invoke(error, SubagentStopReason.Error);
            }
            catch
            {
                // 宿主诊断槽不能替代子代理失败。
            }

            var collected = collectDiagnostic();
            return new SubagentResult(
                collectOutput(),
                SubagentStopReason.Error,
                null,
                collected is null ? null : SubagentDiagnostics.Limit(collected));
        }
        finally
        {
            removeAbortListener();
        }
    }

    /// <summary>
    /// 发布跨进程孩子的接缝运行句柄（上游 <c>subprocessRunHandle</c>）：
    /// <c>dispose</c> 幂等（<see cref="SubagentRun.DisposeAsync"/> 已记忆化）——先移除
    /// abort 监听，再结算本地取消（<b>不假设孩子会配合</b>），最后等待后端自己的拆卸
    /// 阶梯到达静默。
    /// </summary>
    /// <param name="id">父命名空间的运行 id。</param>
    /// <param name="result">已经共享 fold 展平的、永不 reject 的结果。</param>
    /// <param name="removeAbortListener">移除请求取消监听（dispose 每次路径的第一步）。</param>
    /// <param name="requestCancel">结算本地取消（远端尽力取消由后端自己并入其中）。</param>
    /// <param name="teardown">把孩子拆卸到静默的后端自有阶梯。</param>
    /// <returns>外部运行句柄。</returns>
    /// <remarks>
    /// <b>⚠️ requestCancel 不是远端取消的替代。</b> 上游四家的 <c>requestCancel</c> 都先置
    /// 本地取消旗标（codex/claude-code 再叠加各自 wire 的远端 interrupt），让仍在飞的结算
    /// 折叠为 <c>aborted</c>——拆卸只负责进程层；结算分类归 fold。
    /// </remarks>
    public static SubagentRun RunHandle(
        SessionId id,
        Task<SubagentResult> result,
        Action removeAbortListener,
        Action requestCancel,
        Func<Task> teardown)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(removeAbortListener);
        ArgumentNullException.ThrowIfNull(requestCancel);
        ArgumentNullException.ThrowIfNull(teardown);
        return new SubagentRun(id, result, async () =>
        {
            removeAbortListener();
            requestCancel();
            await teardown().ConfigureAwait(false);
        });
    }

    /// <summary>等待任务或取消先到；取消胜出时为失败任务挂异常观察器（不吞异常）。</summary>
    /// <remarks>
    /// 上游用 <c>Promise.race</c> 天然丢弃败者；C# 的 <see cref="Task"/> 败者若失败会
    ///变成未观察异常，<see cref="Observe"/> 就是这一侧的等价物。
    /// </remarks>
    internal static async Task<bool> WaitOrCancel(Task work, Task cancel)
    {
        if (work.IsCompleted)
        {
            await work.ConfigureAwait(false);
            return true;
        }
        if (cancel.IsCompleted) return false;

        var winner = await Task.WhenAny(work, cancel).ConfigureAwait(false);
        if (winner == work)
        {
            await work.ConfigureAwait(false);
            return true;
        }
        Observe(work);
        return false;
    }

    /// <summary>给一个可能失败但不被等待的任务挂异常观察器（上游 <c>Promise.race</c> 败者的安全网）。</summary>
    internal static void Observe(Task task) =>
        _ = task.ContinueWith(static finished => _ = finished.Exception,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
}
