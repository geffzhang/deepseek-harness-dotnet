namespace Dsh.Session.Persistence.Jsonl;

using Dsh.Session.Format;

/// <summary>把同时进行的整代校验限制在上限之内（上游 <c>VerificationScheduler</c>）。</summary>
/// <remarks>
/// <para>
/// <b>它是"别让两个大校验同时抢 CPU"的旋钮。</b> 上游跑在 worker 线程上，所以限的是**并行度**；
/// 本仓没有 worker（<c>C167</c>），限的是**同时开始的数量**——一个在跑、其余排队。
/// 两者都保住了"排队这个语义是真的"：第二个调用者确实要等第一个让出。
/// </para>
/// <para>
/// <b>让出许可必须发生在 <c>finally</c> 里。</b> 校验失败、被取消、以及"操作体根本没跑"
/// 这三条路径都要把许可还回去；漏掉任何一条，槽位就永久少一个，症状是"跑了几个之后
/// 突然所有校验都卡住"——而那时没有任何异常。
/// </para>
/// </remarks>
public sealed class JsonlVerificationScheduler
{
    private readonly Lock _gate = new();
    private readonly LinkedList<TaskCompletionSource> _waiting = [];
    private readonly int _maxConcurrent;
    private int _active;

    /// <summary>建一个调度器。</summary>
    /// <param name="maxConcurrent">同时进行的上限（上游是 2，进程级）。</param>
    public JsonlVerificationScheduler(int maxConcurrent = 2)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxConcurrent, 1);
        _maxConcurrent = maxConcurrent;
    }

    /// <summary>当前真正在跑的数量（诊断与测试用）。</summary>
    public int Active
    {
        get
        {
            lock (_gate)
            {
                return _active;
            }
        }
    }

    /// <summary>当前排队等待许可的数量（诊断与测试用）。</summary>
    public int Waiting
    {
        get
        {
            lock (_gate)
            {
                return _waiting.Count;
            }
        }
    }

    /// <summary>拿到一个许可后跑一次操作，无论结果如何最后都还回去。</summary>
    /// <typeparam name="T">结果类型。</typeparam>
    /// <param name="operation">要跑的操作。</param>
    /// <param name="cancellationToken">取消（排队期间取消会立刻退出队列）。</param>
    /// <returns>操作的结果。</returns>
    public async Task<T> RunAsync<T>(Func<Task<T>> operation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);

        await AcquireAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            return await operation().ConfigureAwait(false);
        }
        finally
        {
            Release();
        }
    }

    private async Task AcquireAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        TaskCompletionSource? waiter = null;
        LinkedListNode<TaskCompletionSource>? node = null;
        lock (_gate)
        {
            if (_active < _maxConcurrent)
            {
                _active++;
            }
            else
            {
                waiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                node = _waiting.AddLast(waiter);
            }
        }

        if (waiter is null)
        {
            return;
        }

        // **不要用 `ContinueWith` 接这个 Task。** `ContinueWith` 不论前件是成功还是被取消都会
        // 让"续体任务"成功完成，于是取消会在这里被吞掉：调用方以为拿到了许可，
        // 进了 try 又被 `ThrowIfCancellationRequested` 打出来，`finally` 就把它从未拿到的
        // 许可还了回去——`_active` 因此变成负数，之后所有校验都少一个槽位。
        using var registration = cancellationToken.Register(() =>
        {
            lock (_gate)
            {
                // 已经不在队列里（被让到许可了）就什么都不做。
                if (node!.List is not null)
                {
                    _waiting.Remove(node);
                }
            }

            _ = waiter.TrySetCanceled(cancellationToken);
        });

        await waiter.Task.ConfigureAwait(false);
    }

    private void Release()
    {
        TaskCompletionSource? next = null;
        lock (_gate)
        {
            var head = _waiting.First;
            if (head is null)
            {
                _active--;
                return;
            }

            _waiting.RemoveFirst();
            next = head.Value;
        }

        // 让位不是"减一再加一"：许可直接转交给下一个等待者，槽位始终被占着。
        _ = next.TrySetResult();
    }
}

/// <summary>
/// 一份暂存或竞争中的当前世代的隔离校验（上游 <c>migration-verifier.ts</c> 与 <c>worker.ts</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>本仓没有 worker，校验直接跑在调用方线程上</b>（<c>C167</c>）。判据面（输入、输出的物理身份
/// 与摘要、错误的分类）一字不改；变的是"谁的线程被占住"——一份几百 MB 的日志做整代校验时，
/// 宿主会被卡住一段时间，而这段时长不会让任何一条用例变红。
/// </para>
/// <para>
/// <b><c>worker.ts</c> 不移植。</b> 它是那个 worker 的入口（56 行，解析 request、调校验、回消息），
/// 不是逻辑；本仓的"入口"就是下面这一次方法调用。
/// </para>
/// </remarks>
public sealed class JsonlCurrentGenerationVerifier(JsonlVerificationScheduler? scheduler = null)
{
    private static readonly JsonlVerificationScheduler Shared = new();

    private readonly JsonlVerificationScheduler _scheduler = scheduler ?? Shared;

    /// <summary>校验一份当前世代；一个追加尾巴可以存在且不会被校验。</summary>
    /// <param name="path">暂存或竞争中的当前世代路径。</param>
    /// <param name="compression">配置的物理编码。</param>
    /// <param name="expectedId">解码后的头里应有的会话 id。</param>
    /// <param name="expectedEventCount">解码后应有的**确切**事件条数。</param>
    /// <param name="expectedPrefix">已校验的物理前缀；给了就只核前缀。</param>
    /// <param name="cancellationToken">取消（排队期间有效；**校验本身一旦开始不可中断**，见 <c>C167</c>）。</param>
    /// <returns>校验通过那一刻的物理身份与摘要。</returns>
    public Task<JsonlVerifiedGeneration> VerifyAsync(
        string path,
        JsonlCompression compression,
        string expectedId,
        int expectedEventCount,
        JsonlExpectedPrefix? expectedPrefix = null,
        CancellationToken cancellationToken = default) =>
        _scheduler.RunAsync(
            () => JsonlGeneration.VerifyJsonlCurrentGenerationAsync(
                path,
                compression,
                expectedId,
                expectedEventCount,
                expectedPrefix),
            cancellationToken);
}
