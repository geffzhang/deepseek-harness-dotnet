namespace Dsh.Rpc.Tests;

/// <summary>
/// 逻辑流表的关联与生命周期判据（上游 <c>RemoteStreamMuxConnection</c> 的流表语义）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这组判据不碰任何传输。</b> 上游的流表住在 WebSocket 连接里，但它判的那五条纪律
/// （迟到帧丢弃、重复 open、先登记后异步、失败传播、关闭快照）**与 socket 无关**。
/// 把它们从 socket 里拔出来单独判，正是 <c>18-rpc-carrier-assessment.md</c> 第三节
/// 第 7 条"两个 Channel 交叉对拼"的同一手法——不启进程、不开端口。
/// </para>
/// <para>
/// <b>⚠️ 每条判据都要能证明"纪律真的存在"。</b> 一个什么都不做的表也能让"开一条流"通过，
/// 所以关键判据是那些**测反例**的：迟到帧被丢弃、重复 open 抛、失败传播到等待者。
/// </para>
/// </remarks>
public sealed class RemoteStreamTableTests
{
    [Fact]
    public async Task OpensDistinctStreamsConcurrently()
    {
        await using var table = new RemoteStreamTable();

        var first = table.Open("a");
        var second = table.Open("b");

        Assert.Equal("a", first.StreamId);
        Assert.Equal("b", second.StreamId);
        Assert.Equal(2, table.Count);
    }

    [Fact]
    public async Task RejectsADuplicateStreamId()
    {
        // ⚠️ 重复 open 是**唯一**会升级成协议违规的上行帧（上游会以 1008 关掉连接）。
        await using var table = new RemoteStreamTable();
        table.Open("a");

        var error = Assert.Throws<DuplicateStreamException>(() => table.Open("a"));

        Assert.Equal("a", error.StreamId);
    }

    [Fact]
    public async Task DeliversAnUplinkItemToAWaitingReader()
    {
        await using var table = new RemoteStreamTable();
        var handle = table.Open("a");

        var read = handle.ReadUplinkAsync();
        Assert.True(table.DeliverUplink("a", "{\"v\":1}"));

        Assert.Equal("{\"v\":1}", await read);
    }

    [Fact]
    public async Task ParksAnItemDeliveredBeforeTheReaderAsks()
    {
        // ⚠️ 这是"open 之后立刻到的 item"的落点——上游把 inbox 建在 opener 解析之前，
        //    就是为了这个窗口不丢帧。若表在登记前就 await 过任何东西，这里会丢。
        await using var table = new RemoteStreamTable();
        var handle = table.Open("a");

        Assert.True(table.DeliverUplink("a", "first"));
        Assert.True(table.DeliverUplink("a", "second"));

        Assert.Equal("first", await handle.ReadUplinkAsync());
        Assert.Equal("second", await handle.ReadUplinkAsync());
    }

    [Fact]
    public async Task DropsALateItemForAnUnknownStream()
    {
        // ⚠️ 迟到帧**静默丢弃**，不是错误：网络在途的帧撤不回，
        //    "流刚结束、item 刚好到"是常态而不是故障。
        await using var table = new RemoteStreamTable();

        Assert.False(table.DeliverUplink("never-opened", "x"));
        Assert.False(table.EndUplink("never-opened"));
        Assert.False(table.Cancel("never-opened"));
    }

    [Fact]
    public async Task DropsALateItemAfterTheStreamRetired()
    {
        await using var table = new RemoteStreamTable();
        var handle = table.Open("a");
        handle.Retire();

        Assert.Equal(0, table.Count);
        Assert.False(table.DeliverUplink("a", "late"));
    }

    [Fact]
    public async Task EndsTheUplinkWithoutCancellingTheStream()
    {
        // ⚠️ 半关闭 ≠ 取消：关掉上行之后方法仍可以继续往下产出。
        await using var table = new RemoteStreamTable();
        var handle = table.Open("a");

        Assert.True(table.EndUplink("a"));

        // ⚠️ 半关闭之后**再投递必须被拒**（返回 false），而不是排进队列。
        //    这一格最初漏了，M3 变异因此不咬——判据只断言了「读会抛」，没断言「投递被拒」。
        Assert.False(table.DeliverUplink("a", "after-end"));
        // 重复半关闭也返回 false（状态已经是结束）。
        Assert.False(table.EndUplink("a"));

        await Assert.ThrowsAsync<RemoteStreamUplinkEndedException>(() => handle.ReadUplinkAsync());
        // 表里还在——半关闭只是上行结束。
        Assert.Equal(1, table.Count);
    }

    [Fact]
    public async Task FailsAPendingReadWhenTheStreamIsCancelled()
    {
        // ⚠️ 取消要让**正在等的那一读**立刻醒来，否则它会永远等下去。
        await using var table = new RemoteStreamTable();
        var handle = table.Open("a");
        var read = handle.ReadUplinkAsync();

        Assert.True(table.Cancel("a"));

        var error = await Assert.ThrowsAsync<RemoteStreamCancelledException>(() => read);
        Assert.Equal("a", error.StreamId);
    }

    [Fact]
    public async Task FailsEveryLiveStreamWhenTheTableCloses()
    {
        await using var table = new RemoteStreamTable();
        var first = table.Open("a");
        var second = table.Open("b");

        var readA = first.ReadUplinkAsync();
        var readB = second.ReadUplinkAsync();

        await table.DisposeAsync();

        // 两条都醒——拍快照遍历的意义就在这里：边遍历边删会漏掉某条。
        await Assert.ThrowsAsync<ObjectDisposedException>(() => readA);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => readB);
        Assert.Equal(0, table.Count);
    }

    [Fact]
    public async Task RejectsOpeningOnAClosedTable()
    {
        var table = new RemoteStreamTable();
        await table.DisposeAsync();

        Assert.Throws<InvalidOperationException>(() => table.Open("a"));
    }

    [Fact]
    public async Task CompletesTheStreamSignalWhenTheHandleRetires()
    {
        await using var table = new RemoteStreamTable();
        var handle = table.Open("a");

        handle.Retire();

        // 完成信号必须落地，否则 `DisposeAsync` 会在等它的时候挂住。
        await handle.Completion;
        Assert.Equal(0, table.Count);
    }
}
