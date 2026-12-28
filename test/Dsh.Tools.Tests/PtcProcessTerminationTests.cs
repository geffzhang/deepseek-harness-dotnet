namespace Dsh.Tools.Tests;

/// <summary>
/// 受管进程终止与有界原始输出排空（上游
/// <c>ptc-runtime-node/tests/output-stream.spec.ts</c> 与
/// <c>tests/host-failures.spec.ts</c> 的受管清理判据）。
/// </summary>
public sealed class PtcProcessTerminationTests
{
    [Fact]
    public async Task T2665DrainsQueuedOutputAndAcceptsAlreadyEndedOrAbsentStream()
    {
        var stream = new FakeStream();
        var pending = PtcProcessTermination.DrainOutputAsync(stream, TimeSpan.FromSeconds(5));
        Assert.False(pending.IsCompleted);
        stream.EmitEnd();

        Assert.True(await pending.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(await PtcProcessTermination.DrainOutputAsync(stream, TimeSpan.FromSeconds(5)));
        Assert.True(await PtcProcessTermination.DrainOutputAsync(null, TimeSpan.FromSeconds(5)));
        Assert.Equal(0, stream.ResumeCount);
    }

    [Fact]
    public async Task T2666BoundsOutputDescriptorRetainedAfterProcessExit()
    {
        var stream = new FakeStream();
        var timer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        TimeSpan observed = default;
        var pending = PtcProcessTermination.DrainOutputAsync(stream, TimeSpan.FromMilliseconds(100), span =>
        {
            observed = span;
            return timer.Task;
        });
        Assert.False(pending.IsCompleted);

        timer.TrySetResult();
        Assert.False(await pending.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(TimeSpan.FromMilliseconds(100), observed);
        stream.Destroy();
        var destroyed = PtcProcessTermination.DrainOutputAsync(stream, TimeSpan.FromMilliseconds(100),
            _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously).Task);
        Assert.True(destroyed.IsCompleted);
        Assert.False(await destroyed.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task T2667ReportsIncompleteOutputOnCloseOrError()
    {
        foreach (var kind in new[] { "close", "error" })
        {
            var stream = new FakeStream();
            var pending = PtcProcessTermination.DrainOutputAsync(stream, TimeSpan.FromSeconds(5));
            if (kind == "close") stream.EmitClose();
            else stream.EmitError(new IOException("pipe failed"));
            Assert.False(await pending.WaitAsync(TimeSpan.FromSeconds(5)));
            stream.Destroy();
        }
    }

    [Fact]
    public async Task T2668FirstSettlementWinsOverLateAndRepeatedEvents()
    {
        var stream = new FakeStream();
        var pending = PtcProcessTermination.DrainOutputAsync(stream, TimeSpan.FromSeconds(5));
        stream.EmitEnd();
        stream.EmitClose();
        stream.EmitError(new IOException("late"));
        Assert.True(await pending.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task T2669TerminatesResumesAwaitsExitAndDestroysBothStreams()
    {
        var stdout = new FakeStream();
        var stderr = new FakeStream();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        done.SetException(new InvalidOperationException("done notification failed"));
        var handle = new FakeHandle(stdout, stderr, done.Task, exit.Task);

        var pending = PtcProcessTermination.TerminateProcessAsync(handle, TimeSpan.FromSeconds(5));
        Assert.Equal(1, handle.TerminateCount);
        Assert.Equal(1, stdout.ResumeCount);
        Assert.Equal(1, stderr.ResumeCount);
        Assert.False(pending.IsCompleted);

        exit.SetResult();
        stdout.EmitEnd();
        stderr.EmitEnd();

        Assert.True(await pending.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(1, stdout.DestroyCount);
        Assert.Equal(1, stderr.DestroyCount);
    }

    [Fact]
    public async Task T2670PropagatesManagedCleanupFailureButStillDestroysStreams()
    {
        var stdout = new FakeStream();
        var stderr = new FakeStream();
        var handle = new FakeHandle(stdout, stderr, Task.CompletedTask,
            Task.FromException(new InvalidOperationException("range cannot be observed")));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            PtcProcessTermination.TerminateProcessAsync(handle, TimeSpan.FromSeconds(5)));

        Assert.Equal("range cannot be observed", error.Message);
        Assert.Equal(1, stdout.DestroyCount);
        Assert.Equal(1, stderr.DestroyCount);
    }

    [Fact]
    public async Task T2671ReportsIncompleteDrainWhenEitherStreamIsBroken()
    {
        var stdout = new FakeStream();
        var stderr = new FakeStream();
        var handle = new FakeHandle(stdout, stderr, Task.CompletedTask, Task.CompletedTask);

        var pending = PtcProcessTermination.TerminateProcessAsync(handle, TimeSpan.FromSeconds(5));
        stdout.EmitEnd();
        stderr.EmitClose();

        Assert.False(await pending.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(1, stdout.DestroyCount);
        Assert.Equal(1, stderr.DestroyCount);
    }

    [Fact]
    public async Task T2672HandlesAbsentOutputStreams()
    {
        var handle = new FakeHandle(null, null, Task.CompletedTask, Task.CompletedTask);

        Assert.True(await PtcProcessTermination.TerminateProcessAsync(handle, TimeSpan.FromSeconds(5)));
        Assert.Equal(1, handle.TerminateCount);
    }

    [Theory]
    [InlineData("end", true)]
    [InlineData("close", false)]
    [InlineData("error", false)]
    [InlineData("grace", false)]
    public async Task T2985CancelsGraceTimerOnDrainSettlement(string outcome, bool expected)
    {
        // 上游 output-stream.ts:24 drainOutput 的 clearTimeout(timer)：每条流的结算都取消 grace 计时器。
        var stream = new FakeStream();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken? seenToken = null;
        TimeSpan observed = default;
        var pending = PtcProcessTermination.DrainOutputAsync(stream, TimeSpan.FromMilliseconds(123),
            cancelableDelay: (span, token) =>
            {
                seenToken = token;
                observed = span;
                return gate.Task;
            });
        Assert.False(pending.IsCompleted);
        Assert.NotNull(seenToken);
        Assert.False(seenToken!.Value.IsCancellationRequested);

        switch (outcome)
        {
            case "end": stream.EmitEnd(); break;
            case "close": stream.EmitClose(); break;
            case "error": stream.EmitError(new IOException("pipe failed")); break;
            case "grace": gate.SetResult(); break;
        }

        Assert.Equal(expected, await pending.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(seenToken.Value.IsCancellationRequested);
        Assert.Equal(TimeSpan.FromMilliseconds(123), observed);
        Assert.Equal(0, stream.ListenerCount);
    }

    [Fact]
    public async Task T2986GivesEachOutputStreamAnIndependentCancelableGraceTimer()
    {
        var stdout = new FakeStream();
        var stderr = new FakeStream();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tokens = new List<CancellationToken>();
        var gates = new List<TaskCompletionSource>();
        var handle = new FakeHandle(stdout, stderr, done.Task, exit.Task);

        var pending = PtcProcessTermination.TerminateProcessAsync(handle, TimeSpan.FromSeconds(5),
            cancelableDelay: (_, token) =>
            {
                var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                tokens.Add(token);
                gates.Add(gate);
                return gate.Task;
            });
        Assert.Equal(1, handle.TerminateCount);
        done.SetResult();
        exit.SetResult();
        for (var i = 0; i < 100 && tokens.Count < 2; i++) await Task.Delay(5);
        Assert.Equal(2, tokens.Count);
        Assert.NotEqual(tokens[0], tokens[1]);
        Assert.False(tokens[0].IsCancellationRequested);
        Assert.False(tokens[1].IsCancellationRequested);

        stdout.EmitEnd();
        stderr.EmitClose();
        Assert.False(await pending.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(tokens[0].IsCancellationRequested);
        Assert.True(tokens[1].IsCancellationRequested);
        Assert.Equal(0, stdout.ListenerCount);
        Assert.Equal(0, stderr.ListenerCount);
        foreach (var gate in gates) gate.SetResult();
    }

    [Fact]
    public async Task T2987DoesNotCreateGraceTimerForAbsentEndedOrDestroyedStreams()
    {
        var calls = 0;
        Func<TimeSpan, CancellationToken, Task> clock = (_, _) =>
        {
            calls++;
            return Task.CompletedTask;
        };
        Assert.True(await PtcProcessTermination.DrainOutputAsync(null, TimeSpan.FromSeconds(5), cancelableDelay: clock));
        var ended = new FakeStream();
        ended.EmitEnd();
        Assert.True(await PtcProcessTermination.DrainOutputAsync(ended, TimeSpan.FromSeconds(5), cancelableDelay: clock));
        var destroyed = new FakeStream();
        destroyed.Destroy();
        Assert.False(await PtcProcessTermination.DrainOutputAsync(destroyed, TimeSpan.FromSeconds(5), cancelableDelay: clock));
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task T2988IgnoresLateTimerCompletionAfterDrainSettled()
    {
        var stream = new FakeStream();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken? seenToken = null;
        var pending = PtcProcessTermination.DrainOutputAsync(stream, TimeSpan.FromSeconds(5),
            cancelableDelay: (_, token) =>
            {
                seenToken = token;
                return gate.Task;
            });
        stream.EmitEnd();
        Assert.True(await pending.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(seenToken!.Value.IsCancellationRequested);
        gate.SetResult();
        Assert.True(await pending);
    }

    private sealed class FakeHandle(
        IManagedRawOutputStream? stdout,
        IManagedRawOutputStream? stderr,
        Task done,
        Task exit) : IManagedProcessHandle
    {
        public int TerminateCount { get; private set; }

        public IManagedRawOutputStream? Stdout => stdout;

        public IManagedRawOutputStream? Stderr => stderr;

        public Task Done => done;

        public Task WaitForExitAsync() => exit;

        public void Terminate() => TerminateCount++;
    }

    private sealed class FakeStream : IManagedRawOutputStream
    {
        public bool ReadableEnded { get; private set; }

        public bool Destroyed { get; private set; }

        public int ResumeCount { get; private set; }

        public int DestroyCount { get; private set; }

        public int ListenerCount => (End?.GetInvocationList().Length ?? 0)
            + (Close?.GetInvocationList().Length ?? 0)
            + (Error?.GetInvocationList().Length ?? 0);

        public event Action? End;

        public event Action? Close;

        public event Action<Exception>? Error;

        public void Resume() => ResumeCount++;

        public void Destroy()
        {
            Destroyed = true;
            DestroyCount++;
        }

        public void EmitEnd()
        {
            ReadableEnded = true;
            End?.Invoke();
        }

        public void EmitClose() => Close?.Invoke();

        public void EmitError(Exception error) => Error?.Invoke(error);

        public void Dispose() => Destroy();
    }
}
