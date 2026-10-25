namespace Dsh.Infra;

/// <summary>一次"空闲超时"的完整事实：能力自有的码，加上耗尽的那个截止时间。</summary>
/// <remarks>
/// <para>
/// <b>为什么是一个专门的异常类型而不是 <see cref="TimeoutException"/>：</b>
/// 这里发生的超时**不是"某个操作慢了"**，而是"provider 在一次流读取里超过
/// <c>streamIdleTimeoutMs</c> 一个字节都没发"。后者是可重试的传输层事实
/// （<c>TIMEOUT</c> 在默认可重试集合里），而前者可能是本地 CPU 慢。
/// 用同一个类型会让适配器在 <c>catch</c> 里分不清该归成 <c>TIMEOUT</c> 还是 <c>TRANSPORT</c>。
/// </para>
/// <para>
/// <b><see cref="Code"/> 必须由能力自己给。</b> 上游的 <c>timeoutOf(x, code)</c> 要求
/// 码精确匹配才认——这是为了区分"我这一层的超时"与"嵌套的某一层更早声明的超时"。
/// 本仓把码放进异常本身，判据从"查信号的 reason 再比对"变成"<c>is</c> 加字符串比较"。
/// </para>
/// </remarks>
public sealed class IdleTimeoutException : Exception
{
    /// <summary>构造一次空闲超时。</summary>
    /// <param name="code">声明这个截止时间的那个能力自有的码（例如 <c>MESSAGES_IDLE</c>）。</param>
    /// <param name="timeoutMs">耗尽的空闲间隔。</param>
    public IdleTimeoutException(string code, int timeoutMs)
        : base($"{code} after {timeoutMs}ms")
    {
        ArgumentNullException.ThrowIfNull(code);
        Code = code;
        TimeoutMs = timeoutMs;
    }

    /// <summary>声明这个截止时间的那个能力自有的码。</summary>
    public string Code { get; }

    /// <summary>耗尽的空闲间隔（毫秒）。</summary>
    public int TimeoutMs { get; }
}

/// <summary>
/// 围绕"一次未完成的迭代器索取"可重新计时的空闲看门狗。
/// </summary>
/// <remarks>
/// <para>
/// <b>计时器只在 <see cref="NextAsync{T}"/> 未完成期间存在。</b> 这是它与"整条流的死线"
/// 的区别：消费方思考、渲染、落盘的时间不算 provider 的空闲时间。
/// 一条要跑十分钟、但每次都及时吐字节的流不该被超时打断；而一个握住了 socket
/// 却一个字节都不发的连接应当在五分钟时就断掉。
/// </para>
/// <para>
/// <b>截止时间负责结束那次索取，即使被等的代码根本不看取消。</b>
/// 真实世界里 HTTP 响应体的读取可以永久挂起（.NET 的 <c>HttpClient</c> 同样会在
/// abort 落在一次进行中的 body read 上时丢掉异常）。如果等迭代器自己观察信号，
/// 调用方就会**在自己的死线之后继续等下去**——那样这个看门狗等于没写。
/// 所以 <see cref="NextAsync{T}"/> 是把 <c>MoveNextAsync</c> 与一条"已超时"任务赛跑，
/// 谁先完成就用谁；被抛下的那次索取**由上游信号负责释放**，本类不 <c>await</c> 它。
/// </para>
/// <para>
/// <b>被抛下的索取不许 <c>await</c>：</b> C# 的异步迭代器把"自己的 return"
/// 排在未完成的 <c>MoveNextAsync</c> 之后（与 JS 的 <c>AsyncGenerator</c> 同一个机制）。
/// 于是"等它收尾"会把已经定下来的结局重新挂回那次永不到来的索取上。
/// 适配器在 <c>finally</c> 里只做 <c>_ = iterator.DisposeAsync()</c> 式的脱手，
/// 不 <c>await</c>。
/// </para>
/// <para>
/// <b><see cref="Dispose"/> 清计时器但**不**结束未完成的索取。</b> 上游的注释把这条
/// 写得很清楚，理由是"处置"只表达"别再计时了"，不表达"这次索取现在有结果了"。
/// 让它顺带结掉索取，会让一条正常退出的流在收尾阶段多出一条伪造的超时。
/// </para>
/// </remarks>
public sealed class IdleWatchdog : IDisposable
{
    /// <summary>Node 的 <c>setTimeout</c> 在不被夹到 1 毫秒的前提下能接受的最大延迟。</summary>
    /// <remarks>
    /// 上游是 Node 进程，超过这个值 <c>setTimeout</c> 会**悄悄**变成 1 毫秒——
    /// 那不是"等很久"，那是"立刻超时"，而且没有任何报错。本仓的时间源没有这个缺陷，
    /// 但上界照抄：它是一个配置值的合法性判据，两个实现应当在同一个地方拒绝同一个输入。
    /// </remarks>
    public const int MaxTimerDelayMs = 2_147_483_647;

    private readonly int _timeoutMs;
    private readonly TimeProvider _time;
    private readonly CancellationTokenSource _timeout = new();
    private readonly CancellationTokenSource _signal;
    private readonly TaskCompletionSource<bool> _elapsed =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private ITimer? _timer;
    private bool _outstanding;
    private bool _disposed;

    private IdleWatchdog(CancellationToken upstream, int timeoutMs, string code, TimeProvider time)
    {
        _timeoutMs = timeoutMs;
        _time = time;
        Code = code;
        _signal = CancellationTokenSource.CreateLinkedTokenSource(upstream, _timeout.Token);
        _ = _timeout.Token.Register(
            static state =>
            {
                var (watchdog, reason) = ((IdleWatchdog, IdleTimeoutException))state!;
                watchdog._elapsed.TrySetException(reason);
            },
            (this, new IdleTimeoutException(code, timeoutMs)),
            useSynchronizationContext: false);

        // 超时与"迭代器恰好同时完成"会赛出 move 胜的那一支，那时没有任何人 await
        // `_elapsed`。一条故障任务没人观察，会在 GC 时才通过
        // `TaskScheduler.UnobservedTaskException` 浮出来——症状是"测试跑完了才报一个无关的错"。
        // 在这里一次性把它标成已观察；观察不影响 await 仍然抛出同一条异常。
        _ = _elapsed.Task.ContinueWith(
            static task => _ = task.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    /// <summary>这个看门狗声明的能力自有码。</summary>
    public string Code { get; }

    /// <summary>稳定信号：上游取消或本看门狗超时时触发。**只通知，不替调用方停止工作。**</summary>
    public CancellationToken Signal => _signal.Token;

    /// <summary>是否已经因为空闲超时而结束（用于把捕获值归成 <c>TIMEOUT</c> 而不是 <c>ABORTED</c>）。</summary>
    public bool HasElapsed => _timeout.IsCancellationRequested;

    /// <summary>创建一个看门狗。</summary>
    /// <param name="upstream">调用方的取消，融合进 <see cref="Signal"/>。</param>
    /// <param name="timeoutMs">正的有限空闲间隔（毫秒）。</param>
    /// <param name="code">能力自有的码。</param>
    /// <param name="time">时间源；省略用 <see cref="TimeProvider.System"/>。</param>
    /// <returns>看门狗；用完必须 <see cref="Dispose"/>。</returns>
    /// <exception cref="ArgumentOutOfRangeException">间隔不是正数或超过 <see cref="MaxTimerDelayMs"/>。</exception>
    /// <exception cref="ArgumentNullException"><paramref name="code"/> 为空。</exception>
    public static IdleWatchdog Create(
        CancellationToken upstream,
        int timeoutMs,
        string code,
        TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(code);
        if (timeoutMs <= 0 || timeoutMs > MaxTimerDelayMs)
        {
            throw new ArgumentOutOfRangeException(
                nameof(timeoutMs),
                timeoutMs,
                $"idleWatchdog timeoutMs must be a positive integer no greater than {MaxTimerDelayMs}");
        }

        return new IdleWatchdog(upstream, timeoutMs, code, time ?? TimeProvider.System);
    }

    /// <summary>在计时器武装的状态下索取迭代器的下一个值。</summary>
    /// <typeparam name="T">元素类型。</typeparam>
    /// <param name="iterator">代表 provider 进展的迭代器。</param>
    /// <returns>迭代器的下一个结果。</returns>
    /// <exception cref="IdleTimeoutException">空闲间隔先耗尽。</exception>
    /// <exception cref="ObjectDisposedException">看门狗已处置。</exception>
    /// <exception cref="InvalidOperationException">上一次索取还没结束。</exception>
    /// <remarks>
    /// <b>只有本看门狗的截止时间会结束这次索取。</b> 上游取消通过 <see cref="Signal"/>
    /// 抵达迭代器，不会缩短这里的等待——这一点与"取消应当立刻返回"的直觉相反，
    /// 但它是刻意的：取消的正确终点是"迭代器观察信号后自己结束"，而不是"看门狗替它撒谎说已经结束"。
    /// </remarks>
    public async ValueTask<bool> NextAsync<T>(IAsyncEnumerator<T> iterator)
    {
        ArgumentNullException.ThrowIfNull(iterator);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_outstanding)
        {
            throw new InvalidOperationException("idleWatchdog NextAsync is already outstanding");
        }

        _outstanding = true;
        Arm();
        try
        {
            var move = iterator.MoveNextAsync().AsTask();
            if (await Task.WhenAny(move, _elapsed.Task).ConfigureAwait(false) == move)
            {
                return await move.ConfigureAwait(false);
            }

            // 让完成源把它那条异常抛出来（而不是在这里重新构造一个），
            // 这样"超时的事实"只有一个来源。
            await _elapsed.Task.ConfigureAwait(false);
            return false; // 不可达：_elapsed 只以异常完成。
        }
        finally
        {
            Disarm();
            _outstanding = false;
        }
    }

    /// <summary>在"有进展但没产出迭代器值"的传输活动之后重新计时；否则什么也不做。</summary>
    /// <remarks>
    /// 唯一的调用点是 SSE 心跳注释：一个 <c>: ping</c> 帧不产出事件，
    /// 但它证明连接是活的。不重新计时的话，一条安静但健康的流会在第一个心跳间隔之后就断。
    /// </remarks>
    public void Pulse()
    {
        if (_disposed || !_outstanding)
        {
            return;
        }

        Arm();
    }

    /// <summary>清掉已武装的计时器。可重复调用。</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Disarm();
        _signal.Dispose();
        _timeout.Dispose();
    }

    private void Arm()
    {
        Disarm();
        _timer = _time.CreateTimer(
            static state => ((CancellationTokenSource)state!).Cancel(),
            _timeout,
            TimeSpan.FromMilliseconds(_timeoutMs),
            Timeout.InfiniteTimeSpan);
    }

    private void Disarm()
    {
        _timer?.Dispose();
        _timer = null;
    }
}
