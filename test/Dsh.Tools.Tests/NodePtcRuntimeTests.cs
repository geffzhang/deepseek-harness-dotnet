namespace Dsh.Tools.Tests;

using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Nodes;

using Dsh.Cordis;
using Dsh.Cosmokit;
using Dsh.Infra;
using Dsh.Ptc.Runtime;
using Dsh.Sandbox;
using Dsh.Session;

/// <summary>
/// Node PTC provider 的运行时前门与生命周期门（上游
/// <c>ptc-runtime-node/tests/runtime.spec.ts</c>／<c>execution-mode.spec.ts</c> 的 resolve/run/disposal 面）。
/// </summary>
public sealed class NodePtcRuntimeTests
{
    private static readonly string Workspace = Path.GetFullPath("workspace");

    [Fact]
    public void T2689AdvertisesProviderMetadataAndCappedTimeout()
    {
        var runtime = Build(new PtcNodeConfig { TimeoutMs = 2_000, MaxTimeoutMs = 1_000 });
        Assert.Equal("typescript", runtime.Language);
        Assert.Equal("process", runtime.Isolation);
        Assert.Equal(PtcRuntime.FunctionBodyProgramFormat, runtime.ProgramFormat);
        Assert.Equal(SandboxMode.DangerFullAccess, runtime.SandboxMode);
        Assert.StartsWith("The program is the body of an async TypeScript function", runtime.ExecutionInstructions);
        Assert.Equal(new PtcRuntimeTimeout(1_000, 1_000), runtime.Timeout);
        Assert.Equal(1_000, runtime.Resolve(Request()).TimeoutMs);
    }

    [Fact]
    public void T2690ResolvesOmittedCwdFromWorkspaceAndClampsExplicitTimeout()
    {
        var runtime = Build();
        var resolved = runtime.Resolve(Request());
        Assert.Equal(Workspace, resolved.Cwd);
        Assert.Equal(120_000, resolved.TimeoutMs);
        Assert.Equal(SandboxMode.DangerFullAccess, resolved.Request.SandboxPolicy?.Mode);
        Assert.Equal(Path.GetFullPath("custom"), runtime.Resolve(Request(cwd: Path.GetFullPath("custom"))).Cwd);
        Assert.Equal(600_000, runtime.Resolve(Request(timeoutMs: Optional<double?>.Of(900_000d))).TimeoutMs);
        Assert.Equal(250, runtime.Resolve(Request(timeoutMs: Optional<double?>.Of(250d))).TimeoutMs);
        Assert.Null(runtime.Resolve(Request(timeoutMs: Optional<double?>.Of(null))).TimeoutMs);
        foreach (var bad in new double?[] { 0, -1, double.NaN, double.PositiveInfinity })
        {
            Assert.Throws<InvalidOperationException>(() => runtime.Resolve(Request(timeoutMs: Optional<double?>.Of(bad))));
        }
    }

    [Fact]
    public async Task T2691RejectsResolveAndRunAfterDisposal()
    {
        var runtime = Build();
        await runtime.DisposeAsync();
        Assert.True(runtime.Disposed);
        Assert.Equal("process", runtime.Isolation);
        Assert.Contains("disposal", Assert.Throws<InvalidOperationException>(() => runtime.Resolve(Request())).Message!);
        var spec = new PtcRunSpec(
            Request(policy: Policy(SandboxMode.DangerFullAccess, Workspace)),
            Workspace,
            1_000);
        Assert.Contains("disposal", (await Assert.ThrowsAsync<InvalidOperationException>(() => runtime.RunAsync(spec))).Message);
    }

    [Fact]
    public async Task T2692DisposesActiveProgramsAndRejectsLaterExecution()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var executor = new FakeExecutor
        {
            Handler = async options =>
            {
                entered.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, options.Signal!.Token);
                }
                catch (OperationCanceledException)
                {
                    // 上游执行体在 abort 时结算结果，不把取消当异常抛出。
                }

                return new PtcRunResult([]);
            },
        };
        var runtime = Build(executor: executor);
        var run = runtime.RunAsync(runtime.Resolve(Request(timeoutMs: Optional<double?>.Of(null))));

        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await runtime.DisposeAsync();

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Null(result.Error);
        Assert.Contains("runtime disposed", executor.LastOptions!.Signal!.Reason?.ToString());
        Assert.Contains("disposal", Assert.Throws<InvalidOperationException>(() => runtime.Resolve(Request())).Message!);
    }

    [Fact]
    public async Task T2693PassesBootDataNamespacesAndBindingsToExecutor()
    {
        var processes = new FakeProcesses();
        var executor = new FakeExecutor { Handler = _ => Task.FromResult(new PtcRunResult(["ok"])) };
        var runtime = Build(processes: processes, executor: executor, strip: code => code + "\n// stripped");
        var policy = Policy(SandboxMode.WorkspaceWrite, Workspace, new SessionId("s-1"));
        var bindings = new[]
        {
            new PtcBindingNamespace("tools", new Dictionary<string, PtcBindingFunction>(StringComparer.Ordinal)
            {
                ["echo"] = args => Task.FromResult(args),
            }, new PtcBindingErrorClass("ToolCallError", "toolName")),
        };

        var result = await runtime.RunAsync(runtime.Resolve(Request("return 42", bindings, policy)));

        Assert.Equal(["ok"], result.Logs);
        var options = executor.LastOptions!;
        Assert.Equal("return 42\n// stripped", StrOf(options.BootData, "code"));
        Assert.Equal(67_108_864d, NumOf(options.BootData, "maxOutputBytes"));
        var namespaces = Assert.IsType<PtcJsonArray>(options.BootData.Entries["namespaces"]).Items;
        var ns = Assert.IsType<PtcJsonObject>(Assert.Single(namespaces));
        Assert.Equal("tools", StrOf(ns, "global"));
        Assert.Equal(["echo"], Assert.IsType<PtcJsonArray>(ns.Entries["names"]).Items
            .Select(item => Assert.IsType<PtcJsonString>(item).Value).ToArray());
        Assert.Equal("ToolCallError", StrOf(Assert.IsType<PtcJsonObject>(ns.Entries["errorClass"]), "name"));
        Assert.True(options.Bindings.ContainsKey("tools"));
        Assert.Single(processes.Registrations);
        Assert.Equal(policy, processes.Registrations[0].Policy);
        Assert.Equal(new SessionId("s-1"), processes.LastWaited);
        Assert.True(processes.Unregistered);
    }

    [Fact]
    public async Task T2694RequiresResolvedSandboxPolicyAndAbsoluteCwdInRun()
    {
        var executor = new FakeExecutor { Handler = _ => Task.FromResult(new PtcRunResult([])) };
        var runtime = Build(executor: executor);
        var request = Request();

        var noPolicy = await Assert.ThrowsAsync<InvalidOperationException>(
            () => runtime.RunAsync(new PtcRunSpec(request, Workspace, 1_000)));
        Assert.Contains("resolved sandbox policy", noPolicy.Message);

        var relativeCwd = await Assert.ThrowsAsync<InvalidOperationException>(
            () => runtime.RunAsync(new PtcRunSpec(request with { SandboxPolicy = Policy() }, "relative", 1_000)));
        Assert.Contains("resolved cwd and timeout", relativeCwd.Message);

        var badTimeout = await Assert.ThrowsAsync<InvalidOperationException>(
            () => runtime.RunAsync(new PtcRunSpec(request with { SandboxPolicy = Policy() }, Workspace, 900_000)));
        Assert.Contains("resolved cwd and timeout", badTimeout.Message);
        Assert.Null(executor.LastOptions);
    }

    [Fact]
    public async Task T2695BridgesBindingFunctionThroughLosslessJsonBoundary()
    {
        var executor = new FakeExecutor { Handler = _ => Task.FromResult(new PtcRunResult([])) };
        var bindings = new[]
        {
            new PtcBindingNamespace("tools", new Dictionary<string, PtcBindingFunction>(StringComparer.Ordinal)
            {
                ["echo"] = args => Task.FromResult(args),
                ["null"] = _ => Task.FromResult<JsonNode?>(null),
            }),
        };
        var runtime = Build(executor: executor);
        await runtime.RunAsync(runtime.Resolve(Request(bindings: bindings)));

        var members = executor.LastOptions!.Bindings["tools"];
        var input = Obj(("n", Num(42)));
        var echoed = await members["echo"](input);
        Assert.True(SameJson(input, echoed));
        Assert.IsType<PtcJsonNull>(await members["null"](input));
    }

    [Fact]
    public async Task T2696AbortsLiveRunWhenPolicyProcessesReleaseFires()
    {
        var processes = new FakeProcesses();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var executor = new FakeExecutor
        {
            Handler = async options =>
            {
                entered.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, options.Signal!.Token);
                }
                catch (OperationCanceledException)
                {
                    // 上游执行体在 abort 时结算结果，不把取消当异常抛出。
                }

                return new PtcRunResult([]);
            },
        };
        var runtime = Build(processes: processes, executor: executor);
        var run = runtime.RunAsync(runtime.Resolve(Request(policy: Policy(SandboxMode.DangerFullAccess, Workspace, new SessionId("s-1")))));

        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var release = processes.Registrations[0].Release;
        var releaseTask = release();
        await run.WaitAsync(TimeSpan.FromSeconds(5));
        await releaseTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Contains("sandbox mode changed", executor.LastOptions!.Signal!.Reason?.ToString());
        Assert.True(processes.Unregistered);
    }

    [Fact]
    public async Task T2697WaitsForInvalidatedPolicyProcessesBeforeAdmission()
    {
        var processes = new FakeProcesses { WaitGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) };
        var executor = new FakeExecutor { Handler = _ => Task.FromResult(new PtcRunResult([])) };
        var runtime = Build(processes: processes, executor: executor);
        var run = runtime.RunAsync(runtime.Resolve(Request(policy: Policy())));

        await Task.Delay(30);
        Assert.Null(executor.LastOptions);
        processes.WaitGate!.SetResult();

        await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotNull(executor.LastOptions);
    }

    [Fact]
    public void T2698RejectsPersistentInMemoryWithEmbeddedLaunch()
    {
        var ctx = new Context();
        Assert.Throws<InvalidOperationException>(() => new NodePtcRuntime(ctx, new NodePtcRuntimeOptions(
            new PtcNodeConfig { ExecutionMode = PtcExecutionMode.PersistentInMemory },
            new PtcLaunchConfig.Embedded("host"),
            SandboxMode.DangerFullAccess,
            Workspace,
            new FakeProcesses(),
            new FakeExecutor())));
    }

    [Fact]
    public async Task T2699ComposesWithHostExecutionToReturnSuccessfulResult()
    {
        var process = new EndToEndProcess();
        var executor = new PtcHostExecutionExecutor((_, _) => Task.FromResult<IPtcHostProcess>(process),
            afterExitFrames: () => Task.CompletedTask);
        var runtime = Build(executor: executor);

        var run = runtime.RunAsync(runtime.Resolve(Request("return 42")));
        process.Transport.Push(Obj(("type", Str("ready"))));
        await WaitForAsync(() => process.Transport.Written.Count >= 1);
        process.Transport.Push(Obj(("type", Str("done")), ("value", new PtcJsonArray(PtcJsonWireCodec.Encode(Num(42)).ToArray()))));

        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Null(result.Error);
        Assert.Equal(42, result.Value!.GetValue<int>());
        Assert.True(process.Terminated);
    }

    /// <summary>
    /// cwd 绝对性对齐上游 <c>node:path</c> 的 <c>isAbsolute</c>（§1187 的
    /// <see cref="PtcLaunch.IsAbsoluteRemotePath"/>）：接受 root-relative 与 UNC，
    /// 拒绝 Windows drive-relative <c>C:work</c> 与裸相对路径。
    /// </summary>
    [Theory]
    [InlineData(@"C:\work", true)]
    [InlineData(@"\\server\share\work", true)]
    [InlineData(@"\remote\work", true)]
    [InlineData("/unix/work", true)]
    [InlineData("work", false)]
    [InlineData("C:work", false)]
    public void T3018ResolveValidatesCwdWithNodeIsAbsoluteSemantics(string cwd, bool accepted)
    {
        if (!OperatingSystem.IsWindows() && (cwd.StartsWith("C:", StringComparison.Ordinal) || cwd.StartsWith('\\')))
        {
            return;
        }

        var runtime = Build();
        if (accepted)
        {
            Assert.Equal(cwd, runtime.Resolve(Request(cwd: cwd)).Cwd);
        }
        else
        {
            Assert.Contains("cwd must be absolute",
                Assert.Throws<InvalidOperationException>(() => runtime.Resolve(Request(cwd: cwd))).Message!);
        }
    }

    [Theory]
    [InlineData("C:work", true)]
    [InlineData(@"\remote\work", false)]
    public async Task T3020RunRejectsDriveRelativeCwdAndAcceptsRootRelative(string cwd, bool rejected)
    {
        if (!OperatingSystem.IsWindows() && cwd.StartsWith('\\'))
        {
            return;
        }

        var executor = new FakeExecutor();
        var runtime = Build(executor: executor);
        await using var _ = runtime;
        var spec = new PtcRunSpec(Request(policy: Policy(SandboxMode.DangerFullAccess, cwd), cwd: cwd), cwd, 1_000);
        if (rejected)
        {
            Assert.Contains("run requires resolved cwd and timeout",
                (await Assert.ThrowsAsync<InvalidOperationException>(() => runtime.RunAsync(spec))).Message);
            Assert.Null(executor.LastOptions);
        }
        else
        {
            var result = await runtime.RunAsync(spec);
            Assert.Null(result.Error);
            Assert.Equal(cwd, executor.LastOptions!.Cwd);
        }
    }

    private static NodePtcRuntime Build(
        PtcNodeConfig? config = null,
        PtcLaunchConfig? launch = null,
        IPtcProgramExecutor? executor = null,
        IPtcPolicyProcesses? processes = null,
        Func<string, string>? strip = null,
        SandboxMode mode = SandboxMode.DangerFullAccess,
        string? root = null) =>
        new(new Context(), new NodePtcRuntimeOptions(
            config ?? new PtcNodeConfig(),
            PtcLaunch.ResolveLaunch(launch, false, "node"),
            mode,
            root ?? Workspace,
            processes ?? new FakeProcesses(),
            executor ?? new FakeExecutor(),
            strip));

    private static PtcRunRequest Request(
        string program = "",
        IReadOnlyList<PtcBindingNamespace>? bindings = null,
        SandboxExecutionPolicy? policy = null,
        string? cwd = null,
        Optional<double?> timeoutMs = default) =>
        new(program, bindings ?? [], null, cwd, timeoutMs, policy);

    private static SandboxExecutionPolicy Policy(
        SandboxMode mode = SandboxMode.DangerFullAccess,
        string? root = null,
        SessionId? sessionId = null) =>
        new(mode, root ?? Workspace, sessionId);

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

    private static string? StrOf(PtcJsonObject obj, string key) =>
        obj.Entries.TryGetValue(key, out var found) && found is PtcJsonString text ? text.Value : null;

    private static double NumOf(PtcJsonObject obj, string key) =>
        obj.Entries.TryGetValue(key, out var found) && found is PtcJsonNumber number ? number.Value : double.NaN;

    private static bool SameJson(PtcJsonValue left, PtcJsonValue? right) =>
        right is not null && JsonNode.DeepEquals(
            JsonNode.Parse(PtcJsonValueBytes.Serialize(left)),
            JsonNode.Parse(PtcJsonValueBytes.Serialize(right)));

    private sealed class FakeProcesses : IPtcPolicyProcesses
    {
        public List<(SandboxExecutionPolicy Policy, Func<Task> Release)> Registrations { get; } = [];

        public SessionId? LastWaited { get; private set; }

        public TaskCompletionSource? WaitGate { get; set; }

        public bool Unregistered { get; private set; }

        public Action Register(SandboxExecutionPolicy policy, Func<Task> release)
        {
            Registrations.Add((policy, release));
            return () => Unregistered = true;
        }

        public async Task WaitAsync(SessionId? sessionId)
        {
            LastWaited = sessionId;
            if (WaitGate is { } gate) await gate.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    private sealed class FakeExecutor : IPtcProgramExecutor
    {
        public PtcHostExecutionOptions? LastOptions { get; private set; }

        public Func<PtcHostExecutionOptions, Task<PtcRunResult>>? Handler { get; set; }

        public Task<PtcRunResult> ExecuteAsync(PtcHostExecutionOptions options)
        {
            LastOptions = options;
            return Handler is null
                ? Task.FromResult(new PtcRunResult([]))
                : Handler(options);
        }
    }

    private sealed class EndToEndTransport : IJsonChannelTransport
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

    private sealed class EndToEndStream : IManagedRawOutputStream
    {
        public bool ReadableEnded { get; private set; }

        public bool Destroyed { get; private set; }

        public void Resume() { }

        public void Dispose() => Destroy();

        public void Destroy() => FinishEnd();

        public void FinishEnd()
        {
            Destroyed = true;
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

    private sealed class EndToEndProcess : IPtcHostProcess
    {
        private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public EndToEndTransport Transport { get; } = new();

        public IJsonChannelTransport Control => Transport;

        public EndToEndStream Out { get; } = new();

        public IManagedRawOutputStream? Stdout => Out;

        public IManagedRawOutputStream? Stderr => Out;

        public bool Terminated { get; private set; }

        public Task Done => _done.Task;

        public event Action<byte[]>? StdoutData
        {
            add { }
            remove { }
        }

        public event Action<byte[]>? StderrData
        {
            add { }
            remove { }
        }

        public void Terminate()
        {
            Terminated = true;
            Out.FinishEnd();
            _done.TrySetResult();
        }

        public Task WaitForExitAsync() => Task.CompletedTask;
    }
}
