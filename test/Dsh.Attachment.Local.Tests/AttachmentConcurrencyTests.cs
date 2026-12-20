namespace Dsh.Attachment.Local.Tests;

public sealed class AttachmentConcurrencyTests
{
    [Fact]
    public async Task CompressionLimiter_EnforcesFifoConcurrencyAndReleasesOnCompletion()
    {
        var limiter = new CompressionLimiter(2);
        Assert.Equal(2, limiter.Concurrency);
        var gates = Enumerable.Range(0, 3)
            .Select(_ => new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously))
            .ToArray();
        var started = Enumerable.Range(0, 3)
            .Select(_ => new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously))
            .ToArray();
        var startOrder = new List<int>();
        var active = 0;
        var maxActive = 0;
        var gate = new object();

        Task<int> Run(int index) => limiter.RunAsync(async () =>
        {
            lock (gate)
            {
                startOrder.Add(index);
                maxActive = Math.Max(maxActive, Interlocked.Increment(ref active));
            }

            started[index].TrySetResult(true);
            await gates[index].Task.ConfigureAwait(false);
            Interlocked.Decrement(ref active);
            return index;
        });

        var first = Run(0);
        var second = Run(1);
        var third = Run(2);

        await started[0].Task;
        await started[1].Task;
        Assert.False(started[2].Task.IsCompleted);
        Assert.Equal([0, 1], startOrder.Order().ToArray());

        gates[0].SetResult(true);
        Assert.Equal(0, await first);
        await started[2].Task;
        gates[1].SetResult(true);
        gates[2].SetResult(true);
        Assert.Equal(1, await second);
        Assert.Equal(2, await third);
        Assert.Equal([0, 1, 2], startOrder.Order().ToArray());
        Assert.Equal(2, maxActive);
        Assert.Equal(0, active);
    }

    [Fact]
    public async Task CompressionLimiter_PreservesExceptionAndSlotAfterFailureForBothOverloads()
    {
        var limiter = new CompressionLimiter(1);
        var failure = new InvalidOperationException("encoder failed");
        Assert.Same(failure, CompressionLimiter.CompressionFailure(failure));

        var first = await Assert.ThrowsAsync<InvalidOperationException>(
            () => limiter.RunAsync<int>(() => Task.FromException<int>(failure)));
        Assert.Same(failure, first);
        Assert.Equal(7, await limiter.RunAsync(() => Task.FromResult(7)));

        var voidFailure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => limiter.RunAsync(() => Task.FromException(failure)));
        Assert.Same(failure, voidFailure);
        var ran = false;
        await limiter.RunAsync(() =>
        {
            ran = true;
            return Task.CompletedTask;
        });
        Assert.True(ran);
        Assert.Throws<ArgumentOutOfRangeException>(() => new CompressionLimiter(0));
    }
}
