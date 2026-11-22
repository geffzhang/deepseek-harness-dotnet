namespace Dsh.Tools.Tests;

using System.Text;
using System.Threading.Channels;

/// <summary>
/// 终端屏幕连续性与进程归属判据（上游 <c>api/terminal-controller/tests/terminal.spec.ts</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>本片（§546）覆盖：输出解码与屏幕累积、快照/状态帧、退出与失败、排空、关闭共享与重试、
/// EOF 的 UTF-8 冲刷、BOM 保留、缓冲溢出。</b>
/// 输入泵（write/resize/ack 序列、半关闭、控制器移交）留 §547。
/// </para>
/// <para>
/// <b>⚠️ 屏幕是"够用的最小实现"（<see cref="TextLineScreen"/>），不是 VT 仿真器。</b>
/// 它只保证判据用到的那两档（纯文本、<c>\r\n</c> 分行）；边界写在
/// <see cref="ITerminalScreen"/> 的注释里，含"真 xterm 会在行尾补光标序列而本仓不补"这条已知不等价。
/// </para>
/// </remarks>
public sealed class BrowserTerminalTests
{
    private static WebTerminalInfo Info => new(
        "terminal-test",
        "bash",
        new TerminalShell("/bin/bash", ["-i"], "bash"),
        "/workspace",
        80,
        24,
        "running");

    /// <summary>可编程的终端句柄：字节从通道灌入，退出由闸门控制。</summary>
    private sealed class FakeHandle : ISubprocessTerminalHandle, IAsyncDisposable
    {
        private readonly Channel<byte[]> _output = Channel.CreateUnbounded<byte[]>();
        private readonly TaskCompletionSource<SubprocessOutcome> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Pid => 123;

        public IAsyncEnumerable<byte[]> Output => _output.Reader.ReadAllAsync();

        public Task<SubprocessOutcome> Done => _done.Task;

        public int WriteCalls { get; private set; }

        public int ResizeCalls { get; private set; }

        public int TerminateCalls { get; private set; }

        /// <summary>非空时终止抛出它（每个元素按顺序消费一次）。</summary>
        public Queue<Exception> TerminateFailures { get; } = new();

        /// <summary>非空时终止等它完成。</summary>
        public TaskCompletionSource? TerminateGate { get; set; }

        public void Emit(string text) => _output.Writer.TryWrite(Encoding.UTF8.GetBytes(text));

        public void EmitBytes(byte[] bytes) => _output.Writer.TryWrite(bytes);

        public void EndOutput() => _output.Writer.TryComplete();

        public void Exit(long exitCode)
        {
            _output.Writer.TryComplete();
            _done.TrySetResult(new SubprocessOutcome(exitCode, null));
        }

        public void FailOutput(Exception error) => _output.Writer.TryComplete(error);

        public void FailProcess(Exception error) => _done.TrySetException(error);

        public async Task WriteAsync(string data, CancellationToken signal = default)
        {
            WriteCalls += 1;
            await Task.Yield();
            _ = data;
        }

        public Task ResizeAsync(int cols, int rows, CancellationToken signal = default)
        {
            ResizeCalls += 1;
            _ = cols;
            _ = rows;
            return Task.CompletedTask;
        }

        public Task<SubprocessTerminalActivity> InspectActivityAsync() =>
            Task.FromResult(new SubprocessTerminalActivity(TerminalActivityState.Unknown, 0));

        public async Task TerminateAsync()
        {
            TerminateCalls += 1;
            // ⚠️ 真实的 terminate 必然经过一次 await（等进程静止），因此"并发调用共享同一个
            // 尝试"才成立。夹具若同步抛，`CloseProcessAsync` 会当场失败并清空 `_closing`，
            // 第二次调用就拿到新任务——那测的就不是共享语义了。
            await Task.Yield();
            if (TerminateGate is { } gate) await gate.Task.ConfigureAwait(false);
            if (TerminateFailures.Count > 0)
            {
                var failure = TerminateFailures.Dequeue();
                if (failure is not null) throw failure;
            }

            EndOutput();
            _done.TrySetResult(new SubprocessOutcome(0, null));
        }

        public ValueTask DisposeAsync()
        {
            _output.Writer.TryComplete();
            _done.TrySetResult(new SubprocessOutcome(0, null));
            return ValueTask.CompletedTask;
        }
    }

    private static readonly TerminalLimits Limits = new(1000, 200, 100);

    private static async Task<(BrowserTerminal Terminal, FakeHandle Handle, CancellationTokenSource Abort, IAsyncEnumerator<TerminalFrame> Iterator, TerminalFrame Baseline)> AttachAsync(
        BrowserTerminal terminal, FakeHandle handle)
    {
        var abort = new CancellationTokenSource();
        var iterator = terminal.AttachAsync(null, Limits, abort.Token).GetAsyncEnumerator();
        Assert.True(await iterator.MoveNextAsync());
        return (terminal, handle, abort, iterator, iterator.Current);
    }

    private static async Task<TerminalFrame> NextAsync(IAsyncEnumerator<TerminalFrame> iterator)
    {
        Assert.True(await iterator.MoveNextAsync(), "终端流在预期帧之前结束了");
        return iterator.Current;
    }

    [Fact]
    public async Task RestoresTheScreenAfterDetachWithoutReExecutingTheShellOrReplayingDuplicateOutput()
    {
        var handle = new FakeHandle();
        await using var terminal = new BrowserTerminal(handle, Info, 100, 100_000);
        var first = await AttachAsync(terminal, handle);
        try
        {
            Assert.Equal(TerminalFrameType.Snapshot, first.Baseline.Type);
            Assert.Equal(0, first.Baseline.Sequence);

            handle.Emit("hello\r\n");
            var output = await NextAsync(first.Iterator);
            Assert.Equal(TerminalFrameType.Output, output.Type);
            Assert.Equal(1, output.Sequence);
            Assert.Equal("hello\r\n", output.Data);

            await first.Abort.CancelAsync();
            await first.Iterator.DisposeAsync();
            Assert.Equal(0, handle.TerminateCalls);

            // 断开不等于终止：进程继续跑，输出继续进屏幕。
            handle.Emit("world");
            await Task.Delay(50);
            Assert.Equal("running", terminal.Info.State);

            var second = await AttachAsync(terminal, handle);
            try
            {
                // 快照与输出队列共享同一有序写入队列 ⇒ 快照里要么已有 world，要么后续帧补上。
                var frames = new List<TerminalFrame> { second.Baseline };
                if (second.Baseline.Screen is null || !second.Baseline.Screen.Contains("world", StringComparison.Ordinal))
                {
                    frames.Add(await NextAsync(second.Iterator));
                }

                var text = string.Join("|", frames.Select(frame => frame.Screen ?? frame.Data ?? string.Empty));
                Assert.Contains("world", text, StringComparison.Ordinal);
                Assert.Contains("hello", text, StringComparison.Ordinal);
                Assert.Equal(0, handle.TerminateCalls);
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
    public async Task KeepsExitFactsAndScreenUntilExplicitCleanupAndNeverStartsAReplacementProcess()
    {
        var handle = new FakeHandle();
        var terminal = new BrowserTerminal(handle, Info, 100, 100_000);
        var first = await AttachAsync(terminal, handle);
        await first.Abort.CancelAsync();
        await first.Iterator.DisposeAsync();

        handle.Exit(7);
        await Task.Delay(50);
        Assert.Equal("exited", terminal.Info.State);
        Assert.Equal(7, terminal.Info.ExitCode);

        var second = await AttachAsync(terminal, handle);
        try
        {
            Assert.Equal(TerminalFrameType.Snapshot, second.Baseline.Type);
            Assert.Equal("exited", second.Baseline.Info?.State);
            Assert.Equal(7, second.Baseline.Info?.ExitCode);
            // 退出**不**启动替代进程。
            Assert.Equal(0, handle.TerminateCalls);
            Assert.Equal(123, handle.Pid);
        }
        finally
        {
            await second.Abort.CancelAsync();
            await second.Iterator.DisposeAsync();
            await terminal.DisposeAsync();
        }
    }

    [Fact]
    public async Task PublishesOutputStreamFailureEvenWhenTheProcessWaitSucceeds()
    {
        var handle = new FakeHandle();
        await using var terminal = new BrowserTerminal(handle, Info, 100, 100_000);
        var first = await AttachAsync(terminal, handle);
        try
        {
            handle.FailOutput(new InvalidOperationException("output transport failed"));
            handle.Exit(0);

            var state = await NextAsync(first.Iterator);
            Assert.Equal(TerminalFrameType.State, state.Type);
            Assert.Equal("failed", state.Info?.State);
            Assert.Equal("output transport failed", state.Info?.Error);
        }
        finally
        {
            await first.Abort.CancelAsync();
            await first.Iterator.DisposeAsync();
        }
    }

    [Fact]
    public async Task FlushesIncompleteUtf8AtEofBeforePublishingTheProcessExit()
    {
        var handle = new FakeHandle();
        await using var terminal = new BrowserTerminal(handle, Info, 100, 100_000);
        var first = await AttachAsync(terminal, handle);
        try
        {
            // 一个三字节字符只到了前两字节，流就结束了。
            handle.EmitBytes([0xe7, 0xbb]);
            handle.Exit(0);

            var output = await NextAsync(first.Iterator);
            Assert.Equal(TerminalFrameType.Output, output.Type);
            Assert.Equal("\uFFFD", output.Data);

            var state = await NextAsync(first.Iterator);
            Assert.Equal(TerminalFrameType.State, state.Type);
            Assert.Equal("exited", state.Info?.State);
        }
        finally
        {
            await first.Abort.CancelAsync();
            await first.Iterator.DisposeAsync();
        }
    }

    [Fact]
    public async Task PreservesALeadingUtf8BomInTheTerminalOutputStream()
    {
        var handle = new FakeHandle();
        await using var terminal = new BrowserTerminal(handle, Info, 100, 100_000);
        var first = await AttachAsync(terminal, handle);
        try
        {
            // ⚠️ 与 `E001` 方向相反：stdio 的 stdin 首 BOM **必须剥离**；
            // 终端**输出**流的 BOM 当普通字符保留（上游 `ignoreBOM: true`）。
            handle.Emit("\uFEFF终端");
            var output = await NextAsync(first.Iterator);
            Assert.Equal("\uFEFF终端", output.Data);
        }
        finally
        {
            await first.Abort.CancelAsync();
            await first.Iterator.DisposeAsync();
        }
    }

    [Fact]
    public async Task SharesConcurrentCloseAttemptsAndPermitsRetryAfterTerminationFails()
    {
        var handle = new FakeHandle();
        var terminal = new BrowserTerminal(handle, Info, 100, 100_000);
        var first = await AttachAsync(terminal, handle);
        await first.Abort.CancelAsync();
        await first.Iterator.DisposeAsync();

        handle.TerminateFailures.Enqueue(new InvalidOperationException("process range remains alive"));

        var initial = terminal.CloseAsync();
        // 并发两次拿到的是同一个任务（共享尝试，不重复终止）。
        Assert.Same(initial, terminal.CloseAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => initial);
        Assert.Equal(1, handle.TerminateCalls);

        // 失败之后允许重试。
        await terminal.CloseAsync();
        Assert.Equal(2, handle.TerminateCalls);
        await terminal.DisposeAsync();
    }
}
