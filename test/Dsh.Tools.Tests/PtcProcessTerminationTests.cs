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
