namespace Dsh.Tools.Tests;

/// <summary>
/// 终端输出跟随者判据（上游 <c>api/terminal-controller/tests/stream.spec.ts</c> 9 条 it 全落）。
/// </summary>
/// <remarks>
/// <b>⚠️ 这片的核心是并发时序，不是数据结构。</b> 9 条里有 4 条在测"挂起的读被唤醒"：
/// 输出到达、正常结束、取消、以及消费者提前停止。C# 侧用
/// <see cref="IAsyncEnumerable{T}"/> + <see cref="CancellationToken"/> 表达，语义必须一一对上。
/// <para>
/// <b>⚠️ 字节计量按 <c>JSON.stringify(frame)</c>。</b> 判据用
/// <c>maxBytes = JsonByteLength(frame)</c> 恰好卡住上限，所以"计量算错一个字节"会被立刻抓到。
/// </para>
/// </remarks>
public sealed class TerminalFollowerTests
{
    private static readonly TerminalFrame Frame = TerminalFrame.Output(1, "终端");

    [Fact]
    public async Task AcceptsTheExactByteLimitAndRestoresCapacityAfterEachFrameIsConsumed()
    {
        var follower = new TerminalFollower(Frame.JsonByteLength());
        var stream = follower.Read(CancellationToken.None).GetAsyncEnumerator();
        try
        {
            follower.Push(Frame);
            Assert.True(await stream.MoveNextAsync());
            Assert.Same(Frame, stream.Current);

            // 消费掉一帧后容量恢复：同尺寸的再推一帧仍然装得下。
            follower.Push(Frame);
            follower.Finish();
            // ⚠️ finish 之后 push 的帧**必须被丢弃**：如果收下，下面会多读出一帧。
            follower.Push(TerminalFrame.Output(2, "终端"));
            Assert.True(await stream.MoveNextAsync());
            Assert.Same(Frame, stream.Current);
            Assert.False(await stream.MoveNextAsync());
        }
        finally
        {
            follower.Close();
            await stream.DisposeAsync();
        }
    }

    [Fact]
    public async Task FailsAccumulatedOverflowUsingEncodedByteSize()
    {
        var follower = new TerminalFollower(Frame.JsonByteLength());
        follower.Push(Frame);
        follower.Push(Frame); // 累计超限

        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (var _ in follower.Read()) { }
        });
        Assert.Contains("reconnect to recover", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DiscardsQueuedDataWhenDetachedAndIgnoresLaterOutput()
    {
        var follower = new TerminalFollower(1000);
        follower.Push(Frame);
        follower.Close();
        follower.Push(Frame);

        var received = await Collect(follower);
        Assert.Empty(received);
    }

    [Fact]
    public async Task DoesNotDeliverBufferedOutputToAnAlreadyCancelledRequest()
    {
        var follower = new TerminalFollower(1000);
        follower.Push(Frame);
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        var received = await Collect(follower, cancellation.Token);
        Assert.Empty(received);
    }

    [Fact]
    public async Task WakesAWaitingReaderForOutputAndThenForGracefulCompletion()
    {
        var follower = new TerminalFollower(1000);
        var stream = follower.Read().GetAsyncEnumerator();
        try
        {
            // 先让读真的挂起，再推帧 —— 否则测不到唤醒路径。
            var reading = stream.MoveNextAsync().AsTask();
            await WaitUntilWaitingAsync(follower);
            Assert.False(reading.IsCompleted);

            follower.Push(Frame);
            Assert.True(await reading);
            Assert.Same(Frame, stream.Current);

            var finishing = stream.MoveNextAsync().AsTask();
            await WaitUntilWaitingAsync(follower);
            Assert.False(finishing.IsCompleted);

            follower.Finish();
            Assert.False(await finishing);
        }
        finally
        {
            follower.Close();
            await stream.DisposeAsync();
        }
    }

    [Fact]
    public async Task WakesAWaitingReaderOnCancellation()
    {
        var follower = new TerminalFollower(1000);
        using var cancellation = new CancellationTokenSource();
        var stream = follower.Read(cancellation.Token).GetAsyncEnumerator();
        try
        {
            var reading = stream.MoveNextAsync().AsTask();
            await WaitUntilWaitingAsync(follower);
            Assert.False(reading.IsCompleted);

            await cancellation.CancelAsync();
            Assert.False(await reading);
        }
        finally
        {
            follower.Close();
            await stream.DisposeAsync();
        }
    }

    [Fact]
    public async Task ClosesTheFollowerWhenItsConsumerReturnsBeforeEof()
    {
        var follower = new TerminalFollower(1000);
        var stream = follower.Read().GetAsyncEnumerator();
        follower.Push(Frame);
        Assert.True(await stream.MoveNextAsync());
        // 消费者提前停止（上游的 `stream.return()`）
        await stream.DisposeAsync();
        follower.Push(Frame);

        var received = await Collect(follower);
        Assert.Empty(received);
    }

    [Fact]
    public async Task DoesNotReplaceAnEndedAttachmentWithALateInputFailure()
    {
        var follower = new TerminalFollower(1000);
        follower.Close();
        follower.Fail(new InvalidOperationException("late write failed"));

        var received = await Collect(follower);
        Assert.Empty(received);
    }

    [Fact]
    public async Task DrainsFinalFramesWhenAnInputFailureArrivesAfterGracefulFinish()
    {
        var follower = new TerminalFollower(1000);
        follower.Push(Frame);
        follower.Finish();
        follower.Fail(new InvalidOperationException("late write failed"));

        var received = await Collect(follower);
        Assert.Single(received);
        Assert.Same(Frame, received[0]);
    }

    /// <summary>等到读真的挂在唤醒点上（最多 2 秒），避免靠固定延时猜时序。</summary>
    private static async Task WaitUntilWaitingAsync(TerminalFollower follower)
    {
        for (var attempt = 0; attempt < 200 && !follower.IsWaiting; attempt += 1)
        {
            await Task.Delay(5);
        }

        Assert.True(follower.IsWaiting, "读没有挂到唤醒点上");
    }

    private static async Task<List<TerminalFrame>> Collect(TerminalFollower follower, CancellationToken signal = default)
    {
        var received = new List<TerminalFrame>();
        await foreach (var frame in follower.Read(signal)) received.Add(frame);
        return received;
    }
}
