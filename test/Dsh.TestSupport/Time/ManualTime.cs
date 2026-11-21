namespace Dsh.TestSupport.Time;

/// <summary>一个能手动拨动的 <see cref="TimeProvider"/>：只有拨表才会触发计时器。</summary>
/// <remarks>
/// <para>
/// <b>为什么不引 `Microsoft.Extensions.TimeProvider.Testing`。</b> 本仓的第三方包纪律是
/// "只有 `ZstdSharp.Port`"；而这里要的东西只有二十来行——一个按到期时间排序的待触发表。
/// 自己写还有一个好处：<see cref="Advance"/> 会在**回调之前**把 <see cref="GetUtcNow"/>
/// 推到触发时刻，于是"回调里读到的时间"与上游 fake timer 的语义一致。
/// </para>
/// <para>
/// <b>为什么它住在 <c>Dsh.TestSupport</c> 而不是第一个用它的判据文件里。</b> 上游同一个夹具
/// （<c>vi.useFakeTimers()</c>）被 <c>util/timeout</c> 与 <c>guard/timeout-policy</c> 两处判据
/// 共用；本仓的等价接缝是 <see cref="TimeProvider"/>，于是这份"能拨的表"同样是两个工程的公共
/// 前提。留在某一侧的私有嵌套类里，另一侧就只能复制——而复制品与原件在"<c>Advance</c> 是否先
/// 推时间再回调"这种细节上迟早分岔，症状是"同一份实现在两个投影里给出不同结论"。
/// </para>
/// <para>
/// 本类型不引任何 <c>Dsh.*</c> 工程，也不引任何测试框架——两条约束与 <c>Dsh.TestSupport</c>
/// 的整体设计一致。
/// </para>
/// </remarks>
public sealed class ManualTime : TimeProvider
{
    private readonly List<ManualTimer> _timers = [];
    private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>当前时刻（每拨一次前进一次）。</summary>
    /// <returns>由 <see cref="Advance"/> 推进的虚拟时刻。</returns>
    public override DateTimeOffset GetUtcNow() => _now;

    /// <summary>造一个受本夹具控制的计时器；它只在 <see cref="Advance"/> 里被触发。</summary>
    /// <param name="callback">到期回调。</param>
    /// <param name="state">回调状态。</param>
    /// <param name="dueTime">相对当前时刻的到期延迟。</param>
    /// <param name="period">周期；本夹具只支持单次触发（<c>AbortController</c> 那一族从不传周期）。</param>
    /// <returns>登记在册的计时器。</returns>
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ManualTimer(this, callback, state, dueTime);
        _timers.Add(timer);
        return timer;
    }

    /// <summary>把时间往前拨，按到期顺序同步触发所有落在区间内的计时器。</summary>
    /// <param name="delta">前进的时长。</param>
    public void Advance(TimeSpan delta)
    {
        var target = _now + delta;
        while (true)
        {
            ManualTimer? next = null;
            foreach (var timer in _timers)
            {
                if (!timer.Armed || timer.DueAt > target)
                {
                    continue;
                }

                if (next is null || timer.DueAt < next.DueAt)
                {
                    next = timer;
                }
            }

            if (next is null)
            {
                break;
            }

            // 时间先走到触发点，再回调：回调里读 `GetUtcNow()` 要看到触发时刻。
            _now = next.DueAt;
            next.Fire();
        }

        _now = target;
    }

    /// <summary>
    /// 把时间往前拨，并在每一段之后让出执行权——给"回调里启动异步工作"的代码用。
    /// </summary>
    /// <remarks>
    /// <b>为什么需要它。</b> 上游对应的是 <c>vi.advanceTimersByTimeAsync</c>：它不只触发计时器，
    /// 还会把触发后产生的微任务跑到静止。本夹具的 <see cref="Advance"/> 是同步的，回调里
    /// <c>await</c> 出去的异步工作（例如"查一次活动状态"）在它返回时还没落地。
    /// 判据要断言那之后的结论，就必须先让微任务跑完——所以另开一个异步版本，而不是把
    /// <see cref="Advance"/> 改成异步（同步推进对只关心触发顺序的判据更精确）。
    /// </remarks>
    /// <param name="delta">前进的时长。</param>
    /// <returns>推进并让出之后的任务。</returns>
    public async Task AdvanceAsync(TimeSpan delta)
    {
        // 对齐 `vi.advanceTimersByTimeAsync` 的**主要**语义：时间按每个计时器的到期时刻
        // 逐段前进，每段之后让出执行权，让回调里启动的异步工作有机会排下一次。
        //
        // ⚠️ 它是近似，不是逐位等价：C# 的续体调度没有可观测的"本轮 vs 下一轮"边界，
        // 因此"某一次续体究竟落在本轮还是下一轮"可能摆动。判据只应钉**可观察的语义**
        // （断开期间不并发查询、推进之后会再查），而不是精确的调用次数。
        var target = GetUtcNow() + delta;
        await Task.Yield();

        while (true)
        {
            var next = NextDue(target);
            if (next is null)
            {
                if (GetUtcNow() < target)
                {
                    Advance(target - GetUtcNow());
                }

                await Task.Yield();
                if (NextDue(target) is null)
                {
                    break;
                }

                continue;
            }

            Advance(next.Value - GetUtcNow());
            await Task.Yield();
        }

        if (GetUtcNow() < target)
        {
            Advance(target - GetUtcNow());
        }
    }
    /// <summary>是否还有计时器会落在给定时刻之前（用于判断要不要再推进一轮）。</summary>
    private bool HasTimerDueAtOrBefore(DateTimeOffset target)
    {
        foreach (var timer in _timers)
        {
            if (timer.Armed && timer.DueAt <= target)
            {
                return true;
            }
        }

        return false;
    }
    /// <summary>下一个会落在 <paramref name="target"/> 之前（含）的到期时刻。</summary>
    /// <param name="target">推进目标时刻。</param>
    /// <returns>到期时刻；没有则为 null。</returns>
    private DateTimeOffset? NextDue(DateTimeOffset target)
    {
        DateTimeOffset? best = null;
        foreach (var timer in _timers)
        {
            if (!timer.Armed || timer.DueAt > target)
            {
                continue;
            }

            if (best is null || timer.DueAt < best)
            {
                best = timer.DueAt;
            }
        }

        return best;
    }

    private sealed class ManualTimer : ITimer
    {
        private readonly ManualTime _owner;
        private readonly TimerCallback _callback;
        private readonly object? _state;

        internal ManualTimer(ManualTime owner, TimerCallback callback, object? state, TimeSpan dueTime)
        {
            _owner = owner;
            _callback = callback;
            _state = state;
            DueAt = owner._now + dueTime;
            Armed = dueTime != Timeout.InfiniteTimeSpan;
        }

        /// <summary>到期的绝对时刻。</summary>
        internal DateTimeOffset DueAt { get; private set; }

        /// <summary>是否还武装着（处置或触发之后为假）。</summary>
        internal bool Armed { get; private set; }

        /// <summary>触发一次：先解除武装，再回调。</summary>
        internal void Fire()
        {
            if (!Armed)
            {
                return;
            }

            Armed = false;
            _callback(_state);
        }

        /// <summary>重设到期时间；本夹具只支持单次触发，因此拒绝任何周期。</summary>
        /// <param name="dueTime">新的到期延迟。</param>
        /// <param name="period">周期（忽略）。</param>
        /// <returns>恒为 <see langword="true"/>。</returns>
        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            DueAt = _owner._now + dueTime;
            Armed = dueTime != Timeout.InfiniteTimeSpan;
            return true;
        }

        /// <summary>解除武装；之后再拨表也不会触发。</summary>
        public void Dispose() => Armed = false;

        /// <summary>同步处置的异步壳。</summary>
        /// <returns>已完成的任务。</returns>
        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
