namespace Dsh.AgentLoop;

using Dsh.Infra;
using Dsh.Session;

/// <summary>一个取消原因不是异常时，给"创建被中止"包的那一层（上游 <c>new Error(msg, { cause })</c>）。</summary>
/// <remarks>
/// <para>
/// <b>消息逐字是 <c>agent "&lt;id&gt;" creation aborted</c>。</b> 上游那一行是
/// <c>new Error(\`agent "${id}" creation aborted\`, { cause: signal.reason })</c>，
/// 判据直接比这句（<c>message: 'agent "pre-aborted-value-s" creation aborted'</c>）。
/// </para>
/// <para>
/// <b>只有非异常的原因才会走到这里。</b> 原因是异常时上游 <c>throw signal.reason</c>
/// 直接抛那个实例，根本不会造新错误——所以 <see cref="Cause"/> 里放的永远是"抛不出去的那种值"
/// （字符串、数字…）。这不是特例分支，是两条互斥的路：一条原样抛，一条包一层。
/// </para>
/// <para>
/// <b>不复用 <see cref="AggregateException"/>。</b> 它与本例无关；这里被点名是因为
/// 那是同一条纪律的另一个受害者：BCL 有些异常构造会改写你给的那句话，
/// 所以这里用最朴素的 <see cref="Exception"/> 子类并把消息原样传下去。
/// </para>
/// </remarks>
public sealed class AgentCreationAbortedException : Exception
{
    /// <summary>创建被中止。</summary>
    /// <param name="id">被创建的那个会话身份（出现在消息里）。</param>
    /// <param name="cause">取消原因原值。</param>
    public AgentCreationAbortedException(SessionId id, object? cause)
        : base($"agent \"{id}\" creation aborted") => Cause = cause;

    /// <summary>取消原因原值；可以是任意类型。</summary>
    public object? Cause { get; }
}

/// <summary>
/// 两个"可中止的等待"（上游 <c>raceAbort</c> / <c>raceAbortCall</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么要绕开 <see cref="CancellationToken"/> 直接等。</b> `await task.WaitAsync(token)`
/// 抛的是 <see cref="OperationCanceledException"/>，而上游这一片每一次中止都要
/// <b>把原因本身抛出去</b>（`rejects.toBe(reason)` 比的是实例）。所以这里自己挂一个
/// 非泛型的"中止任务"，谁先完成就抛谁的东西。
/// </para>
/// <para>
/// <b><see cref="RaceAsync{T}"/> 不等落败的那一半。</b> 上游 `Promise.race` 也是。
/// 差别只有一处：C# 里落败的那个任务如果后来失败了，异常没人观察，
/// 而 <c>Promise.race</c> 给两个分支都挂了处理函数。这条差异在 .NET 上不可观测
/// （未观察的任务异常默认不进崩溃路径），所以不改判据——但也不假装它不存在。
/// </para>
/// <para>
/// <b><see cref="CallAsync{T}"/> 多出来的那一格是"把丢掉的东西还回去"。</b>
/// 上游原本是 <c>Promise.resolve().then(operation)</c>：把同步抛折成 rejection，
/// 并且让操作在**当前同步段之后**才开始。本仓用一个 <see langword="try"/> 把同步抛
/// 折成 <see cref="Task.FromException"/>——同样的可观测结果，但不引入一次调度
/// （C# 的 <see langword="async"/> 方法本来就会把同步抛折进返回的任务）。
/// 真正要紧的是另一半：中止之后那个操作**照样会完成**，它产出的东西
/// （比如一个已经打开的写句柄）必须有人关掉，否则每取消一次就漏一个。
/// </para>
/// </remarks>
internal static class AbortRaces
{
    /// <summary>等 <paramref name="operation"/>，或者在中止时抛原因本身。</summary>
    /// <typeparam name="T">结果类型。</typeparam>
    /// <param name="operation">已经开始的操作。</param>
    /// <param name="signal">中止信号。</param>
    /// <param name="id">会话身份（只用于造兜底消息）。</param>
    /// <returns>操作的结果。</returns>
    internal static async Task<T> RaceAsync<T>(Task<T> operation, AbortSignal signal, SessionId id)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(signal);

        if (signal.IsAborted)
        {
            throw ToAbortError(signal, id);
        }

        var aborted = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnAbort() => aborted.TrySetException(ToAbortError(signal, id));

        // 已取消的令牌**立刻**回调（同步），所以"检查"与"挂载"之间没有窗口。
        // 这与上游 `signal.aborted` 检查之后再 addEventListener 是同一件事。
        using var registration = signal.Token.Register(OnAbort);

        // 先 `WhenAny` 再 await 赢家：`WhenAny` 自己不会把失败抛出来，
        // 直接 await 它会把"操作失败"读成"等待成功返回了那个任务"。
        return await (await Task.WhenAny(operation, aborted.Task).ConfigureAwait(false)).ConfigureAwait(false);
    }

    /// <summary>起一个可中止的操作；被中止后落地的结果交给 <paramref name="releaseAbandoned"/>。</summary>
    /// <typeparam name="T">结果类型。</typeparam>
    /// <param name="operation">操作本身（中止时<b>不会</b>被调用）。</param>
    /// <param name="signal">中止信号。</param>
    /// <param name="id">会话身份。</param>
    /// <param name="releaseAbandoned">操作在中止之后才完成时，用它回收产出的值。</param>
    /// <returns>操作的结果。</returns>
    internal static async Task<T> CallAsync<T>(
        Func<Task<T>> operation,
        AbortSignal signal,
        SessionId id,
        Action<T>? releaseAbandoned = null)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(signal);

        // 已经中止就**一次都不调** operation。上游把它写在
        // `Promise.resolve().then(operation)` 之前，顺序就是这条判据。
        if (signal.IsAborted)
        {
            throw ToAbortError(signal, id);
        }

        Task<T> pending;
        try
        {
            pending = operation();
        }
        catch (Exception error)
        {
            pending = Task.FromException<T>(error);
        }

        try
        {
            return await RaceAsync(pending, signal, id).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // "中止了"与"操作自己失败"要分开：只有前者才可能留下一个没人要的产物。
            // 操作自己失败时它什么都没产出，回收函数不该被叫（判据在
            // `AFailedOperationIsNotReleasedJustBecauseItWasAbandoned`）。
            if (signal.IsAborted && releaseAbandoned is not null)
            {
                _ = ReleaseAsync(pending, releaseAbandoned);
            }

            throw;
        }
    }

    /// <summary>把被中止的操作留下的值交给回收函数；操作失败时什么都不做。</summary>
    /// <typeparam name="T">结果类型。</typeparam>
    /// <param name="pending">被丢下的操作。</param>
    /// <param name="release">回收动作。</param>
    /// <returns>回收完成。</returns>
    /// <remarks>
    /// 对应上游 <c>void pending.then(releaseAbandoned, () => undefined)</c>：
    /// 只吞"操作失败"那一支；<paramref name="release"/> 自己抛错不吞（上游也不吞，
    /// 那个 rejection 会变成一条未处理的拒绝）。
    /// </remarks>
    private static async Task ReleaseAsync<T>(Task<T> pending, Action<T> release)
    {
        T value;
        try
        {
            value = await pending.ConfigureAwait(false);
        }
        catch (Exception)
        {
            return;
        }

        release(value);
    }

    /// <summary>把信号的原因翻译成本仓要抛的那一个异常。</summary>
    /// <param name="signal">中止信号。</param>
    /// <param name="id">会话身份。</param>
    /// <returns>原因本身（当它是异常时），否则是包了一层的那一个。</returns>
    /// <remarks>
    /// <b>这两个方向都必须留着。</b> 只包不抛会让"中止原因就是那个 <c>Error</c>"的判据
    /// 全部退化成比消息；只抛不包会让字符串原因根本抛不出去（C# 抛不了字符串）。
    /// </remarks>
    internal static Exception ToAbortError(AbortSignal signal, SessionId id) =>
        signal.Reason is Exception reason ? reason : new AgentCreationAbortedException(id, signal.Reason);
}
