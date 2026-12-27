namespace Dsh.Tools.Tests;

using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using Dsh.Infra;
using Dsh.Ptc.Runtime;
using Dsh.Sandbox;
using Dsh.Session;

/// <summary>
/// 宿主侧原生 stdout/stderr 增量解码、<c>end</c> flush、stderr 尾窗与输出流错误收敛
/// （上游 <c>ptc-runtime-node/tests/host-failures.spec.ts</c> 的原生输出判据面）。
/// </summary>
public sealed class PtcNativeOutputTests
{
    [Fact]
    public void T2757DecodesSplitUtf8SequencesAndRetainsBom()
    {
        var process = new FakeProcess();
        var admitted = new List<string>();
        using var output = new PtcNativeOutput(process, new PtcNativeOutputOptions(64, admitted.Add, _ => { }));

        var streams = new (Action<byte[]> Emit, Action End)[]
        {
            (process.EmitStdout, process.Out.FinishEnd),
            (process.EmitStderr, process.Err.FinishEnd),
        };
        foreach (var (emit, end) in streams)
        {
            emit(new byte[] { 0xef, 0xbb, 0xbf });
            emit(new byte[] { 0xe2 });
            emit(new byte[] { 0x82, 0xac });
            emit(new byte[] { 0xe2 });
            end();
        }

        Assert.Equal(6, admitted.Count);
        Assert.Equal(2, admitted.Count(text => text == "﻿"));
        Assert.Equal(2, admitted.Count(text => text == "€"));
        Assert.Equal(2, admitted.Count(text => text == "�"));
    }

    [Fact]
    public void T2758FlushOnEndPreservesIncompleteFinalUtf8()
    {
        var process = new FakeProcess();
        var admitted = new List<string>();
        using var output = new PtcNativeOutput(process, new PtcNativeOutputOptions(64, admitted.Add, _ => { }));

        process.EmitStdout(new byte[] { 0xe2 });
        Assert.Empty(admitted);

        process.Out.FinishEnd();
        Assert.Equal(["�"], admitted);
    }

    [Fact]
    public void T2759KeepsSeparateDecodersForStdoutAndStderr()
    {
        var process = new FakeProcess();
        var admitted = new List<string>();
        using var output = new PtcNativeOutput(process, new PtcNativeOutputOptions(64, admitted.Add, _ => { }));

        process.EmitStdout(new byte[] { 0xe2, 0x82 });
        process.EmitStderr(new byte[] { 0xe2 });
        process.EmitStdout(new byte[] { 0xac });
        process.EmitStderr(new byte[] { 0x82, 0xac });
        process.Out.FinishEnd();
        process.Err.FinishEnd();

        Assert.Equal(["€", "€"], admitted);
        Assert.Equal("€", output.Stderr);
    }

    [Fact]
    public void T2760BoundsStderrTailWhileAdmittingEveryChunk()
    {
        var process = new FakeProcess();
        var admitted = new List<string>();
        using var output = new PtcNativeOutput(process, new PtcNativeOutputOptions(6, admitted.Add, _ => { }));

        process.EmitStderr(Encoding.UTF8.GetBytes("abcdef"));
        process.EmitStderr(Encoding.UTF8.GetBytes("ghij"));
        process.Err.FinishEnd();

        Assert.Equal(["abcdef", "ghij"], admitted);
        Assert.Equal("efghij", output.Stderr);
    }

    [Fact]
    public void T2761ReportsBrokenStdoutPipe()
    {
        var process = new FakeProcess();
        var errors = new List<Exception>();
        using var output = new PtcNativeOutput(process, new PtcNativeOutputOptions(64, _ => { }, errors.Add));

        process.Out.Fail(new IOException("stdout closed"));

        Assert.Single(errors);
        Assert.Equal("stdout closed", errors[0].Message);
    }

    [Fact]
    public void T2762ReportsBrokenStderrPipe()
    {
        var process = new FakeProcess();
        var errors = new List<Exception>();
        using var output = new PtcNativeOutput(process, new PtcNativeOutputOptions(64, _ => { }, errors.Add));

        process.Err.Fail(new IOException("stderr closed"));

        Assert.Single(errors);
        Assert.Equal("stderr closed", errors[0].Message);
    }

    [Fact]
    public void T2763DisposeDetachesAllOutputListeners()
    {
        var process = new FakeProcess();
        var admitted = new List<string>();
        var errors = new List<Exception>();
        var output = new PtcNativeOutput(process, new PtcNativeOutputOptions(64, admitted.Add, errors.Add));

        output.Dispose();
        output.Dispose();

        process.EmitStdout(Encoding.UTF8.GetBytes("late"));
        process.EmitStderr(Encoding.UTF8.GetBytes("late"));
        process.Out.FinishEnd();
        process.Err.FinishEnd();
        process.Out.Fail(new IOException("late"));
        process.Err.Fail(new IOException("late"));

        Assert.Empty(admitted);
        Assert.Empty(errors);
        Assert.Equal(string.Empty, output.Stderr);
    }

    [Fact]
    public async Task T2764HostExecutionFlushesIncompleteNativeOutputOnEnd()
    {
        var process = new FakeProcess();
        var run = PtcHostExecution.RunAsync(Options(), (_, _) => Task.FromResult<IPtcHostProcess>(process),
            afterExitFrames: () => Task.CompletedTask);
        process.Transport.Push(Obj(("type", Str("ready"))));
        await WaitForAsync(() => process.Transport.Written.Count >= 1);

        process.EmitStdout(new byte[] { 0xe2 });
        process.Out.FinishEnd();
        process.Transport.Push(Obj(("type", Str("done"))));

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Null(result.Error);
        Assert.Equal(["�"], result.Logs);
    }

    [Fact]
    public async Task T2765HostExecutionReportsBrokenRawStdoutPipe()
    {
        var process = new FakeProcess();
        var run = PtcHostExecution.RunAsync(Options(), (_, _) => Task.FromResult<IPtcHostProcess>(process),
            afterExitFrames: () => Task.CompletedTask);
        process.Transport.Push(Obj(("type", Str("ready"))));
        await WaitForAsync(() => process.Transport.Written.Count >= 1);

        process.Out.Fail(new IOException("stdout closed"));

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PtcFailureKind.WorkerExit, result.Error?.Kind);
        Assert.Equal("stdout closed", result.Error?.Message);
    }

    [Fact]
    public async Task T2766HostExecutionRetainsStderrAndExitCodeBeforeCompletion()
    {
        var process = new FakeProcess { ExitCode = 9 };
        var run = PtcHostExecution.RunAsync(Options(), (_, _) => Task.FromResult<IPtcHostProcess>(process),
            afterExitFrames: () => Task.CompletedTask);
        process.Transport.Push(Obj(("type", Str("ready"))));
        await WaitForAsync(() => process.Transport.Written.Count >= 1);

        process.EmitStderr(Encoding.UTF8.GetBytes("native fatal detail"));
        process.CompleteDone();

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PtcFailureKind.WorkerExit, result.Error?.Kind);
        Assert.Equal("Node process exited before completing (9): native fatal detail", result.Error?.Message);
    }

    [Fact]
    public async Task T2767HostExecutionKeepsFittingNativeOutputPrefixOnOverflow()
    {
        var process = new FakeProcess();
        var run = PtcHostExecution.RunAsync(Options(maxOutputBytes: 256),
            (_, _) => Task.FromResult<IPtcHostProcess>(process),
            afterExitFrames: () => Task.CompletedTask);
        process.Transport.Push(Obj(("type", Str("ready"))));
        await WaitForAsync(() => process.Transport.Written.Count >= 1);

        process.EmitStdout(Encoding.UTF8.GetBytes(new string('x', 1024)));
        process.Out.FinishEnd();
        process.Err.FinishEnd();
        process.CompleteDone();

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PtcFailureKind.OutputLimit, result.Error?.Kind);
        var joined = string.Join(string.Empty, result.Logs);
        Assert.NotEmpty(joined);
        Assert.All(joined, ch => Assert.Equal('x', ch));
        Assert.True(Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(result.Logs)) <= 256);
    }

    [Fact]
    public async Task T2930HostExecutionRetainsNativeOutputArrivingDuringTerminationDrain()
    {
        var process = new DrainingProcess();
        var run = PtcHostExecution.RunAsync(Options(), (_, _) => Task.FromResult<IPtcHostProcess>(process),
            afterExitFrames: () => Task.CompletedTask);
        process.Transport.Push(Obj(("type", Str("ready"))));
        await WaitForAsync(() => process.Transport.Written.Count >= 1);

        process.Transport.Push(Obj(("type", Str("done"))));
        await WaitForAsync(() => process.Terminated);

        process.EmitStdout(Encoding.UTF8.GetBytes("late-raw"));
        process.Out.FinishEnd();
        process.Err.FinishEnd();
        process.CompleteDone();

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Null(result.Error);
        Assert.Contains("late-raw", string.Concat(result.Logs));
    }

    [Fact]
    public async Task T2931HostExecutionTurnsOverflowDuringTerminationDrainIntoOutputLimit()
    {
        var process = new DrainingProcess();
        var run = PtcHostExecution.RunAsync(Options(maxOutputBytes: 64),
            (_, _) => Task.FromResult<IPtcHostProcess>(process),
            afterExitFrames: () => Task.CompletedTask);
        process.Transport.Push(Obj(("type", Str("ready"))));
        await WaitForAsync(() => process.Transport.Written.Count >= 1);

        process.Transport.Push(Obj(("type", Str("done"))));
        await WaitForAsync(() => process.Terminated);

        process.EmitStdout(Encoding.UTF8.GetBytes("HEAD-" + new string('x', 200)));
        process.Out.FinishEnd();
        process.Err.FinishEnd();
        process.CompleteDone();

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PtcFailureKind.OutputLimit, result.Error?.Kind);
        Assert.Contains("HEAD-", string.Concat(result.Logs));
        var bytes = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(result.Logs)) +
                    Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(result.Error!.Message));
        Assert.True(bytes <= 64, $"expected bounded diagnostics <= 64 bytes, got {bytes}");
    }

    [Fact]
    public async Task T2938HostFailureBoundsConsolePrefixWithFailureMessage()
    {
        var deadline = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var process = new FakeProcess();
        var run = PtcHostExecution.RunAsync(Options(maxOutputBytes: 48, timeoutMs: 120_000),
            (_, _) => Task.FromResult<IPtcHostProcess>(process),
            delay: _ => deadline.Task,
            afterExitFrames: () => Task.CompletedTask);
        process.Transport.Push(Obj(("type", Str("ready"))));
        await WaitForAsync(() => process.Transport.Written.Count >= 1);
        process.Transport.Push(Obj(("type", Str("log")), ("text", Str(new string('x', 20)))));

        deadline.TrySetResult();
        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PtcFailureKind.OutputLimit, result.Error?.Kind);
        Assert.Contains("x", string.Concat(result.Logs));
        var bytes = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(result.Logs)) +
                    Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(result.Error!.Message));
        Assert.True(bytes <= 48, $"expected bounded diagnostics <= 48 bytes, got {bytes}");
    }

    private static PtcHostExecutionOptions Options(int maxOutputBytes = 1024, double? timeoutMs = null) =>
        new(
            PtcLaunch.ValidateConfig(new PtcNodeConfig
            {
                MaxOutputBytes = maxOutputBytes,
                MaxMessageBytes = 1024 * 1024,
                GraceMs = 50,
            }),
            new PtcJsonObject(new Dictionary<string, PtcJsonValue>(StringComparer.Ordinal)
            {
                ["code"] = new PtcJsonString("return 42"),
                ["namespaces"] = new PtcJsonArray([]),
                ["maxOutputBytes"] = new PtcJsonNumber(1024),
            }),
            PtcHostControlOptions.EmptyBindings,
            new SandboxExecutionPolicy(SandboxMode.DangerFullAccess, "/workspace"),
            "/workspace",
            timeoutMs,
            null);

    private static async Task WaitForAsync(Func<bool> predicate)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!predicate())
        {
            Assert.True(DateTime.UtcNow < deadline, "timed out waiting for control frame");
            await Task.Delay(5);
        }
    }

    private static PtcJsonObject Obj(params (string Key, PtcJsonValue Value)[] entries) =>
        new(entries.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal));

    private static PtcJsonNumber Num(double value) => new(value);

    private static PtcJsonString Str(string value) => new(value);

    private sealed class FakeRawOutputStream : IManagedRawOutputStream
    {
        public bool ReadableEnded { get; private set; }

        public bool Destroyed { get; private set; }

        public void Resume() { }

        public void Dispose() => Destroy();

        public void Destroy()
        {
            if (Destroyed) return;
            Destroyed = true;
            Close?.Invoke();
        }

        public void FinishEnd()
        {
            if (ReadableEnded) return;
            ReadableEnded = true;
            End?.Invoke();
        }

        public void Fail(Exception error)
        {
            Destroyed = true;
            Error?.Invoke(error);
        }

        public event Action? End;

        public event Action? Close;

        public event Action<Exception>? Error;
    }

    /// <summary>终止时只置标记，等待测试在 done 定稿之后、排空窗口内再送原始输出与结束信号。</summary>
    private sealed class DrainingProcess : IPtcHostProcess
    {
        private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public FakeTransport Transport { get; } = new();

        public IJsonChannelTransport Control => Transport;

        public int? ExitCode => null;

        public FakeRawOutputStream Out { get; } = new();

        public FakeRawOutputStream Err { get; } = new();

        public IManagedRawOutputStream? Stdout => Out;

        public IManagedRawOutputStream? Stderr => Err;

        public bool Terminated { get; private set; }

        public Task Done => _done.Task;

        public event Action<byte[]>? StdoutData;

        public event Action<byte[]>? StderrData;

        public void Terminate() => Terminated = true;

        public Task WaitForExitAsync() => Task.CompletedTask;

        public void CompleteDone() => _done.TrySetResult();

        public void EmitStdout(byte[] chunk) => StdoutData?.Invoke(chunk);

        public void EmitStderr(byte[] chunk) => StderrData?.Invoke(chunk);
    }

    private sealed class FakeTransport : IJsonChannelTransport
    {
        public IJsonChannelSink? Sink { get; private set; }

        public List<byte[]> Written { get; } = [];

        public void Attach(IJsonChannelSink sink) => Sink = sink;

        public void Detach() => Sink = null;

        public Task WriteAsync(ReadOnlyMemory<byte> frame)
        {
            Written.Add(frame.ToArray());
            return Task.CompletedTask;
        }

        public void Destroy() { }

        public void Push(PtcJsonValue value)
        {
            var body = PtcJsonValueBytes.Serialize(value);
            var frame = new byte[4 + body.Length];
            BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(0, 4), (uint)body.Length);
            body.CopyTo(frame, 4);
            Sink!.OnData(frame);
        }
    }

    private sealed class FakeProcess : IPtcHostProcess
    {
        private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public FakeTransport Transport { get; } = new();

        public IJsonChannelTransport Control => Transport;

        public int? ExitCode { get; init; }

        public FakeRawOutputStream Out { get; } = new();

        public FakeRawOutputStream Err { get; } = new();

        public IManagedRawOutputStream? Stdout => Out;

        public IManagedRawOutputStream? Stderr => Err;

        public bool Terminated { get; private set; }

        public Task Done => _done.Task;

        public event Action<byte[]>? StdoutData;

        public event Action<byte[]>? StderrData;

        public void Terminate()
        {
            Terminated = true;
            Out.FinishEnd();
            Err.FinishEnd();
            _done.TrySetResult();
        }

        public Task WaitForExitAsync() => Task.CompletedTask;

        public void CompleteDone() => _done.TrySetResult();

        public void EmitStdout(byte[] chunk) => StdoutData?.Invoke(chunk);

        public void EmitStderr(byte[] chunk) => StderrData?.Invoke(chunk);
    }
}
