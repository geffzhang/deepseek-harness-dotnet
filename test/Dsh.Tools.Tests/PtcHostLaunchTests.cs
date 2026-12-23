namespace Dsh.Tools.Tests;

using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Nodes;

using Dsh.Infra;
using Dsh.Ptc.Runtime;
using Dsh.Sandbox;
using Dsh.Session;

/// <summary>
/// 宿主侧 PTC 启动装配：可执行解析、argv、环境清洗、沙箱 confine 与 runner 失败归因
/// （上游 <c>ptc-runtime-node/src/index.ts:211-235</c> 与
/// <c>tests/host-failures.spec.ts</c> 的启动期判据面）。
/// </summary>
public sealed class PtcHostLaunchTests
{
    private static readonly SandboxExecutionPolicy FullAccess =
        new(SandboxMode.DangerFullAccess, "/workspace");

    private static readonly SandboxExecutionPolicy ReadOnly =
        new(SandboxMode.ReadOnly, "/workspace");

    [Fact]
    public async Task T2768ResolvesNodeScriptArgvWithHeapFlagAndExplicitBootstrap()
    {
        var mapper = new FakeMapper();
        var options = Options(
            new PtcLaunchConfig.NodeScript("/remote/node", "/remote/process.js"),
            mapper,
            resolveExecutable: (name, _) => Task.FromResult("/resolved/" + name.Split('/')[^1]));

        var spec = await PtcHostLaunch.ResolveAsync(options, FullAccess);

        Assert.Equal("/resolved/node", spec.Executable);
        Assert.Equal(["--max-old-space-size=512", "/remote/process.js", "134217728"], spec.Arguments);
        Assert.Equal(["/resolved/node", "--max-old-space-size=512", "/remote/process.js", "134217728"], spec.Argv);
        Assert.Equal(options.Cwd, spec.Cwd);
        Assert.Empty(mapper.Calls);
    }

    [Fact]
    public async Task T2769MapsHostBootstrapWhenUnspecifiedAndFailsClosedWhenUnavailable()
    {
        var mapper = new FakeMapper { Mapped = "/mapped/process.js" };
        var options = Options(new PtcLaunchConfig.NodeScript("/remote/node"), mapper);

        var spec = await PtcHostLaunch.ResolveAsync(options, FullAccess);
        Assert.Equal(["--max-old-space-size=512", "/mapped/process.js", "134217728"], spec.Arguments);
        Assert.Equal(["ptc-runtime-node/process.js"], mapper.Calls);

        mapper.Mapped = null;
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => PtcHostLaunch.ResolveAsync(options, FullAccess));
        Assert.Contains("unavailable in the subprocess execution world", failure.Message);
    }

    [Fact]
    public async Task T2770ResolvesEmbeddedLaunchWithoutHeapFlagAndSetsPackagedEnvironment()
    {
        var options = Options(
            new PtcLaunchConfig.Embedded("/remote/helper"),
            new FakeMapper());

        var spec = await PtcHostLaunch.ResolveAsync(options, FullAccess);

        Assert.Equal("/remote/helper", spec.Executable);
        Assert.Equal(["134217728"], spec.Arguments);
        Assert.Equal(2, spec.Environment.Count);
        Assert.Equal("1", spec.Environment["DSH_PTC_RUNTIME_NODE"]);
        Assert.Equal("--max-old-space-size=512", spec.Environment["NODE_OPTIONS"]);
    }

    [Fact]
    public async Task T2771ScrubsStartupPathsAndElectronSelectorWhileKeepingAmbientKeys()
    {
        var ambient = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["PATH"] = "/host/bin",
            ["PATHEXT"] = ".EXE",
            ["SYSTEMROOT"] = "C:\\Windows",
            ["WINDIR"] = "C:\\Windows",
            ["TEMP"] = "fixture-temp-first",
            ["TMP"] = "fixture-tmp-second",
            ["ELECTRON_RUN_AS_NODE"] = "1",
            ["DSH_TEST_RUNTIME_SECRET"] = "must-not-inherit",
        };
        var options = Options(
            new PtcLaunchConfig.NodeScript("/remote/node"),
            new FakeMapper(),
            ambientEnvironment: ambient);

        var spec = await PtcHostLaunch.ResolveAsync(options, FullAccess);

        foreach (var key in new[] { "PATH", "PATHEXT", "SYSTEMROOT", "WINDIR", "TEMP", "TMP", "ELECTRON_RUN_AS_NODE" })
        {
            Assert.False(spec.Environment.ContainsKey(key));
        }
        Assert.True(spec.Environment.ContainsKey("DSH_TEST_RUNTIME_SECRET"));
        Assert.Null(spec.Environment["DSH_TEST_RUNTIME_SECRET"]);
    }

    [Fact]
    public async Task T2772ConfinesArgvAndCarriesEnforcementAndEvidence()
    {
        IReadOnlyList<string>? seenArgv = null;
        var rule = new RunnerFailureRule(null, ["sandbox-fatal:"]);
        var options = Options(
            new PtcLaunchConfig.NodeScript("/remote/node", "/remote/process.js"),
            new FakeMapper(),
            confine: (argv, _, _) =>
            {
                seenArgv = argv;
                return Task.FromResult(new PtcConfinedArgv(
                    ["/sandbox-runner", .. argv], SandboxEnforcement.Partial, [rule], ["EACCES"]));
            });

        var spec = await PtcHostLaunch.ResolveAsync(options, ReadOnly);

        Assert.Equal(["/remote/node", "--max-old-space-size=512", "/remote/process.js", "134217728"], seenArgv);
        Assert.Equal("/sandbox-runner", spec.ConfinementRunner);
        Assert.Equal(SandboxEnforcement.Partial, spec.Enforcement);
        Assert.Equal([rule], spec.RunnerFailureRules);
        Assert.Equal(["EACCES"], spec.DenialSignatures);
    }

    [Fact]
    public async Task T2773SkipsConfineInDangerFullAccess()
    {
        var called = false;
        var options = Options(
            new PtcLaunchConfig.NodeScript("/remote/node", "/remote/process.js"),
            new FakeMapper(),
            confine: (_, _, _) => { called = true; throw new InvalidOperationException("must not confine"); });

        var spec = await PtcHostLaunch.ResolveAsync(options, FullAccess);

        Assert.False(called);
        Assert.Null(spec.ConfinementRunner);
        Assert.Null(spec.Enforcement);
    }

    [Fact]
    public async Task T2774RejectsRequiredSandboxWithoutAllocatingAProcess()
    {
        var withoutConfine = Options(new PtcLaunchConfig.NodeScript("/remote/node", "/remote/process.js"), new FakeMapper());
        await Assert.ThrowsAsync<SandboxUnavailableError>(
            () => PtcHostLaunch.ResolveAsync(withoutConfine, ReadOnly));

        var failingConfine = Options(
            new PtcLaunchConfig.NodeScript("/remote/node", "/remote/process.js"),
            new FakeMapper(),
            confine: (_, _, _) => throw new SandboxUnavailableError(SandboxMode.ReadOnly));
        await Assert.ThrowsAsync<SandboxUnavailableError>(
            () => PtcHostLaunch.ResolveAsync(failingConfine, ReadOnly));
    }

    [Fact]
    public async Task T2775PropagatesExecutableLookupFailureAndCancellation()
    {
        var confineCalls = 0;
        var missing = Options(
            new PtcLaunchConfig.NodeScript("/remote/node", "/remote/process.js"),
            new FakeMapper(),
            resolveExecutable: (_, _) => throw new IOException("Node executable missing"),
            confine: (argv, _, _) => { confineCalls++; return Task.FromResult(Confined(argv)); });
        var lookupError = await Assert.ThrowsAsync<IOException>(
            () => PtcHostLaunch.ResolveAsync(missing, FullAccess));
        Assert.Equal("Node executable missing", lookupError.Message);
        Assert.Equal(0, confineCalls);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var canceled = Options(
            new PtcLaunchConfig.NodeScript("/remote/node", "/remote/process.js"),
            new FakeMapper(),
            confine: (argv, _, _) => { confineCalls++; return Task.FromResult(Confined(argv)); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => PtcHostLaunch.ResolveAsync(canceled, FullAccess, cts.Token));
        Assert.Equal(0, confineCalls);

        var duringConfine = Options(
            new PtcLaunchConfig.NodeScript("/remote/node", "/remote/process.js"),
            new FakeMapper(),
            confine: (argv, _, token) =>
            {
                cts.Cancel();
                token.ThrowIfCancellationRequested();
                return Task.FromResult(Confined(argv));
            });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => PtcHostLaunch.ResolveAsync(duringConfine, FullAccess, cts.Token));
    }

    [Fact]
    public async Task T2776ComposesWithHostExecutionToRunBootToDone()
    {
        var launchOptions = Options(
            new PtcLaunchConfig.NodeScript("/remote/node", "/remote/process.js"),
            new FakeMapper());
        var spec = await PtcHostLaunch.ResolveAsync(launchOptions, FullAccess);
        var process = new FakeProcess();
        PtcHostLaunchSpec? spawned = null;

        var run = PtcHostExecution.RunAsync(HostOptions(),
            (_, _) =>
            {
                spawned = spec;
                return Task.FromResult<IPtcHostProcess>(process);
            },
            afterExitFrames: () => Task.CompletedTask);
        process.Transport.Push(Obj(("type", Str("ready"))));
        await WaitForAsync(() => process.Transport.Written.Count >= 1);
        process.Transport.Push(Obj(("type", Str("done")), ("value", Wire(Num(42)))));

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Same(spec, spawned);
        Assert.Null(result.Error);
        Assert.Equal(42, result.Value!.GetValue<int>());
    }

    [Fact]
    public async Task T2777AttributesFatalRunnerStderrToSandboxUnavailable()
    {
        var rule = new RunnerFailureRule(null, ["sandbox-fatal:"]);
        var process = new FakeProcess { ExitCode = 1 };
        var run = PtcHostExecution.RunAsync(
            HostOptions(runnerFailureRules: [rule], confinementRunner: "/sandbox-runner"),
            (_, _) => Task.FromResult<IPtcHostProcess>(process),
            afterExitFrames: () => Task.CompletedTask);
        process.Transport.Push(Obj(("type", Str("ready"))));
        await WaitForAsync(() => process.Transport.Written.Count >= 1);

        process.EmitStderr(Encoding.UTF8.GetBytes("sandbox-fatal: runner could not initialize"));
        process.CompleteDone();

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PtcFailureKind.SandboxUnavailable, result.Error?.Kind);
        Assert.Equal("sandbox-fatal: runner could not initialize", result.Error?.Message);
    }

    [Fact]
    public async Task T2778AttributesConfinedRunnerSpawnFailureOnlyWithRunnerEvidence()
    {
        var workdir = Path.GetTempPath();
        var withEvidence = new PtcRunnerSpawnException("spawn rejected",
            new RunnerSpawnError("ENOENT", "/sandbox-runner", "spawn /sandbox-runner"));
        var first = PtcHostExecution.RunAsync(
            HostOptions(confinementRunner: "/sandbox-runner", cwd: workdir),
            (_, _) => Task.FromException<IPtcHostProcess>(withEvidence),
            afterExitFrames: () => Task.CompletedTask);
        var firstResult = await first.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PtcFailureKind.SandboxUnavailable, firstResult.Error?.Kind);
        Assert.Equal("spawn rejected", firstResult.Error?.Message);

        var unrelated = new PtcRunnerSpawnException("spawn rejected",
            new RunnerSpawnError("EPERM", "/other", "spawn /other"));
        var second = PtcHostExecution.RunAsync(
            HostOptions(confinementRunner: "/sandbox-runner", cwd: workdir),
            (_, _) => Task.FromException<IPtcHostProcess>(unrelated),
            afterExitFrames: () => Task.CompletedTask);
        var secondResult = await second.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PtcFailureKind.WorkerExit, secondResult.Error?.Kind);
        Assert.Equal("spawn rejected", secondResult.Error?.Message);
    }

    private static PtcConfinedArgv Confined(IReadOnlyList<string> argv) =>
        new(argv, SandboxEnforcement.Full, [], []);

    private static PtcHostLaunchOptions Options(
        PtcLaunchConfig launch,
        IProcessPathMapper fs,
        Func<string, CancellationToken, Task<string>>? resolveExecutable = null,
        Func<IReadOnlyList<string>, SandboxExecutionPolicy, CancellationToken, Task<PtcConfinedArgv>>? confine = null,
        IReadOnlyDictionary<string, string?>? ambientEnvironment = null) =>
        new(
            launch,
            false,
            "/host/node",
            fs,
            new PtcNodeConfig(),
            Path.GetTempPath(),
            resolveExecutable ?? ((name, _) => Task.FromResult(name)),
            confine,
            ambientEnvironment);

    private static PtcHostExecutionOptions HostOptions(
        IReadOnlyList<RunnerFailureRule>? runnerFailureRules = null,
        string? confinementRunner = null,
        string? cwd = null) =>
        new(
            PtcLaunch.ValidateConfig(new PtcNodeConfig { GraceMs = 50 }),
            BootData(),
            PtcHostControlOptions.EmptyBindings,
            ReadOnly,
            cwd ?? Path.GetTempPath(),
            null,
            null,
            null,
            runnerFailureRules,
            confinementRunner);

    private static PtcJsonObject BootData() =>
        new(new Dictionary<string, PtcJsonValue>(StringComparer.Ordinal)
        {
            ["code"] = new PtcJsonString("return 42"),
            ["namespaces"] = new PtcJsonArray([]),
            ["maxOutputBytes"] = new PtcJsonNumber(1024),
        });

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

    private static PtcJsonArray Wire(PtcJsonValue value) => new(PtcJsonWireCodec.Encode(value).ToArray());

    private static PtcJsonNumber Num(double value) => new(value);

    private static PtcJsonString Str(string value) => new(value);

    private sealed class FakeMapper : IProcessPathMapper
    {
        public string? Mapped { get; set; } = "ptc-runtime-node/process.js";

        public List<string> Calls { get; } = [];

        public string? ProcessPathFromHostPath(string hostPath)
        {
            Calls.Add(hostPath);
            return Mapped;
        }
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

        public Task Done => _done.Task;

        public event Action<byte[]>? StdoutData
        {
            add { }
            remove { }
        }

        public event Action<byte[]>? StderrData;

        public void Terminate()
        {
            Out.FinishEnd();
            Err.FinishEnd();
            _done.TrySetResult();
        }

        public Task WaitForExitAsync() => Task.CompletedTask;

        public void CompleteDone() => _done.TrySetResult();

        public void EmitStderr(byte[] chunk) => StderrData?.Invoke(chunk);
    }
}
