namespace Dsh.Ai.DeepSeek.Tests;

using Dsh.Infra;

/// <summary>空闲看门狗：计时只在一次索取未完成期间存在。</summary>
public sealed class WatchdogTests
{
    private static IAsyncEnumerator<int> Of(params int[] values) => Values(values).GetAsyncEnumerator();

    private static async IAsyncEnumerable<int> Values(int[] values)
    {
        foreach (var value in values)
        {
            yield return value;
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }

    private static IAsyncEnumerator<int> Hanging() => Never().GetAsyncEnumerator();

    private static async IAsyncEnumerable<int> Never()
    {
        await Task.Delay(TimeSpan.FromSeconds(30)).ConfigureAwait(false);
        yield return 1;
    }

    [Fact]
    public async Task NextAsync_ReturnsValuesAndCompletion()
    {
        using var watchdog = IdleWatchdog.Create(CancellationToken.None, 5_000, "IDLE");
        var enumerator = Of(1, 2);

        Assert.True(await watchdog.NextAsync(enumerator));
        Assert.Equal(1, enumerator.Current);
        Assert.True(await watchdog.NextAsync(enumerator));
        Assert.Equal(2, enumerator.Current);
        Assert.False(await watchdog.NextAsync(enumerator));
        Assert.False(watchdog.HasElapsed);
    }

    [Fact]
    public async Task NextAsync_ThrowsWhenIdleIntervalElapses()
    {
        using var watchdog = IdleWatchdog.Create(CancellationToken.None, 40, "MESSAGES_IDLE");

        var error = await Assert.ThrowsAsync<IdleTimeoutException>(() => watchdog.NextAsync(Hanging()).AsTask());

        Assert.Equal("MESSAGES_IDLE", error.Code);
        Assert.Equal(40, error.TimeoutMs);
        Assert.True(watchdog.HasElapsed);
        Assert.True(watchdog.Signal.IsCancellationRequested);
    }

    [Fact]
    public async Task Signal_ForwardsUpstreamCancellation()
    {
        using var upstream = new CancellationTokenSource();
        using var watchdog = IdleWatchdog.Create(upstream.Token, 5_000, "IDLE");

        await upstream.CancelAsync();

        Assert.True(watchdog.Signal.IsCancellationRequested);
        // 上游取消不算空闲超时：这两件事在适配器里被归成不同的码。
        Assert.False(watchdog.HasElapsed);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Create_RejectsInvalidTimeout(int timeoutMs)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => IdleWatchdog.Create(CancellationToken.None, timeoutMs, "IDLE"));
    }

    [Fact]
    public void Create_AcceptsLargestIntDelay()
    {
        // 上界与 `int.MaxValue` 相等，所以对 `int` 入参它永远不成立——
        // 这条校验留着是为了与上游的 double 入参保持同一份判据（那边 1e10 是可能的）。
        // 这里把"最大合法值确实被接受"钉住，而不是留一个测不到的分支。
        using var watchdog = IdleWatchdog.Create(CancellationToken.None, int.MaxValue, "IDLE");

        Assert.Equal(int.MaxValue, IdleWatchdog.MaxTimerDelayMs);
    }

    [Fact]
    public void Create_RejectsNullCode()
    {
        Assert.Throws<ArgumentNullException>(
            () => IdleWatchdog.Create(CancellationToken.None, 1_000, null!));
    }

    [Fact]
    public void Pulse_BeforeAnyDemandIsNoOp()
    {
        using var watchdog = IdleWatchdog.Create(CancellationToken.None, 5_000, "IDLE");

        watchdog.Pulse();

        Assert.False(watchdog.HasElapsed);
    }

    [Fact]
    public void Dispose_IsIdempotent()
    {
        var watchdog = IdleWatchdog.Create(CancellationToken.None, 5_000, "IDLE");

        watchdog.Dispose();
        watchdog.Dispose();
    }

    [Fact]
    public async Task NextAsync_RejectsUseAfterDispose()
    {
        var watchdog = IdleWatchdog.Create(CancellationToken.None, 5_000, "IDLE");
        watchdog.Dispose();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => watchdog.NextAsync(Of(1)).AsTask());
    }

    [Fact]
    public async Task NextAsync_RejectsConcurrentDemand()
    {
        using var watchdog = IdleWatchdog.Create(CancellationToken.None, 200, "IDLE");
        var enumerator = Hanging();

        var first = watchdog.NextAsync(enumerator).AsTask();
        await Assert.ThrowsAsync<InvalidOperationException>(() => watchdog.NextAsync(enumerator).AsTask());

        // 让第一次索取以超时收场，避免留下一条无人观察的故障任务。
        await Assert.ThrowsAsync<IdleTimeoutException>(() => first);
    }

    [Fact]
    public void TimeoutException_DescribesItself()
    {
        var error = new IdleTimeoutException("MESSAGES_IDLE", 300_000);

        Assert.Equal("MESSAGES_IDLE after 300000ms", error.Message);
    }
}
