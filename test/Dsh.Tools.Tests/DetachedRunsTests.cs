namespace Dsh.Tools.Tests;

/// <summary>
/// 脱离式运行静默追踪判据（上游 <c>experimental/hook-protocol/tests/detached.spec.ts</c> 5 条全落）。
/// </summary>
/// <remarks>
/// <b>⚠️ 形状差：abort 的 reason 不在 signal 上。</b> 上游钉 <c>signal.aborted</c> 与
/// <c>String(signal.reason)</c>；C# 的 `CancellationTokenSource.Cancel()` 不能在取消时刻携带
/// reason，所以这里钉等价后果：<see cref="DetachedRuns.IsAborted"/> 与 <see cref="DetachedRuns.Reason"/>。
/// <para>
/// <b>⚠️ 异步判据必须连跑多次才可信。</b> 本片实现最初只靠「快照→await→重查是否空」，
/// 迟到链会偶发漏掉（实测约 50% 失败）。最终用「drain 期间的收集窗口」保证确定性：
/// 期间任何 Track 都同时进 drain 的待等集合。变异验证「窗口是唯一保障」——
/// 去掉第二次空判定/延迟仍是绿的，故那两处按防御性冗余保留、不冒充判别证据。
/// </para>
/// </remarks>
public sealed class DetachedRunsTests
{
    /// <summary>从外部 settle 的闸门，让判据精确控制运行何时结束。</summary>
    private sealed class Deferred
    {
        private readonly TaskCompletionSource _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Promise => _tcs.Task;
        public void Resolve() => _tcs.SetResult();
        public void Reject(Exception error) => _tcs.SetException(error);
    }

    [Fact]
    public async Task StartsUnfiredDrainFiresItWithTheReason()
    {
        var detached = new DetachedRuns();
        Assert.False(detached.IsAborted);
        Assert.Null(detached.Reason);

        await detached.DrainAsync();

        Assert.True(detached.IsAborted);
        Assert.NotNull(detached.Reason);
        Assert.Contains("hook bridge disposed", detached.Reason, StringComparison.Ordinal);
        Assert.True(detached.Token.IsCancellationRequested);
    }

    [Fact]
    public async Task DrainWithNothingTrackedResolvesImmediately()
    {
        await new DetachedRuns().DrainAsync(); // 不抛、不挂
    }

    [Fact]
    public async Task DrainWaitsForATrackedRunToSettle()
    {
        var detached = new DetachedRuns();
        var run = new Deferred();
        detached.Track(run.Promise);

        var drained = false;
        var draining = detached.DrainAsync().ContinueWith(_ => drained = true, TaskScheduler.Default);

        await Task.Delay(10);
        Assert.False(drained); // 运行没 settle，drain 不该返回

        run.Resolve();
        await draining;
        Assert.True(drained);
    }

    [Fact]
    public async Task DrainWaitsForARunTrackedWhileAPriorWaveWasSettling()
    {
        var detached = new DetachedRuns();
        var first = new Deferred();
        var second = new Deferred();
        detached.Track(first.Promise);

        // 迟到的运行从第一条链自己的后续里进入注册表——在 drain 快照完第一波之后。
        _ = first.Promise.ContinueWith(_ => detached.Track(second.Promise), TaskScheduler.Default);

        var drained = false;
        var draining = detached.DrainAsync().ContinueWith(_ => drained = true, TaskScheduler.Default);

        first.Resolve();
        await Task.Delay(20);
        Assert.False(drained); // second 还在飞

        second.Resolve();
        await draining;
        Assert.True(drained);
    }

    [Fact]
    public async Task ARejectedTrackedRunIsAbsorbedAndDrainStillResolves()
    {
        var detached = new DetachedRuns();
        var run = new Deferred();
        detached.Track(run.Promise);
        _ = run.Promise.ContinueWith(
            static (t, _) => _ = t.Exception,
            null,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        run.Reject(new InvalidOperationException("hook run boom"));

        await detached.DrainAsync(); // 被拒的链不炸 drain
    }
}
