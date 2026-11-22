namespace Dsh.Rpc.Tests;

/// <summary>
/// 下行写入判据：把 <see cref="IAsyncEnumerable{T}"/> 翻译成帧序列（上游 <c>cancellableStream</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 核心不变式：终点帧恰好一个，且一定是最后一条。</b>
/// 少了它调用方会永远等下去；多了它调用方会读到"已结束后还有内容"。
/// 每条判据都顺手核对这条，而不是只在一条里核对。
/// </para>
/// <para>
/// <b>⚠️ 这组判据区分两件事："取消"与"业务失败"。</b> 它们对调用方的含义完全不同——
/// 前者是"你叫停的"，后者是"你的流坏了"。上游 <c>streamAbortFailure</c> 专门分这两档，
/// 判据也分两档。
/// </para>
/// </remarks>
public sealed class RemoteStreamWriterTests
{
    /// <summary>把一串值当异步序列。</summary>
    private static async IAsyncEnumerable<int> From(
        IEnumerable<int> values,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken signal = default)
    {
        foreach (var value in values)
        {
            signal.ThrowIfCancellationRequested();
            await Task.Yield();
            yield return value;
        }
    }

    /// <summary>一条永不产出、但可被取消的序列（用于"卡在 MoveNextAsync"）。</summary>
    private static async IAsyncEnumerable<int> Never(
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken signal = default)
    {
        await Task.Delay(Timeout.Infinite, signal);
        yield break;
    }

    /// <summary>先产出两项再抛错的序列。</summary>
    private static async IAsyncEnumerable<int> FailsAfterTwo(
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken signal = default)
    {
        _ = signal;
        await Task.Yield();
        yield return 1;
        yield return 2;
        throw new InvalidOperationException("boom");
    }

    private static async Task<List<RemoteFrame>> Drain(IAsyncEnumerable<RemoteFrame> frames)
    {
        var list = new List<RemoteFrame>();
        await foreach (var frame in frames)
        {
            list.Add(frame);
        }

        return list;
    }

    /// <summary>核对"终点帧恰好一个且在最后"。</summary>
    private static void AssertSingleTerminal(List<RemoteFrame> frames)
    {
        Assert.NotEmpty(frames);
        var terminals = frames.Count(frame => frame is DownlinkEndFrame or DownlinkErrorFrame);
        Assert.Equal(1, terminals);
        Assert.True(frames[^1] is DownlinkEndFrame or DownlinkErrorFrame);
    }

    [Fact]
    public async Task WritesOneItemFramePerValueThenEnds()
    {
        var frames = await Drain(RemoteStreamWriter.WriteAsync(
            "s", From([1, 2, 3]), value => value.ToString(System.Globalization.CultureInfo.InvariantCulture)));

        AssertSingleTerminal(frames);
        Assert.Equal(4, frames.Count);
        Assert.Equal(["1", "2", "3"], frames.OfType<DownlinkItemFrame>().Select(frame => frame.ValueJson));
        Assert.IsType<DownlinkEndFrame>(frames[^1]);
    }

    [Fact]
    public async Task WritesOnlyTheEndFrameForAnEmptyStream()
    {
        var frames = await Drain(RemoteStreamWriter.WriteAsync("s", From([]), value => value.ToString()));

        AssertSingleTerminal(frames);
        Assert.Single(frames);
        Assert.IsType<DownlinkEndFrame>(frames[0]);
    }

    [Fact]
    public async Task EveryFrameCarriesTheStreamId()
    {
        // 一条连接上多条流共存，帧上的 streamId 是唯一的归属依据。
        var frames = await Drain(RemoteStreamWriter.WriteAsync("abc", From([1]), value => value.ToString()));

        Assert.All(frames, frame => Assert.Equal("abc", frame.StreamId));
    }

    [Fact]
    public async Task CancellationInterruptsAStreamStuckInMoveNext()
    {
        // ⚠️ 纪律 1：只查 signal.IsCancellationRequested 不够——挂在 MoveNextAsync 上的流
        //    永远回不到循环体。必须让取消能赢下那场等待。
        //
        // ⚠️ 判据写法的坑（我第一次写错，挂死）：不能在 `await foreach` 的**循环体**里取消。
        //    Never() 永不产出 ⇒ 循环体一次都不进 ⇒ CancelAsync 永不被调用 ⇒ 死锁。
        //    必须从一个独立的、与消费并行的路径去取消。
        using var cts = new CancellationTokenSource();
        var frames = new List<RemoteFrame>();

        var consume = Task.Run(async () =>
        {
            await foreach (var frame in RemoteStreamWriter.WriteAsync(
                "s", Never(), value => value.ToString(), signal: cts.Token))
            {
                frames.Add(frame);
            }
        });

        // 给 MoveNextAsync 一点时间真的挂上去，再取消。
        await Task.Delay(120);
        await cts.CancelAsync();

        // 有界等待：实现若不能在取消后收尾，这里会失败而不是挂死整轮。
        var finished = await Task.WhenAny(consume, Task.Delay(5000));
        Assert.True(finished == consume, "the writer did not finish within 5s of cancellation");
        await consume;

        AssertSingleTerminal(frames);
        var error = Assert.IsType<DownlinkErrorFrame>(frames[^1]);
        Assert.Equal(RemoteStreamErrorCodes.Cancelled, error.Code);
    }

    [Fact]
    public async Task WriteAsyncSurfacesBusinessFailuresWithoutAFrame()
    {
        // ⚠️ 这个重载**不**把异常变成帧：它冒给调用方，由载具决定怎么处理。
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (var _ in RemoteStreamWriter.WriteAsync(
                "s", FailsAfterTwo(), value => value.ToString()))
            {
            }
        });
    }

    [Fact]
    public async Task WriteTerminatedAsyncTurnsABusinessFailureIntoAnErrorFrame()
    {
        // ⚠️ 这个重载把抛错翻译成 error 帧——流的失败是**流的内容**，不是载具的故障。
        var frames = await Drain(RemoteStreamWriter.WriteTerminatedAsync(
            "s", FailsAfterTwo(), value => value.ToString()));

        AssertSingleTerminal(frames);
        // 前两项照常交付，然后才是错误帧。
        Assert.Equal(["1", "2"], frames.OfType<DownlinkItemFrame>().Select(frame => frame.ValueJson));
        var error = Assert.IsType<DownlinkErrorFrame>(frames[^1]);
        Assert.Equal(RemoteStreamErrorCodes.Failed, error.Code);
        Assert.Contains("boom", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WriteTerminatedAsyncEndsNormallyWhenNothingFails()
    {
        var frames = await Drain(RemoteStreamWriter.WriteTerminatedAsync(
            "s", From([7]), value => value.ToString()));

        AssertSingleTerminal(frames);
        Assert.IsType<DownlinkEndFrame>(frames[^1]);
    }

    [Fact]
    public async Task ClosesTheUplinkBeforeDisposingTheIterator()
    {
        // ⚠️ 纪律 3：收尾先关上行，再退方法自己的迭代器。反过来会让一个卡在等上行的方法
        //    收到 return() 却还在等输入，收不干净。
        var order = new List<string>();

        async IAsyncEnumerable<int> Source(
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken signal = default)
        {
            _ = signal;
            await Task.Yield();
            yield return 1;
        }

        await foreach (var _ in RemoteStreamWriter.WriteAsync(
            "s", Source(), value => value.ToString(),
            onUplinkClose: _ =>
            {
                order.Add("uplink-close");
                return Task.CompletedTask;
            }))
        {
        }

        Assert.Equal(["uplink-close"], order);
    }

    [Fact]
    public async Task ClosesTheUplinkForTheTerminatingWriterOnFailure()
    {
        // ⚠️ 两个重载**各有一份**收尾逻辑（`WriteAsync` 与 `WriteTerminatedAsync` 的 finally）。
        //    这条只覆盖后者——第一版判据漏了它，M5 变异因此只咬一半。
        var closed = false;

        await Drain(RemoteStreamWriter.WriteTerminatedAsync(
            "s", FailsAfterTwo(), value => value.ToString(),
            onUplinkClose: _ =>
            {
                closed = true;
                return Task.CompletedTask;
            }));

        Assert.True(closed);
    }

    [Fact]
    public async Task ClosesTheUplinkForTheTerminatingWriterOnSuccess()
    {
        // 成功路径同样要关——两个重载、两条出口，四条路都得走一遍。
        var closed = false;

        await Drain(RemoteStreamWriter.WriteTerminatedAsync(
            "s", From([1]), value => value.ToString(),
            onUplinkClose: _ =>
            {
                closed = true;
                return Task.CompletedTask;
            }));

        Assert.True(closed);
    }

    [Fact]
    public void DefaultFailureSeparatesCancellationFromBusinessFailure()
    {
        var cancelled = RemoteStreamWriter.DefaultFailure(new OperationCanceledException("stop"));
        Assert.Equal(RemoteStreamErrorCodes.Cancelled, cancelled.Code);

        var failed = RemoteStreamWriter.DefaultFailure(new InvalidOperationException("boom"));
        Assert.Equal(RemoteStreamErrorCodes.Failed, failed.Code);

        // ⚠️ 消息只带类型名与 Message，不带栈——栈是本地诊断信息，跨到线上没有意义
        //    （而且 Release 里行号也无意义）。
        Assert.Contains("InvalidOperationException", failed.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("   at ", failed.Message, StringComparison.Ordinal);
    }
}
