namespace Dsh.Cli.Tests;

/// <summary>"稍后再跑"的手动队列，替代上游的"等一轮微任务"。</summary>
/// <remarks>
/// <b>为什么是队列而不是"立即执行"。</b> 上游至少有一条判据依赖"这一刻还没进 dispose"
/// （<c>drains on the first signal</c> 前半段）。若假实现立即执行，那条判据就永远是绿的——
/// 它测的东西在夹具里根本不发生。
/// </remarks>
internal sealed class ManualSchedule
{
    private readonly Queue<Action> _queued = new();

    /// <summary>还排着没跑的次数。</summary>
    internal int PendingCount => _queued.Count;

    /// <summary>排进队列（供 <see cref="CliInternals.Schedule"/> 直接当委托用）。</summary>
    internal void Enqueue(Action action) => _queued.Enqueue(action);

    /// <summary>把当前排队的所有动作按顺序跑完（新排进来的也算）。</summary>
    internal void RunPending()
    {
        while (_queued.Count > 0) _queued.Dequeue()();
    }
}

/// <summary>可手动推进的定时器，替代 <c>vi.useFakeTimers()</c>。</summary>
/// <remarks>
/// <para>
/// 假实现的判据是 <b>"推进了多久之后，回调发生了几次"</b>：
/// 因此它必须记录每一笔请求的延迟、能在推进之间被观察、并且**取消之后真的不触发**
/// （<c>_armed</c> 里被摘掉，不是"触发了我没调你"）。
/// </para>
/// <para>
/// 不真的等：真等 5 秒的用例既慢又飘，而且证明不了"4999 ms 时还没退"。
/// </para>
/// </remarks>
internal sealed class ManualShutdownTimer : IShutdownTimer
{
    private readonly List<Armed> _armed = [];
    private readonly List<TimeSpan> _requested = [];

    /// <summary>请求过的等待，按请求顺序。</summary>
    internal IReadOnlyList<TimeSpan> Requested => _requested;

    /// <summary>回调实际发生的次数。</summary>
    internal int FireCount { get; private set; }

    /// <summary>还架着、没被取消也没触发的定时器数量。</summary>
    internal int LiveCount => _armed.Count;

    /// <inheritdoc />
    public IDisposable Arm(TimeSpan delay, Action onElapsed)
    {
        var armed = new Armed(delay, onElapsed);
        _requested.Add(delay);
        _armed.Add(armed);
        return new CancelHandle(this, armed);
    }

    /// <summary>推进时间，把到点的定时器依次触发。</summary>
    /// <param name="delta">推进量；负数会抛。</param>
    internal void Advance(TimeSpan delta)
    {
        if (delta < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(delta), delta, "time cannot move backwards");
        }

        foreach (var armed in _armed)
        {
            armed.Remaining -= delta;
        }

        // 先收集再触发：回调里可能取消定时器（写完状态就撤表），直接遍历会改集合。
        foreach (var armed in _armed.ToArray())
        {
            if (armed.Remaining > TimeSpan.Zero) continue;
            _armed.Remove(armed);
            FireCount++;
            armed.OnElapsed();
        }
    }

    private void Cancel(Armed armed)
    {
        // 取消是"真的撤掉"：不从列表里移掉，后面的 Advance 还会触发它。
        _armed.Remove(armed);
    }

    private sealed class Armed(TimeSpan delay, Action onElapsed)
    {
        internal TimeSpan Remaining { get; set; } = delay;

        internal Action OnElapsed { get; } = onElapsed;
    }

    private sealed class CancelHandle(ManualShutdownTimer owner, Armed armed) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            owner.Cancel(armed);
        }
    }
}

/// <summary>改进程级状态（<see cref="Environment.ExitCode"/>、<see cref="CliInternals"/>）的用例不许并行。</summary>
/// <remarks>
/// 两样都是进程级的：并行的另一个类会读到本类刚设的退出码或刚装的假定时器，
/// 症状是"断言里拿到别人的值"——而那看起来像产品 bug。
/// </remarks>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ProcessStateCollection
{
    /// <summary>集合名。</summary>
    public const string Name = "cli-process-state";
}
