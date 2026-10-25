namespace Dsh.Ai.Retry;

/// <summary>可取消的等待（上游 <c>llm-retry</c> 的 <c>cancellableDelay</c>）。</summary>
/// <remarks>
/// <para>
/// <b>返回值是两种结局，不是一个 <see langword="bool"/> 的副作用。</b>
/// "等到了"要继续发下一条事件（<c>llm/retry-started</c>）并返回 <c>retry</c> 决策；
/// "被取消了"要给**不给答案**（上游 <c>return</c> 得到 <c>undefined</c>），
/// 让 waterfall 落回默认处理。两者都"没抛异常"，所以不能用异常区分。
/// </para>
/// <para>
/// <b>已经在取消状态时立刻返回 <see langword="false"/>，不建计时器。</b>
/// 这不是优化：上游的判据是 <c>if (signal.aborted) return Promise.resolve(false)</c>，
/// 而"建一个零延时的计时器再被取消"在两条路径上都会走通，只在**采样顺序**
/// 与"是否留下未释放的计时器"上有差别。
/// </para>
/// <para>
/// <b>负值与 NaN 一律当零。</b> 上游用 <c>setTimeout</c>，它对负数与
/// <see cref="double.NaN"/> 的处理是"立刻触发"；而 <see cref="Task.Delay(TimeSpan, CancellationToken)"/>
/// 对这两种输入**抛** <see cref="ArgumentOutOfRangeException"/>。策略里的
/// <c>maxDelayMs</c> 允许为零，抖动也可能把延时压到零，所以这条路径是可达的。
/// 用 <c>!(delayMs &gt; 0)</c> 的写法而不是 <c>&lt;= 0</c>，是为了把 NaN 一起收进来。
/// </para>
/// </remarks>
public static class RetryDelay
{
    /// <summary>等待给定毫秒数，可被取消。</summary>
    /// <param name="delayMs">毫秒数。</param>
    /// <param name="signal">取消信号。</param>
    /// <returns>等到了返回 <see langword="true"/>；被取消返回 <see langword="false"/>。</returns>
    /// <remarks>
    /// 不用 <see cref="Task.Delay(int, CancellationToken)"/> 的重载：它只接受到
    /// <c>int.MaxValue</c> 的整毫秒，而策略上界常量是 <c>2_147_483_647</c>（恰好等于
    /// <c>int.MaxValue</c>），差一就溢出。走 <see cref="TimeSpan"/> 重载没有这个悬崖。
    /// </remarks>
    public static async Task<bool> RunAsync(double delayMs, CancellationToken signal)
    {
        if (signal.IsCancellationRequested)
        {
            return false;
        }

        var wait = delayMs > 0 ? TimeSpan.FromMilliseconds(delayMs) : TimeSpan.Zero;
        try
        {
            await Task.Delay(wait, signal).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            // 这里只可能是 `signal` 触发的：Task.Delay 自身不抛别的取消。
            return false;
        }
    }
}
