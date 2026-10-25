namespace Dsh.Session.Persistence.Jsonl.Tests;

using Dsh.Session;
using Dsh.Session.Persistence;

/// <summary>
/// 整代校验的调度与调用（上游 <c>migration-verifier.ts</c> / <c>worker.ts</c>，差异见 <c>C167</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>本仓没有 worker，所以测的只有调度器那一半。</b> 校验本体在 `generation.ts`（`h2e` 已逐条对过），
/// 这里只用一个真产物做一次端到端确认：调度器把活交给真校验，结果原样出来。
/// </para>
/// <para>
/// <b>调度器在单线程里仍然有意义：它限的是"同时开始的数量"。</b> 上游限的是并行度（worker 线程数），
/// 本仓退化成排队——但"第二个调用者要等第一个让出"这个语义是真的，所以用例有牙齿。
/// </para>
/// </remarks>
public sealed class JsonlVerificationSchedulerTests
{
    /// <summary>等待的上限：让"卡住"变成"失败"，而不是让整个测试运行挂住。</summary>
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    private static SessionHeader Header(string id = "s") => new()
    {
        Id = new SessionId(id),
        CreatedAt = 1_700_000_000_000,
        Cwd = "/work",
        IsSeeded = false,
    };

    private static TurnStartEvent TurnStart(long seq) => new(1) { Seq = new SessionSeq(seq), Time = 1 };

    /// <summary>一个可以被测试放行的操作：进去之后挂在 gate 上。</summary>
    private static (Func<Task<int>> Operation, TaskCompletionSource Gate, TaskCompletionSource Entered) Blocking(int value)
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        return (
            async () =>
            {
                _ = entered.TrySetResult();
                await gate.Task.ConfigureAwait(false);
                return value;
            },
            gate,
            entered);
    }

    [Fact]
    public async Task LimitsConcurrentVerificationsToTwo()
    {
        var scheduler = new JsonlVerificationScheduler();
        var first = Blocking(1);
        var second = Blocking(2);
        var third = Blocking(3);

        var runningFirst = scheduler.RunAsync(first.Operation);
        var runningSecond = scheduler.RunAsync(second.Operation);
        await first.Entered.Task;
        await second.Entered.Task;
        // 第三个必须排队：两个槽位都占着。
        var queuedThird = scheduler.RunAsync(third.Operation);

        Assert.Equal(2, scheduler.Active);
        Assert.Equal(1, scheduler.Waiting);

        first.Gate.SetResult();
        _ = await runningFirst;
        // 让出之后第三个立刻被放行，而槽位总数不变（让位是转交，不是减一再加一）。
        await third.Entered.Task.WaitAsync(Timeout);
        Assert.Equal(2, scheduler.Active);
        Assert.Equal(0, scheduler.Waiting);

        second.Gate.SetResult();
        third.Gate.SetResult();
        var secondResult = await runningSecond;
        var thirdResult = await queuedThird;
        Assert.Equal([2, 3], new[] { secondResult, thirdResult });
        Assert.Equal(0, scheduler.Active);
    }

    [Fact]
    public async Task HandsTheSlotToTheNextWaiterInOrder()
    {
        var scheduler = new JsonlVerificationScheduler(maxConcurrent: 1);
        var order = new List<string>();
        var first = Blocking(1);
        var second = Blocking(2);

        var runningFirst = scheduler.RunAsync(first.Operation);
        await first.Entered.Task;
        var queuedSecond = scheduler.RunAsync(async () => { order.Add("second"); return await second.Operation(); });
        await Task.Delay(20);
        Assert.Empty(order);

        first.Gate.SetResult();
        _ = await runningFirst;
        await second.Entered.Task.WaitAsync(Timeout);
        Assert.Equal(["second"], order);

        second.Gate.SetResult();
        _ = await queuedSecond;
        Assert.Equal(0, scheduler.Active);
    }

    [Fact]
    public async Task ReleasesTheSlotWhenTheOperationThrows()
    {
        var scheduler = new JsonlVerificationScheduler(maxConcurrent: 1);
        var refused = new InvalidOperationException("verification refused");

        _ = await Assert.ThrowsAsync<InvalidOperationException>(
            () => scheduler.RunAsync<int>(() => throw refused));

        // 失败也要把许可还回去：漏掉这一条，槽位会永久少一个，而之后没有任何异常提示。
        Assert.Equal(0, scheduler.Active);
        Assert.Equal(0, scheduler.Waiting);
        Assert.Equal(7, await scheduler.RunAsync(() => Task.FromResult(7)));
    }

    [Fact]
    public async Task RejectsAQueuedWaiterAsSoonAsItIsCancelled()
    {
        var scheduler = new JsonlVerificationScheduler(maxConcurrent: 1);
        var first = Blocking(1);
        var ran = false;
        using var aborted = new CancellationTokenSource();

        var runningFirst = scheduler.RunAsync(first.Operation);
        await first.Entered.Task;
        var queued = scheduler.RunAsync(
            () =>
            {
                ran = true;
                return Task.FromResult(2);
            },
            aborted.Token);
        Assert.Equal(1, scheduler.Waiting);

        await aborted.CancelAsync();

        // 排队期间取消要立刻从队列里退出，而且**不消耗槽位**（它一次都没跑）。
        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued);
        Assert.False(ran);
        Assert.Equal(0, scheduler.Waiting);

        first.Gate.SetResult();
        _ = await runningFirst;
        Assert.Equal(0, scheduler.Active);
    }

    [Fact]
    public async Task RefusesPreAbortedWorkWithoutRunningIt()
    {
        var scheduler = new JsonlVerificationScheduler();
        var ran = false;
        using var aborted = new CancellationTokenSource();
        await aborted.CancelAsync();

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => scheduler.RunAsync(
                () =>
                {
                    ran = true;
                    return Task.FromResult(1);
                },
                aborted.Token));

        Assert.False(ran);
        Assert.Equal(0, scheduler.Active);
    }

    [Fact]
    public async Task VerifiesAStagedGenerationThroughTheScheduler()
    {
        using var root = GenerationTempRoot.Create();
        var header = Header();
        var append = new JsonlAppendPath(
            new CatalogGenerationFormatAdapter(), JsonlPhysicalFileSystem.Instance, root.Path, JsonlCompression.None);
        var materializer = new JsonlMaterializer(
            append,
            new JsonlDiscovery(JsonlPhysicalFileSystem.Instance, root.Path, JsonlCompression.None),
            JsonlPhysicalFileSystem.Instance,
            root.Path,
            JsonlCompression.None);
        await materializer.MaterializeAsync(header, SessionLogOffset.Zero, [TurnStart(0)]);
        var path = append.LogPathFor(header);
        var verifier = new JsonlCurrentGenerationVerifier(new JsonlVerificationScheduler());

        var verified = await verifier.VerifyAsync(path, JsonlCompression.None, "s", 1);

        Assert.Equal(new FileInfo(path).Length, verified.Bytes);
        Assert.False(string.IsNullOrEmpty(verified.Digest));
        // 条数对不上必须拒：那是"发布出去的东西和它声称的不一样"。
        _ = await Assert.ThrowsAnyAsync<Exception>(
            () => verifier.VerifyAsync(path, JsonlCompression.None, "s", 2));
    }
}
