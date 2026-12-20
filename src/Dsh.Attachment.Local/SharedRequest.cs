namespace Dsh.Attachment.Local;

/// <summary>多个调用方共享的在途请求，取消只作用于放弃的调用方（上游 <c>index.ts::SharedRequest</c>）。</summary>
/// <typeparam name="T">共享任务结果类型。</typeparam>
internal sealed class SharedRequest<T>
{
    private readonly object _gate = new();
    private readonly CancellationTokenSource _controller = new();
    private readonly Task<T> _promise;
    private bool _settled;
    private int _waiters;

    public SharedRequest(Func<CancellationToken, Task<T>> start)
    {
        ArgumentNullException.ThrowIfNull(start);
        _promise = RunAsync(start);
    }

    public Task<T> Promise => _promise;

    public bool IsAborted => _controller.IsCancellationRequested;

    private async Task<T> RunAsync(Func<CancellationToken, Task<T>> start)
    {
        try
        {
            return await start(_controller.Token).ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
            {
                _settled = true;
            }
        }
    }

    public Task<T> WaitAsync(CancellationToken signal)
    {
        signal.ThrowIfCancellationRequested();
        lock (_gate)
        {
            _waiters += 1;
        }

        if (!signal.CanBeCanceled)
        {
            return WaitWithoutSignalAsync();
        }

        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var released = 0;
        void ReleaseOnce(bool cancelled)
        {
            if (Interlocked.Exchange(ref released, 1) == 0)
            {
                Release(cancelled);
            }
        }

        void OnAbort()
        {
            ReleaseOnce(true);
            completion.TrySetCanceled(signal);
        }

        var registration = signal.Register(OnAbort);
        _ = CompleteWithSignalAsync();
        return completion.Task;

        async Task CompleteWithSignalAsync()
        {
            try
            {
                var value = await _promise.ConfigureAwait(false);
                registration.Dispose();
                ReleaseOnce(false);
                completion.TrySetResult(value);
            }
            catch (Exception error)
            {
                registration.Dispose();
                ReleaseOnce(false);
                completion.TrySetException(CompressionLimiter.CompressionFailure(error));
            }
        }
    }

    private async Task<T> WaitWithoutSignalAsync()
    {
        try
        {
            return await _promise.ConfigureAwait(false);
        }
        finally
        {
            Release(false);
        }
    }

    private void Release(bool cancelled)
    {
        var abort = false;
        lock (_gate)
        {
            _waiters -= 1;
            if (cancelled && _waiters == 0 && !_settled)
            {
                abort = true;
            }
        }

        if (abort)
        {
            _controller.Cancel();
        }
    }
}
