namespace Dsh.Cli;

/// <summary>正常完成与 Unix 信号处理器共用的进程退出控制器。</summary>
/// <remarks>
/// <para>
/// 两个入口语义不同，这是这一层全部的复杂度来源：
/// <see cref="ShutdownAsync"/> 是"我要退了，请体面地拆，拆完用这个码正常结束"；
/// <see cref="Interrupt"/> 是"我**现在**就要退"——第一次信号先拆一遍（拆完仍强退），
/// 第二次信号直接强退。两者都会连带"宽限期到点即强退"。
/// </para>
/// <para>
/// <b>为什么不是 <c>CancellationToken</c>。</b> 取消令牌只能表达"别干了"，表达不了
/// "别干了我还要强退，而且用**最早那个**退出码"。这里的退出码一旦定下就不再改
/// （重复调 <see cref="ShutdownAsync"/> 的第二个码被丢弃），这是上游刻意的行为。
/// </para>
/// </remarks>
public interface IProcessShutdown
{
    /// <summary>启动或汇入体面拆除，然后允许进程以 <paramref name="code"/> 自然结束。</summary>
    /// <param name="code">退出码；只有**第一次**调用给的码有效。</param>
    /// <returns>拆除 + 收尾都完成的任务；重复调用返回**同一个**任务实例。</returns>
    Task ShutdownAsync(int code);

    /// <summary>启动体面拆除后强退；若拆除已在跑，则立刻强退。</summary>
    /// <param name="code">强退用的退出码。</param>
    void Interrupt(int code);
}

/// <summary>关闭序列的工厂。</summary>
public static class ProcessShutdown
{
    /// <summary>体面拆除允许的宽限期（毫秒）。</summary>
    /// <remarks>上游同名常量；改它会改变"卡住多久算卡住"，所以由用例钉住。</remarks>
    public const int TimeoutMs = 5_000;

    /// <summary>围绕着应用拆除器建一个退出控制器。</summary>
    /// <param name="dispose">整个应用的拆除器，在静止点完成。</param>
    /// <param name="forceExit">立即退出进程；默认 <c>Environment.Exit</c>，可被测试替换。</param>
    /// <param name="complete">记录自然结束码；默认写 <see cref="Environment.ExitCode"/>，可被测试替换。</param>
    /// <param name="timeoutMs">强退前的宽限，可被测试替换。</param>
    /// <returns>正常调用会汇合、重复信号会升级的控制器。</returns>
    public static IProcessShutdown Create(
        Func<Task> dispose,
        Action<int>? forceExit = null,
        Action<int>? complete = null,
        int timeoutMs = TimeoutMs)
    {
        ArgumentNullException.ThrowIfNull(dispose);

        // 接缝在**创建时**取一次快照：上游在调用时读全局 setTimeout，
        // 但那种"调用时再读"会让同一次关闭序列里用上两种定时器。
        return new ShutdownController(
            dispose,
            forceExit ?? ForceExitProcess,
            complete ?? CompleteProcess,
            timeoutMs,
            CliInternals.Schedule,
            CliInternals.Timer);
    }

    private static void ForceExitProcess(int code) => Environment.Exit(code);

    private static void CompleteProcess(int code) => Environment.ExitCode = code;
}

/// <summary>状态机本体。</summary>
/// <remarks>
/// <para>
/// <b>与上游一一对应的五个状态</b>：<c>pending</c>（拆除任务，只赋一次）、
/// <c>timeout</c>（宽限句柄）、<c>completed</c>（自然收尾已发生）、
/// <c>forceExited</c>（强退已发生）、以及"这一次 start 是信号发起的"这个入参
/// （上游 <c>forceAfterDispose</c>）。
/// </para>
/// <para>
/// <b>门闩是必须的，不是保险。</b> 定时器回调在别的线程上；上游靠 JS 单线程免锁，
/// 这里不行。规矩只有一条：**状态转移在锁内，外部回调在锁外**——
/// 否则一旦 <c>forceExit</c> 是 <c>Environment.Exit</c>，进程就死在持锁点上。
/// </para>
/// </remarks>
internal sealed class ShutdownController : IProcessShutdown
{
    private readonly Lock _gate = new();
    private readonly Func<Task> _dispose;
    private readonly Action<int> _forceExit;
    private readonly Action<int> _complete;
    private readonly int _timeoutMs;
    private readonly Action<Action> _schedule;
    private readonly IShutdownTimer _timer;

    private Task? _pending;
    private IDisposable? _timeout;
    private bool _completed;
    private bool _forceExited;

    internal ShutdownController(
        Func<Task> dispose,
        Action<int> forceExit,
        Action<int> complete,
        int timeoutMs,
        Action<Action> schedule,
        IShutdownTimer timer)
    {
        _dispose = dispose;
        _forceExit = forceExit;
        _complete = complete;
        _timeoutMs = timeoutMs;
        _schedule = schedule;
        _timer = timer;
    }

    /// <inheritdoc />
    public Task ShutdownAsync(int code) => Start(code, forceAfterDispose: false);

    /// <inheritdoc />
    public void Interrupt(int code)
    {
        bool started;
        lock (_gate)
        {
            started = _pending is not null;
        }

        if (started)
        {
            ForceExitOnce(code);
            return;
        }

        // 上游 `void start(code, true)`：**丢弃**返回的任务。丢弃是安全的，
        // 因为这条链无论拆除成功与否都只会 TrySetResult，永不 fault——
        // 若它会 fault，这里就是一个 TPL 眼里"没人观察的异常"。
        _ = Start(code, forceAfterDispose: true);
    }

    private Task Start(int code, bool forceAfterDispose)
    {
        TaskCompletionSource completion;
        Task pending;
        lock (_gate)
        {
            if (_pending is not null) return _pending;

            // 先架表、再赋值：上游的语句顺序就是这两行。
            _timeout = _timer.Arm(TimeSpan.FromMilliseconds(_timeoutMs), () => ForceExitOnce(code));
            completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending = completion.Task;
            pending = _pending;
        }

        // 赋值之后才排拆除：`dispose` 里若再调 ShutdownAsync，必须汇入同一个任务。
        // 上游这一步顺带由"微任务晚一轮"保证；本仓显式保证，因为它承重。
        // 丢弃这个任务是有意的：它只会 TrySetResult、永不 fault，完成信号走 completion。
        _schedule(() => { _ = DisposeThenFinishAsync(completion, code, forceAfterDispose); });

        return pending;
    }

    private async Task DisposeThenFinishAsync(TaskCompletionSource completion, int code, bool forceAfterDispose)
    {
        try
        {
            await _dispose().ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 上游 `.then(onFulfilled, onRejected)`：拒绝原因**不解释**，只决定"强退"。
            // 不记日志、不包装——这一层的契约里没有"报告为什么拆不掉"，
            // 那份报告是 startup-diagnostics 的事（B4 剩余）。
            ForceExitOnce(code);
            completion.TrySetResult();
            return;
        }

        if (forceAfterDispose) ForceExitOnce(code);
        else CompleteOnce(code);

        completion.TrySetResult();
    }

    private void ForceExitOnce(int code)
    {
        lock (_gate)
        {
            if (_forceExited) return;
            _forceExited = true;
            ClearTimeoutLocked();
        }

        // 锁外：默认实现是 Environment.Exit，它会终结进程，不该持锁进去。
        _forceExit(code);
    }

    private void CompleteOnce(int code)
    {
        lock (_gate)
        {
            // 已强退就不再"自然结束"：退出码只能有一个来源。
            if (_completed || _forceExited) return;
            _completed = true;
            ClearTimeoutLocked();
        }

        _complete(code);
    }

    private void ClearTimeoutLocked()
    {
        // 上游这里有个 `if (timeout !== undefined)`；.NET 里句柄可能本来就空（从未架表）。
        _timeout?.Dispose();
        _timeout = null;
    }
}
