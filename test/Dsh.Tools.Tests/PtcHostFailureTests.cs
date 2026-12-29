namespace Dsh.Tools.Tests;

using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Nodes;

using Dsh.Infra;
using Dsh.Ptc.Runtime;
using Dsh.Sandbox;
using Dsh.Session;

/// <summary>
/// 宿主侧沙箱结论透传与控制通道/协议失败判据面
/// （上游 <c>ptc-runtime-node/tests/host-failures.spec.ts</c> 的控制传输与结算判据）。
/// </summary>
public sealed class PtcHostFailureTests
{
    [Fact]
    public async Task T2779KeepsPartialEnforcementSeparateFromSuccessfulProgram()
    {
        var process = new FakeProcess();
        var options = Options(enforcement: SandboxEnforcement.Partial);

        var run = PtcHostExecution.RunAsync(options, (_, _) => Task.FromResult<IPtcHostProcess>(process),
            afterExitFrames: () => Task.CompletedTask);
        process.Transport.Push(Obj(("type", Str("ready"))));
        await WaitForAsync(() => process.Transport.Written.Count >= 1);
        process.Transport.Push(Obj(("type", Str("done")), ("value", Wire(Num(42)))));

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Null(result.Error);
        Assert.Equal(42, result.Value!.GetValue<int>());
        Assert.Equal(new PtcRunSandbox(SandboxMode.ReadOnly, false, SandboxEnforcement.Partial), result.Sandbox);
    }

    [Theory]
    [InlineData("EACCES: blocked", true)]
    [InlineData("EPERM: unrelated dialect", false)]
    public async Task T2780UsesOnlySelectedDenialDialectForProgramError(string message, bool denied)
    {
        var process = new FakeProcess();
        var options = Options(denialSignatures: ["EACCES"], enforcement: SandboxEnforcement.Partial);

        var run = PtcHostExecution.RunAsync(options, (_, _) => Task.FromResult<IPtcHostProcess>(process),
            afterExitFrames: () => Task.CompletedTask);
        process.Transport.Push(Obj(("type", Str("ready"))));
        await WaitForAsync(() => process.Transport.Written.Count >= 1);
        process.Transport.Push(Obj(("type", Str("done")), ("error",
            Obj(("kind", Str("exception")), ("message", Str(message))))));

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PtcFailureKind.Exception, result.Error?.Kind);
        Assert.Equal(message, result.Error?.Message);
        Assert.Equal(new PtcRunSandbox(SandboxMode.ReadOnly, denied, SandboxEnforcement.Partial), result.Sandbox);
    }

    [Theory]
    [InlineData("runner-fatal")]
    [InlineData("spawn-error")]
    public async Task T2989KeepsSandboxUnavailableSeparateFromProgramDenial(string kind)
    {
        // 上游 index.ts:276-280 与 persistent.ts:76：沙箱不可用是底座结论，不能由 denialSignatures 反推 Denied。
        var process = new FakeProcess { ExitCode = 127 };
        var options = Options(
            denialSignatures: ["EACCES"],
            enforcement: SandboxEnforcement.Partial,
            runnerFailureRules: [new RunnerFailureRule([127], ["sandbox runner rejected"])],
            confinementRunner: "/sandbox-runner");

        var run = PtcHostExecution.RunAsync(options, (_, _) => kind == "spawn-error"
            ? Task.FromException<IPtcHostProcess>(
                new SandboxUnavailableError(SandboxMode.ReadOnly, "EACCES: runner unavailable"))
            : Task.FromResult<IPtcHostProcess>(process),
            afterExitFrames: () => Task.CompletedTask);
        if (kind == "runner-fatal")
        {
            process.EmitStderr("EACCES: sandbox runner rejected the file policy");
            process.CompleteDone();
        }

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PtcFailureKind.SandboxUnavailable, result.Error?.Kind);
        Assert.Contains("EACCES", result.Error?.Message);
        Assert.Equal(new PtcRunSandbox(SandboxMode.ReadOnly, false, SandboxEnforcement.Partial), result.Sandbox);
    }

    [Fact]
    public async Task T2991RetainsProgramDenialAttributionAcrossOuterOutputOverflow()
    {
        // 上游 index.ts:294-297：sandbox.denied 在 done.error 到达时即按 denial 签名写定，
        // outputOverflow 只把最终结果折成 output-limit，不回退已算出的拒绝归因。
        var process = new FakeProcess();
        var options = Options(
            maxOutputBytes: 128,
            denialSignatures: ["EACCES"],
            enforcement: SandboxEnforcement.Partial);

        var run = PtcHostExecution.RunAsync(options, (_, _) => Task.FromResult<IPtcHostProcess>(process),
            afterExitFrames: () => Task.CompletedTask);
        process.Transport.Push(Obj(("type", Str("ready"))));
        await WaitForAsync(() => process.Transport.Written.Count >= 1);
        process.Transport.Push(Obj(("type", Str("done")), ("error",
            Obj(("kind", Str("exception")), ("message", Str("EACCES: policy denied; " + new string('x', 200)))))));

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PtcFailureKind.OutputLimit, result.Error?.Kind);
        Assert.Equal(new PtcRunSandbox(SandboxMode.ReadOnly, true, SandboxEnforcement.Partial), result.Sandbox);
    }

    [Fact]
    public async Task T2992DoesNotInferDenialFromOverflowDiagnosticAlone()
    {
        // 溢出诊断自身不含拒绝签名时不得误标 Denied；正对照防止把外层账本结论当程序拒绝。
        var process = new FakeProcess();
        var options = Options(
            maxOutputBytes: 128,
            denialSignatures: ["EACCES"],
            enforcement: SandboxEnforcement.Partial);

        var run = PtcHostExecution.RunAsync(options, (_, _) => Task.FromResult<IPtcHostProcess>(process),
            afterExitFrames: () => Task.CompletedTask);
        process.Transport.Push(Obj(("type", Str("ready"))));
        await WaitForAsync(() => process.Transport.Written.Count >= 1);
        process.Transport.Push(Obj(("type", Str("done")), ("error",
            Obj(("kind", Str("exception")), ("message", Str("plain failure; " + new string('x', 200)))))));

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PtcFailureKind.OutputLimit, result.Error?.Kind);
        Assert.Equal(new PtcRunSandbox(SandboxMode.ReadOnly, false, SandboxEnforcement.Partial), result.Sandbox);
    }

    [Fact]
    public async Task T2990StillMarksDeniedOnWorkerExitWithDenialSignature()
    {
        // 守卫只排除 SandboxUnavailable，不削弱普通程序/进程失败的拒绝归因。
        var process = new FakeProcess { ExitCode = 1 };
        var options = Options(denialSignatures: ["EACCES"], enforcement: SandboxEnforcement.Partial);

        var run = PtcHostExecution.RunAsync(options, (_, _) => Task.FromResult<IPtcHostProcess>(process),
            afterExitFrames: () => Task.CompletedTask);
        process.EmitStderr("EACCES: policy denied");
        process.CompleteDone();

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PtcFailureKind.WorkerExit, result.Error?.Kind);
        Assert.Contains("EACCES", result.Error?.Message);
        Assert.Equal(new PtcRunSandbox(SandboxMode.ReadOnly, true, SandboxEnforcement.Partial), result.Sandbox);
    }

    [Fact]
    public async Task T2781ReportsEarlyControlEofUsingDirectProcessExitCode()
    {
        var process = new FakeProcess { ExitCode = 7 };
        var run = PtcHostExecution.RunAsync(Options(),
            (_, _) =>
            {
                QueueEarly(() =>
                {
                    process.Transport.EndControl();
                    process.CompleteDone();
                });
                return Task.FromResult<IPtcHostProcess>(process);
            },
            afterExitFrames: () => Task.CompletedTask);

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PtcFailureKind.WorkerExit, result.Error?.Kind);
        Assert.Equal("Node process exited before completing (7)", result.Error?.Message);
    }

    [Fact]
    public async Task T2782ReportsStartupTransportLossWhenDirectOutcomeRejects()
    {
        var process = new FakeProcess();
        var run = PtcHostExecution.RunAsync(Options(),
            (_, _) =>
            {
                QueueEarly(() =>
                {
                    process.Transport.FailControl(new IOException("control transport closed"));
                    process.CompleteDone(new IOException("runner connection broken"));
                });
                return Task.FromResult<IPtcHostProcess>(process);
            },
            afterExitFrames: () => Task.CompletedTask);

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PtcFailureKind.WorkerExit, result.Error?.Kind);
        Assert.Equal("runner connection broken", result.Error?.Message);
    }

    [Fact]
    public async Task T2783ReportsControlLossAfterReadinessAsSubstrateFailure()
    {
        var process = new FakeProcess();
        var run = PtcHostExecution.RunAsync(Options(), (_, _) => Task.FromResult<IPtcHostProcess>(process),
            afterExitFrames: () => Task.CompletedTask);
        process.Transport.Push(Obj(("type", Str("ready"))));
        await WaitForAsync(() => process.Transport.Written.Count >= 1);

        process.Transport.FailControl(new IOException("control transport closed"));

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PtcFailureKind.WorkerExit, result.Error?.Kind);
        Assert.Equal("control transport closed", result.Error?.Message);
    }

    [Fact]
    public async Task T2784ClassifiesInvalidUtf8OnLiveControlStreamAsProtocolFailure()
    {
        var process = new FakeProcess();
        var run = PtcHostExecution.RunAsync(Options(), (_, _) => Task.FromResult<IPtcHostProcess>(process),
            afterExitFrames: () => Task.CompletedTask);
        process.Transport.Push(Obj(("type", Str("ready"))));
        await WaitForAsync(() => process.Transport.Written.Count >= 1);

        process.Transport.PushRaw([0, 0, 0, 1, 0xff]);

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PtcFailureKind.Protocol, result.Error?.Kind);
    }

    [Fact]
    public async Task T2785RejectsTrafficBeforeReadinessWithoutInvokingBindings()
    {
        var process = new FakeProcess();
        var invoked = false;
        var bindings = Bindings(_ => { invoked = true; return Task.FromResult<PtcJsonValue?>(Num(1)); });
        var run = PtcHostExecution.RunAsync(Options(bindings: bindings),
            (_, _) => Task.FromResult<IPtcHostProcess>(process),
            afterExitFrames: () => Task.CompletedTask);

        process.Transport.Push(Call(1));

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PtcFailureKind.Protocol, result.Error?.Kind);
        Assert.Contains("before bootstrap readiness", result.Error?.Message);
        Assert.False(invoked);
    }

    [Fact]
    public async Task T2786RefusesRepeatedCallIdInsteadOfDispatchingTwice()
    {
        var process = new FakeProcess();
        var calls = 0;
        var bindings = Bindings(_ => { calls++; return Task.FromResult<PtcJsonValue?>(Num(1)); });
        var run = PtcHostExecution.RunAsync(Options(bindings: bindings),
            (_, _) => Task.FromResult<IPtcHostProcess>(process),
            afterExitFrames: () => Task.CompletedTask);
        process.Transport.Push(Obj(("type", Str("ready"))));
        await WaitForAsync(() => process.Transport.Written.Count >= 1);

        process.Transport.Push(Call(1));
        process.Transport.Push(Call(1));

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PtcFailureKind.Protocol, result.Error?.Kind);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task T2787FailsWhenFrameBudgetCannotCarryBootstrapData()
    {
        var process = new FakeProcess();
        var run = PtcHostExecution.RunAsync(Options(maxMessageBytes: 32),
            (_, _) => Task.FromResult<IPtcHostProcess>(process),
            afterExitFrames: () => Task.CompletedTask);

        process.Transport.Push(Obj(("type", Str("ready"))));

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PtcFailureKind.Protocol, result.Error?.Kind);
        Assert.Contains("control output exceeds 32 queued bytes", result.Error?.Message);
    }

    [Fact]
    public async Task T2788TurnsOversizedBindingReplyIntoProtocolFailure()
    {
        var process = new FakeProcess();
        var bindings = Bindings(_ => Task.FromResult<PtcJsonValue?>(Str(new string('x', 512))));
        var run = PtcHostExecution.RunAsync(Options(maxMessageBytes: 256, bindings: bindings),
            (_, _) => Task.FromResult<IPtcHostProcess>(process),
            afterExitFrames: () => Task.CompletedTask);
        process.Transport.Push(Obj(("type", Str("ready"))));
        await WaitForAsync(() => process.Transport.Written.Count >= 1);

        process.Transport.Push(Call(1));

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PtcFailureKind.Protocol, result.Error?.Kind);
        Assert.Equal("control output exceeds 256 queued bytes", result.Error?.Message);
    }

    [Fact]
    public async Task T2789RetainsAdmittedLogsWhenProgramReportsItsOwnOutputLimit()
    {
        var process = new FakeProcess();
        var run = PtcHostExecution.RunAsync(Options(), (_, _) => Task.FromResult<IPtcHostProcess>(process),
            afterExitFrames: () => Task.CompletedTask);
        process.Transport.Push(Obj(("type", Str("ready"))));
        await WaitForAsync(() => process.Transport.Written.Count >= 1);

        process.Transport.Push(Obj(("type", Str("log")), ("text", Str("retained"))));
        process.Transport.Push(Obj(("type", Str("done")), ("error",
            Obj(("kind", Str("output-limit")), ("message", Str("child ledger exhausted"))))));

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PtcFailureKind.OutputLimit, result.Error?.Kind);
        Assert.Equal(["retained"], result.Logs);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task T2942RefusesHostileProgramControlTraffic(int hostileFrame)
    {
        // 对应上游 runtime.spec.ts:237 两段 hostile fd 7 流量：
        // 0 = 4 字节长度前缀 0xFFFFFFFF；1 = 越序声明的 undeclared 绑定调用。
        // 本仓真 Node 传输为 DSH_PTC_CONTROL_NAMED_PIPE（不暴露 fd 7），故在宿主控制入口逐字钉住这两帧。
        var process = new FakeProcess();
        var run = PtcHostExecution.RunAsync(Options(), (_, _) => Task.FromResult<IPtcHostProcess>(process),
            afterExitFrames: () => Task.CompletedTask);
        if (hostileFrame == 0)
        {
            process.Transport.PushRaw([0xff, 0xff, 0xff, 0xff]);
        }
        else
        {
            process.Transport.Push(Obj(("type", Str("ready"))));
            await WaitForAsync(() => process.Transport.Written.Count >= 1);
            var body = PtcJsonValueBytes.Serialize(Obj(
                ("type", Str("call")), ("id", Num(1)), ("global", Str("tools")),
                ("name", Str("undeclared")), ("args", new PtcJsonArray([]))));
            var frame = new byte[4 + body.Length];
            BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(0, 4), (uint)body.Length);
            body.CopyTo(frame, 4);
            process.Transport.PushRaw(frame);
        }

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PtcFailureKind.Protocol, result.Error?.Kind);
    }

    private static void QueueEarly(Action action) => _ = Task.Run(action);

    private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, Func<PtcJsonValue, Task<PtcJsonValue?>>>> Bindings(
        Func<PtcJsonValue, Task<PtcJsonValue?>> fn) =>
        new Dictionary<string, IReadOnlyDictionary<string, Func<PtcJsonValue, Task<PtcJsonValue?>>>>(StringComparer.Ordinal)
        {
            ["tools"] = new Dictionary<string, Func<PtcJsonValue, Task<PtcJsonValue?>>>(StringComparer.Ordinal)
            {
                ["test"] = fn,
            },
        };

    private static PtcHostExecutionOptions Options(
        int maxMessageBytes = 1024 * 1024,
        IReadOnlyList<string>? denialSignatures = null,
        SandboxEnforcement? enforcement = null,
        IReadOnlyList<RunnerFailureRule>? runnerFailureRules = null,
        string? confinementRunner = null,
        int maxOutputBytes = 1024,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, Func<PtcJsonValue, Task<PtcJsonValue?>>>>? bindings = null) =>
        new(
            PtcLaunch.ValidateConfig(new PtcNodeConfig
            {
                MaxOutputBytes = maxOutputBytes,
                MaxMessageBytes = maxMessageBytes,
                GraceMs = 50,
            }),
            new PtcJsonObject(new Dictionary<string, PtcJsonValue>(StringComparer.Ordinal)
            {
                ["code"] = new PtcJsonString("return 1"),
                ["namespaces"] = new PtcJsonArray([]),
                ["maxOutputBytes"] = new PtcJsonNumber(maxOutputBytes),
            }),
            bindings ?? PtcHostControlOptions.EmptyBindings,
            new SandboxExecutionPolicy(SandboxMode.ReadOnly, "/workspace"),
            "/workspace",
            null,
            null,
            denialSignatures,
            runnerFailureRules,
            confinementRunner,
            enforcement);

    private static PtcJsonObject Obj(params (string Key, PtcJsonValue Value)[] entries) =>
        new(entries.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal));

    private static PtcJsonObject Call(long id) =>
        Obj(("type", Str("call")), ("id", Num(id)), ("global", Str("tools")),
            ("name", Str("test")), ("args", Wire(Str(""))));

    private static PtcJsonArray Wire(PtcJsonValue value) => new(PtcJsonWireCodec.Encode(value).ToArray());

    private static PtcJsonNumber Num(double value) => new(value);

    private static PtcJsonString Str(string value) => new(value);

    private static async Task WaitForAsync(Func<bool> predicate)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!predicate())
        {
            Assert.True(DateTime.UtcNow < deadline, "timed out waiting for control frame");
            await Task.Delay(5);
        }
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

        public void PushRaw(byte[] frame) => Sink!.OnData(frame);

        public void FailControl(Exception error) => Sink!.OnError(error);

        public void EndControl() => Sink!.OnEnd();
    }

    private sealed class FakeRawOutputStream : IManagedRawOutputStream
    {
        public bool ReadableEnded { get; private set; }

        public bool Destroyed { get; private set; }

        public void Resume() { }

        public void Dispose() => FinishEnd();

        public void Destroy() => FinishEnd();

        public void FinishEnd()
        {
            if (ReadableEnded) return;
            ReadableEnded = true;
            End?.Invoke();
        }

        public event Action? End;

        public event Action? Close
        {
            add { }
            remove { }
        }

        public event Action<Exception>? Error
        {
            add { }
            remove { }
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

        public Task Done => _done.Task;

        private Action<byte[]>? _stderrData;
        private string? _pendingStderr;

        public event Action<byte[]>? StdoutData
        {
            add { }
            remove { }
        }

        public event Action<byte[]>? StderrData
        {
            add
            {
                _stderrData += value;
                if (_pendingStderr is not null && value is not null)
                {
                    value(Encoding.UTF8.GetBytes(_pendingStderr));
                }
            }
            remove => _stderrData -= value;
        }

        public void EmitStderr(string text)
        {
            if (_stderrData is null) _pendingStderr = (_pendingStderr ?? string.Empty) + text;
            else _stderrData(Encoding.UTF8.GetBytes(text));
        }

        public void Terminate()
        {
            Out.FinishEnd();
            Err.FinishEnd();
            _done.TrySetResult();
        }

        public Task WaitForExitAsync() => Task.CompletedTask;

        public void CompleteDone(Exception? error = null)
        {
            if (error is null) _done.TrySetResult();
            else _done.TrySetException(error);
        }
    }
}
