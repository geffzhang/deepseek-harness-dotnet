namespace Dsh.Attachment.Local.Tests;

public sealed class SharedRequestTests
{
    [Fact]
    public async Task SharedRequest_CancellingOneWaiterKeepsTransformAliveForRemainingWaiter()
    {
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var shared = new SharedRequest<int>(async token =>
        {
            started.TrySetResult(token);
            return await release.Task.ConfigureAwait(false);
        });
        var transformToken = await started.Task;

        using var cancelled = new CancellationTokenSource();
        var cancelledWaiter = shared.WaitAsync(cancelled.Token);
        var survivingWaiter = shared.WaitAsync(CancellationToken.None);
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelledWaiter);
        Assert.False(transformToken.IsCancellationRequested);
        Assert.False(shared.IsAborted);

        release.SetResult(42);
        Assert.Equal(42, await survivingWaiter);
        Assert.True(shared.Promise.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task SharedRequest_CancellingOnlyWaiterAbortsUnderlyingTransform()
    {
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var shared = new SharedRequest<int>(async token =>
        {
            started.TrySetResult(token);
            await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
            return 1;
        });
        var transformToken = await started.Task;

        using var cancelled = new CancellationTokenSource();
        var waiter = shared.WaitAsync(cancelled.Token);
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiter);
        Assert.True(transformToken.IsCancellationRequested);
        Assert.True(shared.IsAborted);
    }

    [Fact]
    public async Task SharedRequest_PreservesFailureForEveryWaiterAndChecksCancellationFirst()
    {
        var error = new InvalidOperationException("transform failed");
        var shared = new SharedRequest<int>(_ => Task.FromException<int>(error));
        var first = await Assert.ThrowsAsync<InvalidOperationException>(
            () => shared.WaitAsync(CancellationToken.None));
        Assert.Same(error, first);

        using var signal = new CancellationTokenSource();
        var second = await Assert.ThrowsAsync<InvalidOperationException>(
            () => shared.WaitAsync(signal.Token));
        Assert.Same(error, second);

        var fresh = new SharedRequest<int>(async _ =>
        {
            await Task.Yield();
            return 3;
        });
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fresh.WaitAsync(cancelled.Token));
        Assert.Equal(3, await fresh.WaitAsync(CancellationToken.None));
    }
}
