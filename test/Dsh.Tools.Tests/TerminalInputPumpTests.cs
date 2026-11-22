namespace Dsh.Tools.Tests;

using System.Text;
using System.Threading.Channels;

/// <summary>
/// 终端输入泵判据（上游 <c>api/terminal-controller/tests/terminal.spec.ts</c> 的输入面）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 拒绝不是失败。</b> 三档拒绝（read-only / not-running / 半关闭）都回带原因的 ack，
/// 连接仍然健康；只有序号断档、超限、provider 报错才让附着失败。这条区分是本组的核心。
/// </para>
/// <para>
/// <b>⚠️ 输入与输出走同一条有序队列。</b> 所以 ack 的顺序就是命令被接受/拒绝的顺序，
/// 而 "resize 先广播 state 再 ack" 也是队列顺序的直接后果。
/// </para>
/// </remarks>
public sealed class TerminalInputPumpTests
{
    private static WebTerminalInfo Info => new(
        "terminal-test",
        "bash",
        new TerminalShell("/bin/bash", ["-i"], "bash"),
        "/workspace",
        80,
        24,
        "running");

    private sealed class FakeHandle : ISubprocessTerminalHandle
    {
        private readonly Channel<byte[]> _output = Channel.CreateUnbounded<byte[]>();
        private readonly TaskCompletionSource<SubprocessOutcome> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Pid => 123;

        public IAsyncEnumerable<byte[]> Output => _output.Reader.ReadAllAsync();

        public Task<SubprocessOutcome> Done => _done.Task;

        public List<string> Writes { get; } = [];

        public List<(int Cols, int Rows)> Resizes { get; } = [];

        /// <summary>下一次写要等这个闸门（模拟 in-flight）。</summary>
        public TaskCompletionSource? WriteGate { get; set; }

        /// <summary>写进入时完成（判据用它确认"已开始"）。</summary>
        public TaskCompletionSource? WriteEntered { get; set; }

        /// <summary>非空时写抛出它。</summary>
        public Exception? WriteFailure { get; set; }

        public void Emit(string text) => _output.Writer.TryWrite(Encoding.UTF8.GetBytes(text));

        public void EmitBytesHelper(byte[] bytes) => _output.Writer.TryWrite(bytes);

        public void EndOutput() => _output.Writer.TryComplete();

        public void Exit(long exitCode)
        {
            _output.Writer.TryComplete();
            _done.TrySetResult(new SubprocessOutcome(exitCode, null));
        }

        /// <summary>
        /// 只让 `Done` 完成、**不**结束输出流——用于"进程已完成但输出仍在排空"那一档
        /// （判据要在这段时间里看到 <c>not-running</c> 拒绝，而 <c>info.state</c> 还是 running）。
        /// </summary>
        public void ExitProbeOnly(long exitCode) => _done.TrySetResult(new SubprocessOutcome(exitCode, null));

        public async Task WriteAsync(string data, CancellationToken signal = default)
        {
            Writes.Add(data);
            WriteEntered?.TrySetResult();
            if (WriteGate is { } gate) await gate.Task.ConfigureAwait(false);
            if (WriteFailure is { } failure)
            {
                WriteFailure = null;
                throw failure;
            }
        }

        public Task ResizeAsync(int cols, int rows, CancellationToken signal = default)
        {
            Resizes.Add((cols, rows));
            return Task.CompletedTask;
        }

        public Task<SubprocessTerminalActivity> InspectActivityAsync() =>
            Task.FromResult(new SubprocessTerminalActivity(TerminalActivityState.Unknown, 0));

        public Task TerminateAsync()
        {
            _output.Writer.TryComplete();
            _done.TrySetResult(new SubprocessOutcome(0, null));
            return Task.CompletedTask;
        }
    }

    /// <summary>可编程的输入通道（上游 <c>inputChannel</c>）；<see cref="Dispose"/> 会唤醒挂起的读。</summary>
    private sealed class InputChannel : IAsyncEnumerator<TerminalInput>
    {
        private readonly Channel<TerminalInput> _channel = Channel.CreateUnbounded<TerminalInput>();

        public TerminalInput Current { get; private set; } = null!;

        public void Push(TerminalInput command) => _channel.Writer.TryWrite(command);

        public void End() => _channel.Writer.TryComplete();

        public async ValueTask<bool> MoveNextAsync()
        {
            try
            {
                if (!await _channel.Reader.WaitToReadAsync().ConfigureAwait(false)) return false;
                if (!_channel.Reader.TryRead(out var command)) return false;
                Current = command;
                return true;
            }
            catch (ChannelClosedException)
            {
                return false;
            }
        }

        public ValueTask DisposeAsync()
        {
            // `return` 掉迭代器要唤醒挂起的读——这正是上游 `uplink.return()` 的语义。
            _channel.Writer.TryComplete();
            return ValueTask.CompletedTask;
        }
    }

    private static readonly TerminalLimits Limits = new(1000, 200, 100);

    private static async Task<(BrowserTerminal Terminal, FakeHandle Handle, InputChannel Input, CancellationTokenSource Abort, IAsyncEnumerator<TerminalFrame> Iterator, TerminalFrame Baseline)>
        AttachAsync(BrowserTerminal terminal, FakeHandle handle)
    {
        var input = new InputChannel();
        var abort = new CancellationTokenSource();
        var iterator = terminal.AttachAsync(input, Limits, abort.Token).GetAsyncEnumerator();
        Assert.True(await iterator.MoveNextAsync());
        return (terminal, handle, input, abort, iterator, iterator.Current);
    }

    private static async Task<TerminalFrame> NextAsync(IAsyncEnumerator<TerminalFrame> iterator)
    {
        Assert.True(await iterator.MoveNextAsync(), "终端流在预期帧之前结束了");
        return iterator.Current;
    }

    /// <summary>读到指定类型为止（用于跳过中间 state 帧）。</summary>
    private static async Task<TerminalFrame> NextOfTypeAsync(IAsyncEnumerator<TerminalFrame> iterator, TerminalFrameType type)
    {
        for (var attempt = 0; attempt < 10; attempt += 1)
        {
            var frame = await NextAsync(iterator);
            if (frame.Type == type) return frame;
        }

        throw new InvalidOperationException($"读到 10 帧仍未见 {type}");
    }

    [Fact]
    public async Task PreservesSplitUtf8AndGivesInputControlOnlyToTheNewestAttachment()
    {
        var handle = new FakeHandle();
        await using var terminal = new BrowserTerminal(handle, Info, 100, 100_000);
        var first = await AttachAsync(terminal, handle);
        try
        {
            var encoded = Encoding.UTF8.GetBytes("终端");
            handle.EmitBytesHelper(encoded[..2]);
            await Task.Delay(30);
            handle.EmitBytesHelper(encoded[2..]);

            var output = await NextOfTypeAsync(first.Iterator, TerminalFrameType.Output);
            Assert.Equal("终端", output.Data);

            var second = await AttachAsync(terminal, handle);
            try
            {
                Assert.True(second.Baseline.Writable);

                // 旧附着收到 writable=false 的状态帧。
                var demoted = await NextAsync(first.Iterator);
                Assert.Equal(TerminalFrameType.State, demoted.Type);
                Assert.False(demoted.Writable);

                // 旧附着再发输入 ⇒ read-only 拒绝，且**没有**真的写进终端。
                first.Input.Push(TerminalInput.Write(1, "refused"));
                var refusal = await NextAsync(first.Iterator);
                Assert.Equal(TerminalFrameType.Ack, refusal.Type);
                Assert.Equal(1, refusal.Sequence);
                Assert.Equal(TerminalRefusals.ReadOnly, refusal.Refusal);

                // 新附着发输入 ⇒ 接受并真的写了。
                second.Input.Push(TerminalInput.Write(1, "\t"));
                var accepted = await NextAsync(second.Iterator);
                Assert.Equal(TerminalFrameType.Ack, accepted.Type);
                Assert.Equal(1, accepted.Sequence);
                Assert.Null(accepted.Refusal);
                await WaitUntilAsync(() => handle.Writes.Count == 1);
                Assert.Equal(["\t"], handle.Writes);

                // 断开旧附着之后，新附着仍能改尺寸：先广播 state，再 ack。
                await first.Abort.CancelAsync();
                await first.Iterator.DisposeAsync();

                second.Input.Push(TerminalInput.Resize(2, 100, 30));
                var resized = await NextOfTypeAsync(second.Iterator, TerminalFrameType.State);
                Assert.True(resized.Writable);
                Assert.Equal(100, resized.Info?.Cols);
                Assert.Equal(30, resized.Info?.Rows);

                var resizeAck = await NextOfTypeAsync(second.Iterator, TerminalFrameType.Ack);
                Assert.Equal(2, resizeAck.Sequence);
                await WaitUntilAsync(() => handle.Resizes.Count == 1);
                Assert.Equal((100, 30), handle.Resizes[0]);
            }
            finally
            {
                await second.Abort.CancelAsync();
                await second.Iterator.DisposeAsync();
            }
        }
        finally
        {
            await terminal.DisposeAsync();
        }
    }

    [Fact]
    public async Task AcknowledgesProviderAcceptanceInOrderAndJoinsInFlightInputOnDetach()
    {
        var handle = new FakeHandle();
        await using var terminal = new BrowserTerminal(handle, Info, 100, 100_000);
        var view = await AttachAsync(terminal, handle);
        try
        {
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            handle.WriteEntered = entered;
            handle.WriteGate = release;

            view.Input.Push(TerminalInput.Write(1, "accepted"));
            view.Input.Push(TerminalInput.Write(2, "cancelled"));
            view.Input.Push(TerminalInput.Resize(3, 100, 30));

            await entered.Task;
            Assert.Single(handle.Writes);
            Assert.Empty(handle.Resizes);

            await view.Abort.CancelAsync();
            var closing = view.Iterator.DisposeAsync().AsTask();
            await Task.Yield();
            Assert.False(closing.IsCompleted);

            // 放开闸门后，detach 才能完成；期间那条被取消的命令没有执行。
            release.TrySetResult();
            await closing;
            Assert.Equal(["accepted"], handle.Writes);
            Assert.Empty(handle.Resizes);
        }
        finally
        {
            await terminal.DisposeAsync();
        }
    }

    [Fact]
    public async Task HalfClosesInputWhileContinuingToPublishOutputAndExitState()
    {
        var handle = new FakeHandle();
        await using var terminal = new BrowserTerminal(handle, Info, 100, 100_000);
        var view = await AttachAsync(terminal, handle);
        try
        {
            view.Input.Push(TerminalInput.Write(1, "exit\r"));
            view.Input.End();

            var ack = await NextOfTypeAsync(view.Iterator, TerminalFrameType.Ack);
            Assert.Equal(1, ack.Sequence);
            Assert.Null(ack.Refusal);

            handle.Emit("last output");
            handle.Exit(3);

            var output = await NextOfTypeAsync(view.Iterator, TerminalFrameType.Output);
            Assert.Equal("last output", output.Data);

            var state = await NextOfTypeAsync(view.Iterator, TerminalFrameType.State);
            Assert.False(state.Writable);
            Assert.Equal(3, state.Info?.ExitCode);
        }
        finally
        {
            await view.Abort.CancelAsync();
            await view.Iterator.DisposeAsync();
        }
    }

    [Theory]
    [InlineData("gap")]
    [InlineData("oversized")]
    [InlineData("cols-too-large")]
    [InlineData("rows-zero")]
    public async Task RejectsInvalidInputBeforeExecutingIt(string kind)
    {
        var handle = new FakeHandle();
        await using var terminal = new BrowserTerminal(handle, Info, 100, 100_000);
        var view = await AttachAsync(terminal, handle);
        try
        {
            switch (kind)
            {
                case "gap":
                    view.Input.Push(TerminalInput.Write(2, "gap"));
                    break;
                case "oversized":
                    view.Input.Push(TerminalInput.Write(1, new string('界', 334)));
                    break;
                case "cols-too-large":
                    view.Input.Push(TerminalInput.Resize(1, 201, 24));
                    break;
                default:
                    view.Input.Push(TerminalInput.Resize(1, 80, 0));
                    break;
            }

            await Assert.ThrowsAnyAsync<Exception>(async () => await NextAsync(view.Iterator));
            Assert.Empty(handle.Writes);
            Assert.Empty(handle.Resizes);
        }
        finally
        {
            await view.Abort.CancelAsync();
            await view.Iterator.DisposeAsync();
        }
    }

    [Fact]
    public async Task RefusesQueuedInputOnceTheProcessCompletesWhileOutputIsStillDraining()
    {
        var handle = new FakeHandle();
        await using var terminal = new BrowserTerminal(handle, Info, 100, 100_000);
        var view = await AttachAsync(terminal, handle);
        try
        {
            handle.ExitProbeOnly(0);
            await Task.Delay(50);
            Assert.Equal("running", terminal.Info.State);

            view.Input.Push(TerminalInput.Write(1, "late"));
            var refusal = await NextOfTypeAsync(view.Iterator, TerminalFrameType.Ack);
            Assert.Equal(1, refusal.Sequence);
            Assert.Equal(TerminalRefusals.NotRunning, refusal.Refusal);
            Assert.Empty(handle.Writes);

            handle.Emit("FINAL OUTPUT");
            // 上游这里用的是 `output.end('FINAL OUTPUT')`——**写入并结束**。
            // 只写不结束的话，`consume` 永远停在 `await foreach` 上，`exited` 状态不会发布。
            handle.EndOutput();
            var output = await NextOfTypeAsync(view.Iterator, TerminalFrameType.Output);
            Assert.Equal("FINAL OUTPUT", output.Data);

            var state = await NextOfTypeAsync(view.Iterator, TerminalFrameType.State);
            Assert.False(state.Writable);
            Assert.Equal("exited", state.Info?.State);
        }
        finally
        {
            await view.Abort.CancelAsync();
            await view.Iterator.DisposeAsync();
        }
    }

    [Fact]
    public async Task RefusesInputAfterExitWithoutEndingTheScreenAttachment()
    {
        var handle = new FakeHandle();
        await using var terminal = new BrowserTerminal(handle, Info, 100, 100_000);
        var view = await AttachAsync(terminal, handle);
        try
        {
            handle.Exit(0);

            var state = await NextOfTypeAsync(view.Iterator, TerminalFrameType.State);
            Assert.False(state.Writable);

            view.Input.Push(TerminalInput.Write(1, "late"));
            var refusal = await NextOfTypeAsync(view.Iterator, TerminalFrameType.Ack);
            Assert.Equal(TerminalRefusals.NotRunning, refusal.Refusal);

            // 附着仍然活着：改名会广播 state。
            terminal.Rename("finished");
            var renamed = await NextOfTypeAsync(view.Iterator, TerminalFrameType.State);
            Assert.Equal("finished", renamed.Info?.Title);
            Assert.Empty(handle.Writes);
        }
        finally
        {
            await view.Abort.CancelAsync();
            await view.Iterator.DisposeAsync();
        }
    }

    [Fact]
    public async Task ReportsANonErrorProviderInputRejectionThroughTheAttachment()
    {
        var handle = new FakeHandle();
        await using var terminal = new BrowserTerminal(handle, Info, 100, 100_000);
        var view = await AttachAsync(terminal, handle);
        try
        {
            handle.WriteFailure = new InvalidOperationException("remote input failed");
            view.Input.Push(TerminalInput.Write(1, "input"));

            var error = await Assert.ThrowsAnyAsync<Exception>(async () => await NextAsync(view.Iterator));
            Assert.Contains("remote input failed", error.Message, StringComparison.Ordinal);
        }
        finally
        {
            await view.Abort.CancelAsync();
            await view.Iterator.DisposeAsync();
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 200 && !condition(); attempt += 1)
        {
            await Task.Delay(5);
        }

        Assert.True(condition(), "条件在 1 秒内没有成立");
    }
}
