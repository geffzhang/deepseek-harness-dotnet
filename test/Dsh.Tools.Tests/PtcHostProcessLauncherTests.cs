namespace Dsh.Tools.Tests;

using System.Text.Json.Nodes;

using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Ptc.Runtime;
using Dsh.Sandbox;
using Dsh.Session;

/// <summary>
/// 上层宿主装配判据（§1139）：<c>NodePtcRuntime → PtcHostProcessLauncher → PtcHostLaunch →
/// PtcOsProcess → PtcHostExecution</c> 全链真进程接线。
/// </summary>
public sealed class PtcHostProcessLauncherTests
{
    private static readonly string Cwd = Path.GetFullPath(".");
    private static readonly string Child = PtcOsProcessTests.ChildExecutable;

    [Fact]
    public async Task T2801CreateHostedRunsRealChildThroughFullAssembly()
    {
        var runtime = Host();
        await using var _ = runtime;

        var result = await runtime.RunAsync(runtime.Resolve(Request("return 1")))
            .WaitAsync(TimeSpan.FromSeconds(15));

        Assert.Null(result.Error);
        Assert.Equal("ok", result.Value?.GetValue<string>());
        Assert.Equal(new PtcRunSandbox(SandboxMode.DangerFullAccess, false), result.Sandbox);
    }

    [Fact]
    public async Task T2802PropagatesConfineEvidenceIntoExecutionResult()
    {
        var runtime = Host(confine: (argv, _, _) => Task.FromResult(new PtcConfinedArgv(
            [Child, "--error-kind", "exception", "--error-message", "EACCES: blocked"],
            SandboxEnforcement.Partial, [], ["EACCES"])));
        await using var _ = runtime;

        var result = await runtime.RunAsync(runtime.Resolve(Request("return 1", policy: Policy(SandboxMode.ReadOnly))))
            .WaitAsync(TimeSpan.FromSeconds(15));

        Assert.Equal(PtcFailureKind.Exception, result.Error?.Kind);
        Assert.Equal("EACCES: blocked", result.Error?.Message);
        Assert.Equal(SandboxEnforcement.Partial, result.Sandbox?.Enforcement);
        Assert.True(result.Sandbox?.Denied);
    }

    [Fact]
    public async Task T2803AttributesMissingExecutableAsWorkerExit()
    {
        var runtime = Host(resolveExecutable: (_, _) => Task.FromResult(Path.Combine(Cwd, "missing-ptc-child.exe")));
        await using var _ = runtime;

        var result = await runtime.RunAsync(runtime.Resolve(Request("return 1")))
            .WaitAsync(TimeSpan.FromSeconds(15));

        Assert.Equal(PtcFailureKind.WorkerExit, result.Error?.Kind);
        Assert.Contains("missing-ptc-child.exe", result.Error?.Message);
    }

    [Fact]
    public async Task T2804RefusesRestrictedModeWithoutConfine()
    {
        var runtime = Host();
        await using var _ = runtime;

        await Assert.ThrowsAsync<SandboxUnavailableError>(async () =>
            await runtime.RunAsync(runtime.Resolve(Request("return 1", policy: Policy(SandboxMode.ReadOnly))))
                .WaitAsync(TimeSpan.FromSeconds(15)));
    }

    [Fact]
    public async Task T2805PropagatesAbortIntoHostedExecution()
    {
        var controller = new AbortController();
        controller.Abort("caller cancelled");
        var runtime = Host();
        await using var _ = runtime;

        var result = await runtime.RunAsync(runtime.Resolve(Request("return 1", signal: controller.Signal)))
            .WaitAsync(TimeSpan.FromSeconds(15));

        Assert.Equal(PtcFailureKind.Abort, result.Error?.Kind);
        Assert.Contains("caller cancelled", result.Error?.Message);
    }

    [Fact]
    public async Task T2806ScrubsAmbientEnvironmentBeforeRealChild()
    {
        var runtime = Host(
            ambient: new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["DSH_TEST_SECRET"] = "s3cret",
                [PtcHostLaunch.ElectronRunAsNode] = "1",
            },
            confine: (_, _, _) => Task.FromResult(new PtcConfinedArgv(
                [Child, "--env-keys", "DSH_TEST_SECRET,ELECTRON_RUN_AS_NODE"],
                SandboxEnforcement.Partial, [], [])));
        await using var _ = runtime;

        var result = await runtime.RunAsync(runtime.Resolve(Request("return 1", policy: Policy(SandboxMode.ReadOnly))))
            .WaitAsync(TimeSpan.FromSeconds(15));

        Assert.Null(result.Error);
        Assert.Contains("env:DSH_TEST_SECRET=absent", result.Logs);
        Assert.Contains("env:ELECTRON_RUN_AS_NODE=absent", result.Logs);
    }

    [Fact]
    public async Task T2807RunsSequentialHostedRunsWithFreshProcesses()
    {
        var calls = 0;
        var runtime = Host(confine: (_, _, _) => Task.FromResult(new PtcConfinedArgv(
            [Child, "--value", ++calls == 1 ? "first" : "second"],
            SandboxEnforcement.Partial, [], [])));
        await using var _ = runtime;

        var first = await runtime.RunAsync(runtime.Resolve(Request("return 1", policy: Policy(SandboxMode.ReadOnly))))
            .WaitAsync(TimeSpan.FromSeconds(15));
        var second = await runtime.RunAsync(runtime.Resolve(Request("return 2", policy: Policy(SandboxMode.ReadOnly))))
            .WaitAsync(TimeSpan.FromSeconds(15));

        Assert.Null(first.Error);
        Assert.Null(second.Error);
        Assert.Equal("first", first.Value?.GetValue<string>());
        Assert.Equal("second", second.Value?.GetValue<string>());
    }

    [Fact]
    public async Task T2808RoundTripsBindingsThroughHostedRuntime()
    {
        var namespaces = new[]
        {
            new PtcBindingNamespace("tools", new Dictionary<string, PtcBindingFunction>(StringComparer.Ordinal)
            {
                ["test"] = args => Task.FromResult<JsonNode?>(JsonValue.Create("pong:" + args?.GetValue<string>())),
            }),
        };
        var runtime = Host(confine: (_, _, _) => Task.FromResult(new PtcConfinedArgv(
            [Child, "--call-id", "1", "--call-global", "tools", "--call-name", "test", "--call-arg", "ping"],
            SandboxEnforcement.Partial, [], [])));
        await using var _ = runtime;

        var result = await runtime.RunAsync(runtime.Resolve(Request("return 1", bindings: namespaces,
            policy: Policy(SandboxMode.ReadOnly)))).WaitAsync(TimeSpan.FromSeconds(15));

        Assert.Null(result.Error);
        Assert.Contains(result.Logs, log => log.Contains("pong:ping", StringComparison.Ordinal));
    }

    [Fact]
    public async Task T2809ClassifiesBadUtf8FromHostedRealChildAsProtocolFailure()
    {
        var runtime = Host(confine: (_, _, _) => Task.FromResult(new PtcConfinedArgv(
            [Child, "--bad-utf8"], SandboxEnforcement.Partial, [], [])));
        await using var _ = runtime;

        var result = await runtime.RunAsync(runtime.Resolve(Request("return 1", policy: Policy(SandboxMode.ReadOnly))))
            .WaitAsync(TimeSpan.FromSeconds(15));

        Assert.Equal(PtcFailureKind.Protocol, result.Error?.Kind);
    }

    [Fact]
    public async Task T2810DisposalAbortsHostedRun()
    {
        var processes = new FakeProcesses();
        var runtime = Host(processes: processes, confine: (_, _, _) => Task.FromResult(new PtcConfinedArgv(
            [Child, "--no-done", "--hold-ms", "5000"], SandboxEnforcement.Partial, [], [])));
        var run = runtime.RunAsync(runtime.Resolve(Request("return 1", policy: Policy(SandboxMode.ReadOnly))));

        await processes.WaitForRegistrationAsync();
        await runtime.DisposeAsync();

        var result = await run.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(PtcFailureKind.Abort, result.Error?.Kind);
    }

    [Fact]
    public async Task T2811PolicyInvalidationAbortsHostedRun()
    {
        var processes = new FakeProcesses();
        var runtime = Host(processes: processes, confine: (_, _, _) => Task.FromResult(new PtcConfinedArgv(
            [Child, "--no-done", "--hold-ms", "5000"], SandboxEnforcement.Partial, [], [])));
        await using var _ = runtime;
        var run = runtime.RunAsync(runtime.Resolve(Request("return 1", policy: Policy(SandboxMode.ReadOnly))));

        var release = await processes.WaitForRegistrationAsync();
        await release();

        var result = await run.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(PtcFailureKind.Abort, result.Error?.Kind);
    }

    [Fact]
    public async Task T2948UnregistersSessionResourceWhenProcessSpawnFails()
    {
        // 对应上游 host-failures.spec.ts:530：进程启动失败仍注销本次运行的会话资源，不留悬挂登记。
        var processes = new RecordingProcesses();
        var runtime = Host(processes: processes,
            resolveExecutable: (_, _) => Task.FromResult(Path.Combine(Cwd, "missing-ptc-child.exe")));
        await using var _ = runtime;

        var result = await runtime.RunAsync(runtime.Resolve(Request("return 1")))
            .WaitAsync(TimeSpan.FromSeconds(15));

        Assert.Equal(PtcFailureKind.WorkerExit, result.Error?.Kind);
        Assert.Contains("missing-ptc-child.exe", result.Error?.Message);
        Assert.Equal(1, processes.Registrations);
        Assert.Equal(1, processes.Unregistered);
    }

    [Fact]
    public async Task T2960AlreadyAbortedRunSkipsExecutableLookupAndSpawn()
    {
        // 上游 host-failures.spec.ts:199：已中止调用不开始可执行解析，也不派生进程。
        var controller = new AbortController();
        controller.Abort("already stopped");
        var lookups = 0;
        var processes = new RecordingProcesses();
        var runtime = Host(processes: processes, resolveExecutable: (_, _) =>
        {
            Interlocked.Increment(ref lookups);
            return Task.FromResult(Child);
        });
        await using var _ = runtime;

        var result = await runtime.RunAsync(runtime.Resolve(Request("return 1", signal: controller.Signal)))
            .WaitAsync(TimeSpan.FromSeconds(15));

        Assert.Equal(PtcFailureKind.Abort, result.Error?.Kind);
        Assert.Equal("already stopped", result.Error?.Message);
        Assert.Equal(0, lookups);
        Assert.Equal(1, processes.Registrations);
        Assert.Equal(1, processes.Unregistered);
    }

    [Fact]
    public async Task T2962CancellationRacingExecutableLookupCompletionDoesNotSpawn()
    {
        // 上游 host-failures.spec.ts:232：解析完成与取消竞态时不得启动子进程。
        var controller = new AbortController();
        var lookups = 0;
        var runtime = Host(resolveExecutable: async (_, _) =>
        {
            Interlocked.Increment(ref lookups);
            await Task.Yield();
            controller.Abort("lookup canceled");
            return Child;
        });
        await using var _ = runtime;

        var result = await runtime.RunAsync(runtime.Resolve(Request("return 1", signal: controller.Signal)))
            .WaitAsync(TimeSpan.FromSeconds(15));

        Assert.Equal(PtcFailureKind.Abort, result.Error?.Kind);
        Assert.Equal("lookup canceled", result.Error?.Message);
        Assert.Equal(1, lookups);
    }

    [Fact]
    public async Task T2963CancellationDuringConfinementResolvesWithoutSpawning()
    {
        // 上游 host-failures.spec.ts:243：沙箱 wrap 在取消后才返回，同样不启动子进程。
        var controller = new AbortController();
        var confines = 0;
        var runtime = Host(confine: (argv, _, _) =>
        {
            Interlocked.Increment(ref confines);
            controller.Abort("confinement cancelled");
            return Task.FromResult(new PtcConfinedArgv(argv, SandboxEnforcement.Partial, [], []));
        });
        await using var _ = runtime;

        var result = await runtime.RunAsync(runtime.Resolve(Request(
            "return 1", policy: Policy(SandboxMode.ReadOnly), signal: controller.Signal)))
            .WaitAsync(TimeSpan.FromSeconds(15));

        Assert.Equal(PtcFailureKind.Abort, result.Error?.Kind);
        Assert.Equal("confinement cancelled", result.Error?.Message);
        Assert.Equal(1, confines);
    }

    private static NodePtcRuntime Host(
        IPtcPolicyProcesses? processes = null,
        Func<string, CancellationToken, Task<string>>? resolveExecutable = null,
        Func<IReadOnlyList<string>, SandboxExecutionPolicy, CancellationToken, Task<PtcConfinedArgv>>? confine = null,
        IReadOnlyDictionary<string, string?>? ambient = null) =>
        NodePtcRuntime.CreateHosted(
            new Context(),
            new PtcHostRuntimeOptions(
                new PtcLaunchConfig.NodeScript(Child, Cwd),
                false,
                Child,
                new IdentityMapper(),
                resolveExecutable ?? ((name, _) => Task.FromResult(name)),
                confine,
                ambient),
            processes ?? new NoWaitProcesses(),
            Cwd,
            new PtcNodeConfig { MaxOutputBytes = 1024, MaxMessageBytes = 1024 * 1024, GraceMs = 200 });

    private static PtcRunRequest Request(
        string program,
        IReadOnlyList<PtcBindingNamespace>? bindings = null,
        SandboxExecutionPolicy? policy = null,
        AbortSignal? signal = null) =>
        new(program, bindings ?? [], null, null, default, policy, signal);

    private static SandboxExecutionPolicy Policy(SandboxMode mode = SandboxMode.ReadOnly) =>
        new(mode, Cwd);

    private sealed class IdentityMapper : IProcessPathMapper
    {
        public string? ProcessPathFromHostPath(string hostPath) => hostPath;
    }

    private sealed class NoWaitProcesses : IPtcPolicyProcesses
    {
        public Action Register(SandboxExecutionPolicy policy, Func<Task> release) => () => { };

        public Task WaitAsync(SessionId? sessionId) => Task.CompletedTask;
    }

    private sealed class RecordingProcesses : IPtcPolicyProcesses
    {
        private int _registrations;
        private int _unregistered;

        public int Registrations => Volatile.Read(ref _registrations);

        public int Unregistered => Volatile.Read(ref _unregistered);

        public Action Register(SandboxExecutionPolicy policy, Func<Task> release)
        {
            Interlocked.Increment(ref _registrations);
            return () => Interlocked.Increment(ref _unregistered);
        }

        public Task WaitAsync(SessionId? sessionId) => Task.CompletedTask;
    }

    private sealed class FakeProcesses : IPtcPolicyProcesses
    {
        private readonly TaskCompletionSource<Func<Task>> _registered =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Action Register(SandboxExecutionPolicy policy, Func<Task> release)
        {
            _registered.TrySetResult(release);
            return () => { };
        }

        public Task WaitAsync(SessionId? sessionId) => Task.CompletedTask;

        public Task<Func<Task>> WaitForRegistrationAsync() =>
            _registered.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }
}
