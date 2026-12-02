namespace Dsh.Acp.Tests;

public sealed class AcpConfigSerializerTests
{
    [Fact]
    public async Task T307TheSameSessionRunsConfigChangesInOrder()
    {
        var serializer = new AcpConfigSerializer();
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var order = new List<string>();

        var first = serializer.RunAsync("sess_a", async () =>
        {
            order.Add("first-start");
            firstEntered.TrySetResult();
            await releaseFirst.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            order.Add("first-end");
            return 1;
        });
        await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        var second = serializer.RunAsync("sess_a", () =>
        {
            order.Add("second");
            return Task.FromResult(2);
        });

        await Task.Delay(50);
        Assert.False(second.IsCompleted);
        Assert.Equal(["first-start"], order);
        releaseFirst.TrySetResult();
        Assert.Equal(1, await first.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(2, await second.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(["first-start", "first-end", "second"], order);
    }

    [Fact]
    public async Task T308DifferentSessionsDoNotShareTheConfigGate()
    {
        var serializer = new AcpConfigSerializer();
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var first = serializer.RunAsync("sess_a", async () =>
        {
            firstEntered.TrySetResult();
            await releaseFirst.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            return 1;
        });
        await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        var second = serializer.RunAsync("sess_b", () => Task.FromResult(2));

        Assert.Equal(2, await second.WaitAsync(TimeSpan.FromSeconds(2)));
        releaseFirst.TrySetResult();
        Assert.Equal(1, await first.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task T309AFailedConfigChangeReleasesTheSessionGate()
    {
        var serializer = new AcpConfigSerializer();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            serializer.RunAsync<int>("sess_a", () =>
                Task.FromException<int>(new InvalidOperationException("bad config"))));

        Assert.Equal(7, await serializer.RunAsync("sess_a", () => Task.FromResult(7))
            .WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task T310TheSessionGateCanBeReenteredAfterACommittedChange()
    {
        var serializer = new AcpConfigSerializer();

        var first = await serializer.RunAsync("sess_a", () => Task.FromResult(1))
            .WaitAsync(TimeSpan.FromSeconds(2));
        var second = await serializer.RunAsync("sess_a", () => Task.FromResult(2))
            .WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Equal(1, first);
        Assert.Equal(2, second);
    }
}
