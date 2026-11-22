using System.Runtime.CompilerServices;

namespace Dsh.Tools;

/// <summary>一个终端所有者对无人值守终端做清理时的时序策略（上游 <c>TerminalRetentionPolicy</c>）。</summary>
/// <param name="UnattendedTimeoutMs">无人附着多久后回收。</param>
/// <param name="ActivityPollIntervalMs">活动状态查询间隔。</param>
/// <param name="CleanupRetryMs">清理失败后的重试延迟。</param>
public sealed record TerminalRetentionPolicy(
    long UnattendedTimeoutMs,
    long ActivityPollIntervalMs,
    long CleanupRetryMs);

/// <summary>保留流的帧（上游 <c>TerminalRetentionFrame</c>，只有一档）。</summary>
/// <param name="Type">固定为 <c>retained</c>。</param>
public sealed record TerminalRetentionFrame(string Type)
{
    /// <summary>唯一的帧：附着确认。</summary>
    public static TerminalRetentionFrame Retained { get; } = new("retained");
}

/// <summary>
/// 一个终端所有者的窗口持有、观察与可重试进程清理（上游
/// <c>api/terminal-controller/src/retention.ts</c> 的 <c>TerminalRetention</c>）。
/// </summary>
/// <remarks>
/// <b>⚠️ 恰好一个所有者负责排序"持有 → 观察 → 可重试清理"。</b> 多个所有者会让回收时机互相
/// 推翻，所以本类型自己管全部计时器，不把调度权外放。
/// <para>
/// <b>⚠️ 空闲宽限期从"第一次正面观察到 idle"起算，只在到点时清理。</b> 判据钉了三处：
/// </para>
/// <list type="number">
/// <item><b>宽限期是单调的</b>：`since` 只在 revision 变化或观察中断超过两个轮询间隔时重置，
/// 否则只更新 `observedAt`——所以忙碌很久之后再空闲，仍然要等满整个宽限期，而不是立刻回收。</item>
/// <item><b>两个窗口互不影响</b>：任一持有者在就取消计时器；最后一个断开才重新起算。</item>
/// <item><b>失败的清理保持"已关闭"</b>：清理失败后不再接受新持有者，并且只重试一次
/// （`cleanupRetryMs`），不会重新给一个宽限期。</item>
/// </list>
/// <para>
/// <b>形状差：<c>AbortSignal.any</c> → <see cref="CancellationTokenSource.CreateLinkedTokenSource"/>；
/// <c>Promise.withResolvers</c> → <see cref="TaskCompletionSource"/>；
/// <c>performance.now()</c> → <see cref="TimeProvider.GetTimestamp"/>；
/// <c>setTimeout().unref()</c> → <see cref="ITimer"/>（无 unref 概念，故不表达）。</b>
/// </para>
/// <para>
/// <b>⚠️ 定时器的延迟必须夹到 <c>int.MaxValue</c> 毫秒。</b> 上游那句
/// <c>Math.min(delay, 2_147_483_647)</c> 是硬要求：`setTimeout` 与 .NET 的 <see cref="ITimer"/>
/// 都有原生上限，超了会**静默截断成 1ms**（或抛）。截断会**缩短**配置的重试延迟，
/// 于是"cleanupRetryMs = 3e9"变成"立刻重试"——判据专门钉这一档。
/// 但**计算剩余时间用的 `due` 仍是未夹断的原值**，所以夹断只影响一次等待的长度，
/// 到点后发现还早会重新调度，总时长仍然正确。
/// </para>
/// </remarks>
public sealed class TerminalRetention : IDisposable
{
    private readonly TerminalRetentionPolicy _policy;
    private readonly Func<Task<SubprocessTerminalActivity>> _inspect;
    private readonly Func<Task> _terminate;
    private readonly Action<Exception> _failed;
    private readonly TimeProvider _time;
    private readonly HashSet<object> _holders = [];
    private readonly CancellationTokenSource _lifetime = new();
    private readonly object _gate = new();
    private long _epoch;
    private ITimer? _timer;
    private DateTimeOffset _timerDue;
    private Task? _observation;
    private bool _observing;
    private (DateTimeOffset Since, int Revision, DateTimeOffset ObservedAt)? _idle;
    private bool _closing;
    private bool _disposed;
    private Task? _cleanup;
    private Task? _reportedCleanup;

    /// <summary>创建一个所有者，并立刻安排首次调度。</summary>
    /// <param name="policy">部署的时序选择。</param>
    /// <param name="inspect">新鲜的 shell 与自有任务观察。</param>
    /// <param name="terminate">标记身份已关闭、等进程静止、移除它的所有者记录。</param>
    /// <param name="failed">自动清理失败时的诊断去处。</param>
    /// <param name="time">时间源；省略用 <see cref="TimeProvider.System"/>。</param>
    public TerminalRetention(
        TerminalRetentionPolicy policy,
        Func<Task<SubprocessTerminalActivity>> inspect,
        Func<Task> terminate,
        Action<Exception> failed,
        TimeProvider? time = null)
    {
        _policy = policy;
        _inspect = inspect;
        _terminate = terminate;
        _failed = failed;
        _time = time ?? TimeProvider.System;
        Schedule(TimeSpan.Zero);
    }

    /// <summary>
    /// 为一个物理远端流持有该终端，与屏幕订阅无关。
    /// </summary>
    /// <param name="signal">传输代次的生命周期。</param>
    /// <returns>附着确认，随后是一个直到取消或终端关闭才结束的流。</returns>
    public async IAsyncEnumerable<TerminalRetentionFrame> Retain(
        [EnumeratorCancellation] CancellationToken signal = default)
    {
        if (signal.IsCancellationRequested) throw new OperationCanceledException("Terminal is closing or unavailable", signal);
        lock (_gate)
        {
            if (_closing || _disposed)
            {
                throw new InvalidOperationException("Terminal is closing or unavailable");
            }
        }

        var holder = new object();
        var ended = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var combined = CancellationTokenSource.CreateLinkedTokenSource(signal, _lifetime.Token);

        void Release()
        {
            lock (_gate)
            {
                if (!_holders.Remove(holder)) return;
            }

            Invalidate();
            ended.TrySetResult(true);
            Schedule(TimeSpan.Zero);
        }

        lock (_gate)
        {
            _holders.Add(holder);
        }

        Invalidate();
        CancelTimer();
        using var registration = combined.Token.Register(Release);
        try
        {
            yield return TerminalRetentionFrame.Retained;
            await ended.Task.ConfigureAwait(false);
        }
        finally
        {
            Release();
        }
    }

    /// <summary>在接受输入之前让未完成的活动观察作废。</summary>
    public void Invalidate()
    {
        lock (_gate)
        {
            _epoch++;
            _idle = null;
        }
    }

    /// <summary>
    /// 开始或加入清理；失败时保持"已关闭"并安排一次重试。
    /// </summary>
    /// <returns>自有进程清理成功之后，或以失败拒绝。</returns>
    public Task Close()
    {
        lock (_gate)
        {
            if (_cleanup is not null) return _cleanup;
            _closing = true;
            _epoch++;
            _idle = null;
        }

        _lifetime.Cancel();
        CancelTimer();

        // ⚠️ 先把"正在清理"的壳挂上去，再启动真正的清理工作。
        // 反过来的话，`_terminate()` 若立刻失败（已完成的 faulted task），
        // `RunCleanupAsync` 的 catch 会同步把 `_cleanup` 置回 null，
        // 随后这条赋值又把失败任务塞回去 —— 重试永远进不来（与 `_observation` 同一类重入 bug）。
        var cleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            _cleanup = cleanup.Task;
            _reportedCleanup = null; // 新一次清理：允许它自己再报一次失败
        }

        _ = RunCleanupAsync(cleanup);
        return cleanup.Task;
    }

    private async Task RunCleanupAsync(TaskCompletionSource gate)
    {
        try
        {
            await _terminate().ConfigureAwait(false);
            gate.TrySetResult();
        }
        catch (Exception error)
        {
            lock (_gate)
            {
                _cleanup = null;
            }

            Schedule(TimeSpan.FromMilliseconds(_policy.CleanupRetryMs));
            gate.TrySetException(error);
        }
    }

    /// <summary>
    /// 停掉计时器与流，并等观察与最终清理都结束。
    /// </summary>
    /// <returns>进程静止之后；清理失败会报给调用 dispose 的所有者。</returns>
    public async Task DisposeAsync()
    {
        Task? observation;
        lock (_gate)
        {
            _disposed = true;
            observation = _observation;
        }

        CancelTimer();
        try
        {
            await Close().ConfigureAwait(false);
        }
        finally
        {
            if (observation is not null) await AwaitQuietly(observation).ConfigureAwait(false);
        }
    }

    /// <summary>同步释放（判据的 <c>afterEach</c> 用）。</summary>
    public void Dispose() => DisposeAsync().GetAwaiter().GetResult();

    private static async Task AwaitQuietly(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 观察里的异常已经交给 failed，不该在这里二次抛出。
        }
    }

    private void CancelTimer()
    {
        ITimer? timer;
        lock (_gate)
        {
            timer = _timer;
            _timer = null;
        }

        timer?.Dispose();
    }

    private void Schedule(TimeSpan delay)
    {
        lock (_gate)
        {
            if (_disposed || _timer is not null) return;
            if (!_closing && (_holders.Count > 0 || _policy.UnattendedTimeoutMs == 0)) return;

            // `due` 用**未夹断**的原值：夹断只影响这一次等待的长短，到点后还早会重新调度。
            _timerDue = _time.GetUtcNow() + delay;
            var clamped = Math.Min(delay.TotalMilliseconds, int.MaxValue);
            var due = TimeSpan.FromMilliseconds(clamped);
            _timer = _time.CreateTimer(_ => OnTimer(), null, due, Timeout.InfiniteTimeSpan);
        }
    }

    private void OnTimer()
    {
        DateTimeOffset due;
        lock (_gate)
        {
            _timer = null;
            due = _timerDue;
        }

        var remaining = due - _time.GetUtcNow();
        if (remaining > TimeSpan.Zero)
        {
            Schedule(remaining);
            return;
        }

        bool closing;
        lock (_gate)
        {
            closing = _closing;
        }

        if (closing)
        {
            ObserveCleanupFailure(Close());
            return;
        }

        Observe();
    }

    private void ObserveCleanupFailure(Task cleanup)
    {
        // ⚠️ 同一个清理任务只报一次失败。两个调用点（定时器到点的 closing 分支、观察判定到点）
        // 都可能拿到**同一个** `Close()` 返回值；各挂一条 continuation 会让诊断回调被调两次，
        // 而上游语义是"每次清理失败报一次"。
        lock (_gate)
        {
            if (ReferenceEquals(_reportedCleanup, cleanup)) return;
            _reportedCleanup = cleanup;
        }

        _ = cleanup.ContinueWith(
            static (task, state) => ((Action<Exception>)state!)(task.Exception!.GetBaseException()),
            _failed,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted,
            TaskScheduler.Default);
    }

    private void Observe()
    {
        long epoch;
        lock (_gate)
        {
            // 已有观察在飞就不重叠：上游判据专门钉"断开时安排的工作不会并发查询活动"。
            // ⚠️ 守卫用独立的 bool，而不是 `_observation is not null`。
            // 原因：`_inspect()` 若返回已完成的任务，`RunObservationAsync` 会**同步跑完**
            // （进 finally 把 `_observation` 清空并重排下一次），而此时赋值语句还没执行——
            // 于是"赋值已完成的任务"会把清空覆盖回去，`_observation` 永久非空、
            // 整条观察链停摆（症状：只查一次活动，之后毫无动作）。守卫必须在调用**之前**置位。
            if (_observing) return;

            _observing = true;
            epoch = _epoch;
        }

        var observation = RunObservationAsync(epoch);
        lock (_gate)
        {
            _observation = observation;
        }
    }

    private async Task RunObservationAsync(long epoch)
    {
        try
        {
            SubprocessTerminalActivity activity;
            try
            {
                activity = await _inspect().ConfigureAwait(false);
            }
            catch (Exception)
            {
                activity = new SubprocessTerminalActivity(TerminalActivityState.Unknown, 0);
            }

            bool skip;
            lock (_gate)
            {
                skip = _disposed || _closing || _holders.Count > 0 || epoch != _epoch;
            }

            if (skip) return;

            var now = _time.GetUtcNow();
            if (activity.State != TerminalActivityState.Idle)
            {
                lock (_gate)
                {
                    _idle = null;
                }

                return;
            }

            bool reachDeadline;
            lock (_gate)
            {
                var pollWindow = TimeSpan.FromMilliseconds(_policy.ActivityPollIntervalMs * 2);
                if (_idle?.Revision != activity.Revision || now - _idle.Value.ObservedAt > pollWindow)
                {
                    _idle = (now, activity.Revision, now);
                }
                else
                {
                    var current = _idle!.Value;
                    _idle = (current.Since, current.Revision, now);
                }

                reachDeadline = now - _idle!.Value.Since >= TimeSpan.FromMilliseconds(_policy.UnattendedTimeoutMs);
            }

            if (reachDeadline)
            {
                ObserveCleanupFailure(Close());
            }
        }
        finally
        {
            // ⚠️ 结束清理**必须**在 finally 里：观察内部的四条 return 路径（跳过/非空闲/到点/异常）
            // 都要清 `_observation` 并重排下一次，否则一个 `return` 漏掉就会让整条观察链停摆
            // （症状是"只查了一次活动，之后再无任何动作"）。
            FinishObservation();
        }
    }

    private void FinishObservation()
    {
        bool reschedule;
        lock (_gate)
        {
            _observing = false;
            _observation = null;
            reschedule = !_closing;
        }

        if (reschedule) Schedule(TimeSpan.FromMilliseconds(_policy.ActivityPollIntervalMs));
    }
}
