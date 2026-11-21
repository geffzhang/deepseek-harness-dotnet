using Dsh.Infra;
using Dsh.TestSupport.Time;

namespace Dsh.Tools.Tests;

/// <summary>
/// 前台问题等待判据（上游 <c>interaction/user-questions/tests/timed-wait.spec.ts</c> 7 条全落）。
/// </summary>
/// <remarks>
/// <b>⚠️ 形状差：时间源注入。</b> 上游靠 <c>vi.useFakeTimers()</c> 拦截全局 <c>setTimeout</c>/
/// <c>Date.now()</c>；C# 没有可拦截的全局定时器，改用注入的 <see cref="TimeProvider"/>——
/// 本仓 <see cref="ManualTime"/> 夹具只在拨表时触发计时器，判据因此是**确定性**的。
/// </remarks>
public sealed class TimedQuestionWaitTests
{
    private static readonly DateTimeOffset Base = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private sealed record Setup(TimedQuestionWait Wait, ManualTime Time, Exception Timeout);

    private static Setup Start(AbortSignal? parent = null)
    {
        var time = new ManualTime();
        var timeout = new InvalidOperationException("question timed out");
        var wait = new TimedQuestionWait(time.GetUtcNow() + TimeSpan.FromSeconds(5), parent, timeout, time);
        return new Setup(wait, time, timeout);
    }

    [Fact]
    public async Task ExpiresWithNoAnswerUiAndReleasesItsTimer()
    {
        var (wait, time, timeout) = Start();

        time.Advance(TimeSpan.FromMilliseconds(4_999));
        Assert.False(wait.Signal.IsAborted);

        time.Advance(TimeSpan.FromMilliseconds(1));
        await wait.Done;
        Assert.Same(timeout, wait.Signal.Reason);
    }

    [Fact]
    public async Task KeepsAClaimedWaitOpenBeyondTheDeadlineAndExpiresAfterTheLastClaimLeaves()
    {
        var (wait, time, timeout) = Start();
        var first = new AbortController();
        var second = new AbortController();

        var a = wait.AttachAsync(first.Signal).GetAsyncEnumerator();
        var b = wait.AttachAsync(second.Signal).GetAsyncEnumerator();

        Assert.True(await a.MoveNextAsync());
        Assert.Equal(TimeSpan.FromSeconds(5), a.Current.Remaining);

        var aEnd = a.MoveNextAsync().AsTask();
        Assert.True(await b.MoveNextAsync());
        var bEnd = b.MoveNextAsync().AsTask();

        // 认领期间过了 10 秒，但定时器已被拆掉，不该到期。
        time.Advance(TimeSpan.FromSeconds(10));
        first.Abort(new OperationCanceledException("first"));
        Assert.False(await aEnd);

        Assert.False(wait.Signal.IsAborted); // 还有第二个认领

        second.Abort(new OperationCanceledException("second"));
        Assert.False(await bEnd);

        time.Advance(TimeSpan.Zero);
        Assert.Same(timeout, wait.Signal.Reason); // 死线早过，最后一个认领一撤就到期
    }

    [Fact]
    public async Task ResumesTheOriginalRemainingDurationAfterAClaimDisconnects()
    {
        var (wait, time, _) = Start();
        var client = new AbortController();
        var stream = wait.AttachAsync(client.Signal).GetAsyncEnumerator();

        time.Advance(TimeSpan.FromSeconds(1));
        Assert.True(await stream.MoveNextAsync());
        Assert.Equal(TimeSpan.FromSeconds(4), stream.Current.Remaining);

        var end = stream.MoveNextAsync().AsTask();
        time.Advance(TimeSpan.FromSeconds(2)); // 认领期间再过 2 秒
        client.Abort(new OperationCanceledException("client"));
        Assert.False(await end);

        time.Advance(TimeSpan.FromMilliseconds(1_999));
        Assert.False(wait.Signal.IsAborted); // 剩余 2 秒，还没到
        time.Advance(TimeSpan.FromMilliseconds(1));
        Assert.True(wait.Signal.IsAborted);
    }

    [Fact]
    public async Task ReleasesAClaimWhenItsConsumerReturns()
    {
        var (wait, time, _) = Start();
        var stream = wait.AttachAsync(new AbortController().Signal).GetAsyncEnumerator();

        Assert.True(await stream.MoveNextAsync());
        await stream.DisposeAsync(); // 消费方 return

        time.Advance(TimeSpan.FromSeconds(5));
        Assert.True(wait.Signal.IsAborted);
    }

    [Fact]
    public async Task EndsClaimStreamsWithTheParentCancellationWithoutExpiringTheParentItself()
    {
        var parent = new AbortController();
        var (wait, time, _) = Start(parent.Signal);
        var stream = wait.AttachAsync(new AbortController().Signal).GetAsyncEnumerator();

        Assert.True(await stream.MoveNextAsync());
        var end = stream.MoveNextAsync().AsTask();

        var reason = new InvalidOperationException("turn ended");
        parent.Abort(reason);

        Assert.False(await end); // 流以完成结束
        Assert.Same(reason, wait.Signal.Reason);
        await wait.Done;

        // 另一个等待自己到期，但它的父必须完好。
        var otherParent = new AbortController();
        var other = Start(otherParent.Signal);
        other.Time.Advance(TimeSpan.FromSeconds(5));
        Assert.True(other.Wait.Signal.IsAborted);
        Assert.False(otherParent.Signal.IsAborted);
    }

    [Fact]
    public async Task DoesNotClaimACancelledOrExpiredWait()
    {
        // 父已取消：认领流立刻完成、不留定时器。
        var parent = new AbortController();
        parent.Abort(new InvalidOperationException("already ended"));
        var (wait, _, _) = Start(parent.Signal);
        var endedStream = wait.AttachAsync(new AbortController().Signal).GetAsyncEnumerator();
        Assert.False(await endedStream.MoveNextAsync());

        // 自己的信号已取消：同样不认领。
        var live = Start();
        var cancelled = new AbortController();
        cancelled.Abort(new OperationCanceledException("cancelled"));
        var cancelledStream = live.Wait.AttachAsync(cancelled.Signal).GetAsyncEnumerator();
        Assert.False(await cancelledStream.MoveNextAsync());

        // 已过死线：认领触发到期而不是开始认领。
        live.Time.Advance(TimeSpan.FromSeconds(6));
        var late = live.Wait.AttachAsync(new AbortController().Signal).GetAsyncEnumerator();
        Assert.False(await late.MoveNextAsync());
        Assert.True(live.Wait.Signal.IsAborted);
    }
}
