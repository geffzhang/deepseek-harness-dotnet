namespace Dsh.Ai.Retry.Tests;

/// <summary>可取消的等待：两种结局，且边界输入不抛。</summary>
/// <remarks>
/// <b>负值与 NaN 一律当零。</b> 上游用 <c>setTimeout</c>，它对这两种输入是"立刻触发"；
/// 而 <see cref="Task.Delay(TimeSpan, CancellationToken)"/> 会抛
/// <see cref="ArgumentOutOfRangeException"/>。策略的 <c>maxDelayMs</c> 允许为零、
/// 抖动可以把延时压到零、而 <see cref="double.NaN"/> 在 <c>maxDelayMs: NaN</c>
/// 这类配置下是可达的——所以这条不是防御性编程，是对齐。
/// </remarks>
public sealed class RetryDelayTests
{
    [Fact]
    public async Task RunAsync_CompletesAfterTheDelay()
    {
        Assert.True(await RetryDelay.RunAsync(1, CancellationToken.None));
    }

    [Fact]
    public async Task RunAsync_ReturnsFalseWhenAlreadyCancelled()
    {
        using var source = new CancellationTokenSource();
        await source.CancelAsync();

        Assert.False(await RetryDelay.RunAsync(1_000, source.Token));
    }

    [Fact]
    public async Task RunAsync_ReturnsFalseWhenCancelledDuringTheWait()
    {
        using var source = new CancellationTokenSource();

        var wait = RetryDelay.RunAsync(60_000, source.Token);
        await source.CancelAsync();

        Assert.False(await wait);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    public async Task RunAsync_TreatsNonPositiveDelaysAsImmediate(double delayMs)
    {
        Assert.True(await RetryDelay.RunAsync(delayMs, CancellationToken.None));
    }

    /// <summary>
    /// 上界 <c>2_147_483_647</c> 是 Node 的定时器上限，而它恰好等于 <see cref="int.MaxValue"/>。
    /// 走 <c>Task.Delay(int, …)</c> 的重载差一就溢出；这条测试钉住"我们用 TimeSpan 重载"。
    /// </summary>
    [Fact]
    public async Task RunAsync_AcceptsTheLargestScheduledDelay()
    {
        using var source = new CancellationTokenSource();
        var wait = RetryDelay.RunAsync(2_147_483_647d, source.Token);
        await source.CancelAsync();

        Assert.False(await wait);
    }
}
