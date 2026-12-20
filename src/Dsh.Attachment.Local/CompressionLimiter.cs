namespace Dsh.Attachment.Local;

/// <summary>实例级原生图像变换并发上限（上游 <c>attachment-local/src/compression-limiter.ts</c>）。</summary>
/// <remarks>
/// <b>与上游的差异：</b> JS 允许拒绝任意值（非 Error 会被 <c>compressionFailure</c> 包装成带
/// <c>cause</c> 的错误）；C# 只能抛出异常对象，<see cref="CompressionFailure"/> 保持异常原样返回；
/// 这是语言形状差，不是行为差（上游对 Error 也原样返回）。
/// </remarks>
public sealed class CompressionLimiter
{
    private readonly object _gate = new();
    private readonly Queue<Action> _waiting = new();
    private int _active;

    /// <summary>构造一个并发上限。</summary>
    /// <param name="concurrency">正的最大活跃任务数。</param>
    public CompressionLimiter(int concurrency)
    {
        if (concurrency < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(concurrency), concurrency, "concurrency must be positive");
        }

        Concurrency = concurrency;
    }

    /// <summary>最大活跃任务数。</summary>
    public int Concurrency { get; }

    /// <summary>保留 Error 拒绝并归一化非 Error 原因（上游 <c>compressionFailure</c>）。</summary>
    /// <param name="reason">压缩任务返回的拒绝原因。</param>
    /// <returns>可直接用于任务拒绝的异常。</returns>
    public static Exception CompressionFailure(Exception reason)
    {
        ArgumentNullException.ThrowIfNull(reason);
        return reason;
    }

    /// <summary>等实例槽位可用后执行一个任务（上游 <c>CompressionLimiter.run</c>）。</summary>
    /// <typeparam name="T">任务结果类型。</typeparam>
    /// <param name="task">占用一个槽位直到结算的压缩操作。</param>
    /// <returns>任务结果。</returns>
    public Task<T> RunAsync<T>(Func<Task<T>> task)
    {
        ArgumentNullException.ThrowIfNull(task);
        return Schedule(task);
    }

    /// <summary>等实例槽位可用后执行一个无返回值任务。</summary>
    /// <param name="task">占用一个槽位直到结算的操作。</param>
    /// <returns>任务完成。</returns>
    public async Task RunAsync(Func<Task> task)
    {
        ArgumentNullException.ThrowIfNull(task);
        _ = await Schedule(async () =>
        {
            await task().ConfigureAwait(false);
            return true;
        }).ConfigureAwait(false);
    }

    private Task<T> Schedule<T>(Func<Task<T>> task)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Action start;
        var runNow = false;
        lock (_gate)
        {
            start = () => _ = ExecuteAsync(task, completion);
            if (_active < Concurrency)
            {
                _active += 1;
                runNow = true;
            }
            else
            {
                _waiting.Enqueue(start);
            }
        }

        if (runNow)
        {
            start();
        }

        return completion.Task;
    }

    private async Task ExecuteAsync<T>(Func<Task<T>> task, TaskCompletionSource<T> completion)
    {
        try
        {
            await Task.Yield();
            var value = await task().ConfigureAwait(false);
            Release();
            completion.TrySetResult(value);
        }
        catch (Exception error)
        {
            Release();
            completion.TrySetException(CompressionFailure(error));
        }
    }

    private void Release()
    {
        Action? next = null;
        lock (_gate)
        {
            _active -= 1;
            if (_waiting.Count > 0)
            {
                next = _waiting.Dequeue();
                _active += 1;
            }
        }

        next?.Invoke();
    }
}
