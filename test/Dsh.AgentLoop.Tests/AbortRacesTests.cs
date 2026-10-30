namespace Dsh.AgentLoop.Tests;

using Dsh.AgentLoop;
using Dsh.Session;

/// <summary>
/// 取消信号与两个可中止的等待（上游 <c>AbortController</c>/<c>AbortSignal</c> 的用处 ＋
/// <c>raceAbort</c>/<c>raceAbortCall</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一族判据的落点全是"抛出来的是不是<b>那个</b>实例"。</b> 上游那几条
/// （<c>rejects.toBe(reason)</c>、<c>{ message, cause }</c>）之所以写成实例比较，
/// 是因为"取消"这条路径上真的会发生"包装了一层"，而包装层一旦出现，
/// 调用方就再也分不清"是我取消的"还是"别的东西失败了"。
/// </para>
/// <para>
/// <b>两处结构差异在这里被钉住。</b> ① <see cref="AbortController"/> 自己带着原因
/// （`CancellationToken` 没有地方放它，见 <c>C262</c>）；② 原因是
/// <see cref="object"/>——传字符串时上游**包一层**并把原值放进 `cause`，
/// 而 C# 抛不出字符串，只能包。这两条各有一条判据。
/// </para>
/// </remarks>
public sealed class AbortRacesTests
{
    private static readonly SessionId Subject = new("subject");

    [Fact]
    public void TheReasonIsVisibleBeforeTheCancellationCallbacksRun()
    {
        var controller = new AbortController();
        object? observed = null;
        using var registration = controller.Signal.Token.Register(() => observed = controller.Signal.Reason);
        var reason = new InvalidOperationException("stop");

        Assert.True(controller.Abort(reason));

        // 挂在令牌上的回调**就是**拿原因去造异常的那一个（`RaceAsync` 的 OnAbort）。
        // 原因晚一格写进去，它看到的就是 null，于是抛出来的是一句 "agent "…" creation aborted"
        // 而不是调用方给的那个异常。
        Assert.Same(reason, observed);
        Assert.True(controller.Signal.IsAborted);
    }

    [Fact]
    public void TheFirstAbortKeepsItsReason()
    {
        var controller = new AbortController();
        var first = new InvalidOperationException("first");

        Assert.True(controller.Abort(first));
        Assert.False(controller.Abort(new InvalidOperationException("second")));

        Assert.Same(first, controller.Signal.Reason);
    }

    [Fact]
    public async Task AFinishedOperationWinsOverALaterAbort()
    {
        var controller = new AbortController();
        var signal = controller.Signal;

        Assert.Equal(7, await AbortRaces.RaceAsync(Task.FromResult(7), signal, Subject));
        controller.Abort(new InvalidOperationException("too late"));

        // 结果已经交出去了：后来的中止不改变任何事（不抛、也不吞）。
        Assert.True(signal.IsAborted);
    }

    [Fact]
    public async Task AnAbortRacingAnOperationThrowsTheReasonItself()
    {
        var controller = new AbortController();
        var signal = controller.Signal;
        var reason = new InvalidOperationException("cancelled while waiting");
        var gate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

        var raced = AbortRaces.RaceAsync(gate.Task, signal, Subject);
        controller.Abort(reason);

        Assert.Same(reason, await Assert.ThrowsAsync<InvalidOperationException>(() => raced));

        // 被丢下的那半永远不完成也没关系——判据本来就要它能被丢下。
        gate.TrySetResult(0);
    }

    [Fact]
    public async Task AnAlreadyAbortedSignalFailsWithoutStartingAnything()
    {
        var controller = new AbortController();
        var reason = new InvalidOperationException("cancelled before creation");
        controller.Abort(reason);
        var started = 0;

        var raced = AbortRaces.CallAsync(
            () =>
            {
                started++;
                return Task.FromResult(1);
            },
            controller.Signal,
            Subject);

        Assert.Same(reason, await Assert.ThrowsAsync<InvalidOperationException>(() => raced));
        Assert.Equal(0, started);
    }

    [Fact]
    public async Task ANonErrorReasonIsWrappedWithItsRawValueAsTheCause()
    {
        var controller = new AbortController();
        controller.Abort("plain cancellation reason");

        var racer = AbortRaces.RaceAsync(
            Task.FromResult(0),
            controller.Signal,
            new SessionId("pre-aborted-value-s"));

        var error = await Assert.ThrowsAsync<AgentCreationAbortedException>(() => racer);

        Assert.Equal("agent \"pre-aborted-value-s\" creation aborted", error.Message);
        Assert.Equal("plain cancellation reason", error.Cause);
        // cause 不是异常，所以内层只能空着——两格在这种情况下**不同源**。
        Assert.Null(error.InnerException);
    }

    [Fact]
    public async Task AValueThatArrivesAfterCancellationIsReleasedExactlyOnce()
    {
        var controller = new AbortController();
        var reason = new InvalidOperationException("cancelled while opening");
        var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var released = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releases = 0;

        var raced = AbortRaces.CallAsync(
            () => gate.Task,
            controller.Signal,
            Subject,
            value =>
            {
                releases++;
                released.TrySetResult(value);
            });

        controller.Abort(reason);
        Assert.Same(reason, await Assert.ThrowsAsync<InvalidOperationException>(() => raced));

        // 中止之后操作**照样会完成**：它产出的东西必须有人收走，否则每取消一次漏一个。
        // ⚠️ 这里**不能**直接 `await released.Task`："没人回收"会让本用例挂住，
        // 而挂住既不是红也不是绿——旁边整个测试进程会一起停在那儿。
        gate.TrySetResult("handle");
        Assert.Same(released.Task, await Task.WhenAny(released.Task, Task.Delay(TimeSpan.FromSeconds(10))));
        Assert.Equal("handle", await released.Task);
        Assert.Equal(1, releases);
    }

    [Fact]
    public async Task AFailedOperationIsNotReleasedJustBecauseItWasAbandoned()
    {
        var controller = new AbortController();
        var reason = new InvalidOperationException("cancelled while opening");
        var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var released = 0;

        var raced = AbortRaces.CallAsync(
            () => gate.Task,
            controller.Signal,
            Subject,
            _ => released++);

        controller.Abort(reason);
        Assert.Same(reason, await Assert.ThrowsAsync<InvalidOperationException>(() => raced));

        // 操作自己失败时它什么都没产出——回收函数不该被叫。
        gate.TrySetException(new IOException("backend failed"));
        // ⚠️ 这一格有个窗口，**必须**先落到一个确定点再看计数：`ReleaseAsync` 是一条
        // **没人等**的续体，写完异常就立刻 `Assert.Equal(0, released)` 会读到"续体还没跑"的 0
        // ——那个 0 是真值，但它不构成判据（变异 M18 第一版就是这么绿的）。
        await Assert.ThrowsAsync<IOException>(() => gate.Task);
        await Task.Delay(TimeSpan.FromMilliseconds(50));

        Assert.Equal(0, released);
    }

    [Fact]
    public async Task ASynchronousThrowBecomesTheRacedRejection()
    {
        var controller = new AbortController();
        var failure = new IOException("thrown synchronously");

        var raced = AbortRaces.CallAsync<string>(
            () => throw failure,
            controller.Signal,
            Subject,
            _ => Assert.Fail("失败的操作没有产物可回收"));

        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => raced));
    }

    [Fact]
    public async Task ASuccessfulCallReturnsItsValueWithoutReleasing()
    {
        var controller = new AbortController();

        var value = await AbortRaces.CallAsync(
            () => Task.FromResult("value"),
            controller.Signal,
            Subject,
            _ => Assert.Fail("没有中止就不该回收"));

        Assert.Equal("value", value);
    }
}
