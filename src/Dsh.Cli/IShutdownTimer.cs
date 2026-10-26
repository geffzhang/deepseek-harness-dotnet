namespace Dsh.Cli;

/// <summary>一个"到点就调一次"的定时器。</summary>
/// <remarks>
/// <para>
/// <b>为什么不是 <c>Dsh.Infra.IClock</c>。</b> 那一层的契约是"我请求等多久"，
/// 假实现立即返回（断言的是请求，不是真的过去的时间）。这一层要的恰恰相反：
/// 用例必须能说"过了 4999 ms 还不许强退，第 5000 ms 才许"——那要求定时器**可推进**，
/// 而且能在推进之间观察状态。两者的假实现不兼容，所以这里单独开一个接缝，
/// 不去把那层改成"有时立即返回有时不返回"的双面契约。
/// </para>
/// <para>
/// <b>返回值是取消句柄。</b> 上游用 <c>clearTimeout(handle)</c>；.NET 里
/// <see cref="System.Threading.Timer"/> 本身就是 <see cref="IDisposable"/>，
/// 所以"取消"就是 <c>Dispose()</c>。取消之后再触发必须是**没有发生**，不是"触发了但被忽略"——
/// 这条由用例 <c>CancellingTheGraceTimeoutPreventsALateForce</c> 判。
/// </para>
/// </remarks>
public interface IShutdownTimer
{
    /// <summary>在 <paramref name="delay"/> 之后调用一次 <paramref name="onElapsed"/>。</summary>
    /// <param name="delay">延迟；零表示尽快。负数由实现抛。</param>
    /// <param name="onElapsed">到点回调，只调一次。</param>
    /// <returns>取消句柄；<see cref="IDisposable.Dispose"/> 之后回调不再发生。</returns>
    IDisposable Arm(TimeSpan delay, Action onElapsed);
}

/// <summary>基于 <see cref="System.Threading.Timer"/> 的真实定时器。</summary>
public sealed class SystemShutdownTimer : IShutdownTimer
{
    /// <inheritdoc />
    public IDisposable Arm(TimeSpan delay, Action onElapsed)
    {
        ArgumentNullException.ThrowIfNull(onElapsed);

        // 一次性：dueTime = delay，period = 无限。timer 自己就是取消句柄，
        // 不必再包一层——包一层会让"取消"变成"我记住了但没真撤"。
        return new Timer(
            static state => ((Action)state!).Invoke(),
            onElapsed,
            delay,
            System.Threading.Timeout.InfiniteTimeSpan);
    }
}
