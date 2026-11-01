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
