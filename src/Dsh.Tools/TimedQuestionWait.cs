using Dsh.Infra;

namespace Dsh.Tools;

/// <summary>
/// 一次前台问题等待，只在没有回答界面持有时由 Host 计时
/// （上游 <c>interaction/user-questions/src/timed-wait.ts</c> 的 <c>TimedQuestionWait</c>）。
/// </summary>
/// <remarks>
/// <b>⚠️ 认领（claim）会暂停宿主时钟。</b> 有回答界面正在展示时不能因为"用户还没答"就超时——
/// 所以只要有认领，定时器就拆掉；<b>最后一个</b>认领释放后按剩余时间重新计。这正是
/// "用户在多端同时看着同一个问题"时的正确行为：关掉一个界面不该让别的界面上的问题立刻过期。
/// <para>
/// <b>⚠️ 重新计时用的是剩余时长，不是重新给一遍全长。</b> 判据钉的是这一点：认领期间过掉的时间
/// 照样扣掉，释放后只剩 <c>deadline - now</c>。
/// </para>
/// <para>
/// <b>⚠️ 父取消只结束这个等待，不取消父本身。</b> 调用方的 Turn 结束了，本等待跟着结束
/// （原因取父的原因）；但本等待自己到期时，父必须是完好的——反向传播会让一次超时炸掉整条 Turn。
/// </para>
/// <para>
/// <b>⚠️ 已取消或已到期的等待不接受认领。</b> 认领流立刻以"已完成"结束，且不留下定时器。
/// </para>
/// <para>
/// <b>形状差：时间源注入。</b> 上游用全局 <c>Date.now()</c>／<c>setTimeout</c>，判据靠
/// <c>vi.useFakeTimers()</c> 拦截；C# 没有可拦截的全局定时器，改用注入的
/// <see cref="TimeProvider"/>（本仓 <c>ManualTime</c> 夹具的先例），语义等价且判据确定。
/// </para>
/// </remarks>
public sealed class TimedQuestionWait
{
    private readonly TimeProvider _time;
    private readonly AbortController _controller = new();
    private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly HashSet<Action> _claims = [];
    private readonly object _gate = new();
    private readonly Exception _timeout;
    private readonly AbortSignal? _parent;
    private readonly CancellationTokenRegistration _parentRegistration;
    private ITimer? _timer;

    /// <summary>创建一次前台等待。</summary>
    /// <param name="deadline">没有客户端持有时使用的宿主时钟死线（UTC）。</param>
    /// <param name="parent">调用 Turn 的取消信号；可为 <see langword="null"/>。</param>
    /// <param name="timeout">无人应答时用来结束等待的业务错误。</param>
    /// <param name="time">时间与定时器来源。</param>
    public TimedQuestionWait(DateTimeOffset deadline, AbortSignal? parent, Exception timeout, TimeProvider time)
    {
        Deadline = deadline;
        _timeout = timeout;
        _time = time;

        if (parent is not null)
        {
            _parent = parent;
            _parentRegistration = parent.Token.Register(ParentAborted);
            if (parent.IsAborted)
            {
                ParentAborted();
            }
            else
            {
                Schedule();
            }
        }
        else
        {
            Schedule();
        }
    }

    /// <summary>宿主时钟死线（UTC）。</summary>
    public DateTimeOffset Deadline { get; }

    /// <summary>与前台瀑布共享、但不与调用 Turn 共享的取消信号。</summary>
    public AbortSignal Signal => _controller.Signal;

    /// <summary>在被取消、到期或处置时完成。</summary>
    public Task Done => _completion.Task;

    private void ParentAborted() => Close(_parent?.Reason);

    private void Schedule()
    {
        lock (_gate)
        {
            _timer?.Dispose();
            _timer = null;
            if (Signal.IsAborted || _claims.Count > 0)
            {
                return;
            }

            var remaining = Deadline - _time.GetUtcNow();
            if (remaining < TimeSpan.Zero)
            {
                remaining = TimeSpan.Zero;
            }

            _timer = _time.CreateTimer(_ => Close(_timeout), null, remaining, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>
    /// 为一个回答界面持有等待，直到它的流关闭或问题结束。
    /// </summary>
    /// <param name="signal">这条业务流的取消生命周期。</param>
    /// <returns>一帧剩余时长；完成时释放认领。</returns>
    public async IAsyncEnumerable<RemainingFrame> AttachAsync(AbortSignal signal)
    {
        if (signal.IsAborted || Signal.IsAborted)
        {
            yield break;
        }

        if (_claims.Count == 0 && _time.GetUtcNow() >= Deadline)
        {
            Close(_timeout);
            yield break;
        }

        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Release()
        {
            lock (_gate)
            {
                if (!_claims.Remove(Release))
                {
                    return;
                }
            }

            ended.TrySetResult();
            Schedule();
        }

        lock (_gate)
        {
            _claims.Add(Release);
        }

        using var signalRegistration = signal.Token.Register(Release);
        using var selfRegistration = Signal.Token.Register(Release);
        Schedule();

        try
        {
            var remaining = Deadline - _time.GetUtcNow();
            yield return new RemainingFrame(remaining < TimeSpan.Zero ? TimeSpan.Zero : remaining);
            await ended.Task.ConfigureAwait(false);
        }
        finally
        {
            Release();
        }
    }

    /// <summary>释放定时器、父取消与所有客户端认领。</summary>
    /// <param name="reason">交给前台瀑布的取消原因。</param>
    public void Close(object? reason)
    {
        if (Signal.IsAborted)
        {
            return;
        }

        lock (_gate)
        {
            _timer?.Dispose();
            _timer = null;
        }

        if (_parent is not null)
        {
            _parentRegistration.Dispose();
        }

        _controller.Abort(reason ?? new OperationCanceledException());
        _completion.TrySetResult();
    }
}

/// <summary>认领流的一帧（上游 <c>{ remainingMs }</c>）。</summary>
/// <param name="Remaining">距离死线的剩余时长（已夹到非负）。</param>
public sealed record RemainingFrame(TimeSpan Remaining);
