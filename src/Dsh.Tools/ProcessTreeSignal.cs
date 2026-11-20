namespace Dsh.Tools;

/// <summary>
/// 按平台语义给一棵进程树发信号（上游 <c>subprocess-local/src/spawn.ts</c> 的 <c>signalTree</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片落<strong>分派与兜底结构</strong>，不落进程操作本身。</b> PID 边界（<c>undefined</c>／
/// <c>&lt;= 0</c> 不起）与 taskkill 的 argv 拼装已在 §484 落（
/// <see cref="WindowsProcessInspectorDefaults.ShouldSkipTaskkill"/>／<see cref="WindowsProcessInspectorDefaults.TaskkillArguments"/>）。
/// 本片补的是「选哪一条路、失败了往哪儿退」——那是纯决策，三个真正的动作走注入缝。
/// </para>
/// <para>
/// <b>两条路径的失败容忍不同。</b> Windows 走 taskkill：结果<strong>故意不查</strong>，
/// 因为「树已经没了」与「taskkill 二进制缺失」跟 POSIX 的 ESRCH 一样可容忍。
/// POSIX 先给<strong>负 pid</strong>（整个进程组）发信号；组已经不在时退到<strong>直接给 child</strong>
/// 发一次；连那个也失败就<strong>吞掉</strong>——拆除必须是幂等的，一次投递失败不能让调用方
/// 卡在半拆状态。
/// </para>
/// <para>
/// <b>为什么负 pid 是契约。</b> 上游 <c>process.kill(-pid, sig)</c>：负号表示「发给进程组」。
/// 少了负号只杀掉组长，它派生的子孙会活下来——那正是进程泄漏最常见的形状。这条只能靠
/// 断言「传进去的是负数」来钉，不能靠最终结果（本仓没有真进程组）。
/// </para>
/// </remarks>
public static class ProcessTreeSignal
{
    /// <summary>Windows 的平台标记（上游 <c>process.platform === 'win32'</c>）。</summary>
    public const string WindowsPlatform = "win32";

    /// <summary>
    /// 给一棵进程树发信号。
    /// </summary>
    /// <param name="platform">平台标记；<see cref="WindowsPlatform"/> 走 taskkill，其余走 POSIX 组信号。</param>
    /// <param name="pid">树根 PID；<see langword="null"/> 表示未发布，什么都不做。</param>
    /// <param name="signal">信号名（Windows 上只用来映射成 force termination）。</param>
    /// <param name="seams">三个动作的注入缝。</param>
    /// <remarks>
    /// <b>⚠️ <paramref name="pid"/> 为 <see langword="null"/> 时立即返回。</b> 上游那句
    /// <c>if (pid === undefined) return</c> 在两条路径之前——没有 pid 就既不该 taskkill 也不该发组信号。
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="seams"/> 为 <see langword="null"/>。</exception>
    public static void Signal(string platform, int? pid, string signal, ProcessTreeSignalSeams seams)
    {
        ArgumentNullException.ThrowIfNull(platform);
        ArgumentNullException.ThrowIfNull(signal);
        ArgumentNullException.ThrowIfNull(seams);

        if (pid is not { } root)
        {
            return;
        }

        if (platform == WindowsPlatform)
        {
            // 结果故意不查：树已不在、taskkill 缺失都与 POSIX 的 ESRCH 同等地可容忍。
            seams.Taskkill(root);
            return;
        }

        try
        {
            // 负 pid = 整个进程组。少了负号只杀组长，子孙会活下来。
            seams.SignalGroup(-root, signal);
        }
        catch (Exception)
        {
            // 组已不在（或组信号被拒）⇒ 退到直接给 child 发一次。
            try
            {
                seams.SignalChild(root, signal);
            }
            catch (Exception)
            {
                // 直接 child 也已经退出 ⇒ 拆除保持幂等。
            }
        }
    }
}

/// <summary>
/// <see cref="ProcessTreeSignal.Signal"/> 会碰到的三个动作（上游的 <c>process.kill</c>／
/// <c>child.kill</c>／<c>taskkill</c> 三个注入点）。
/// </summary>
/// <remarks>
/// <b>⚠️ 这是上游本就分开的三个动作，不是为测试后开的缝。</b> 上游 <c>signalTree</c> 的三个调用
/// （<c>process.kill(-pid, sig)</c>／<c>child.kill(sig)</c>／<c>taskkill(pid)</c>）各自是独立的外部操作；
/// 判据 `covers the injected POSIX group paths on any host` 与 <c>vi.mocked(nodeSpawnSync)</c>
/// 正是把这三个分别脚本化。本仓把它们收成一个注入对象，语义不变、观察面不变。
/// </remarks>
public sealed class ProcessTreeSignalSeams
{
    /// <summary>给进程组发信号（上游 <c>process.kill(-pid, sig)</c>）。参数里的 pid 是<strong>负数</strong>。</summary>
    public required Action<int, string> SignalGroup { get; init; }

    /// <summary>直接给 child 发信号（上游 <c>child.kill(sig)</c>）。</summary>
    public required Action<int, string> SignalChild { get; init; }

    /// <summary>Windows 上用 taskkill 终止整棵树（上游 <c>taskkill(pid)</c>）。</summary>
    public required Action<int> Taskkill { get; init; }
}
