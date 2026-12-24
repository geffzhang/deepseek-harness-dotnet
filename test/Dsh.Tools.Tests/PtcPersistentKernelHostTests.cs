namespace Dsh.Tools.Tests;

using System.Text.Json.Nodes;

using Dsh.Cordis;
using Dsh.Cosmokit;
using Dsh.Infra;
using Dsh.Ptc.Runtime;
using Dsh.Sandbox;
using Dsh.Session;

/// <summary>
/// 持久内核真进程装配判据（§1142，上游 <c>persistent-host.spec.ts</c>／<c>persistent.spec.ts</c>
/// 的 <c>Kernel.start</c>／<c>stop</c>／<c>dispose</c> 面）：真子进程 ready 握手后的多求值状态保留、
/// 无归属者临时进程、释放重开、原生输出归属、绑定跨求值、超时/取消/溢出/坏帧清状态与卸载收口。
/// </summary>
public sealed class PtcPersistentKernelHostTests
{
    private static readonly string Cwd = Path.GetFullPath(".");
    private static readonly string Child = PtcOsProcessTests.ChildExecutable;

    [Fact]
    public async Task T2836CreateHostedRetainsStateAcrossEvaluationsInOneProcess()
    {
        var runtime = Host();
        await using var _ = runtime;
        var owner = new object();

        var first = await runtime.RunAsync(runtime.Resolve(Request("set:a=41;log:first", owner)))
            .WaitAsync(TimeSpan.FromSeconds(10));
        var second = await runtime.RunAsync(runtime.Resolve(Request("get:a", owner)))
            .WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Null(first.Error);
        Assert.Null(second.Error);
        Assert.Equal("41", second.Value?.GetValue<string>());
        Assert.Contains("first", first.Logs);
        Assert.Equal(SandboxMode.ReadOnly, second.Sandbox?.Mode);
        Assert.Equal(SandboxEnforcement.Partial, second.Sandbox?.Enforcement);
    }

    [Fact]
    public async Task T2837OwnerlessRunsUseFreshTemporaryProcesses()
    {
        var runtime = Host();
        await using var _ = runtime;

        var first = await runtime.RunAsync(runtime.Resolve(Request("set:a=1;value:first")))
            .WaitAsync(TimeSpan.FromSeconds(10));
        var second = await runtime.RunAsync(runtime.Resolve(Request("get:a")))
            .WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Null(first.Error);
        Assert.Null(second.Error);
        Assert.Equal("first", first.Value?.GetValue<string>());
        Assert.Equal("absent", second.Value?.GetValue<string>());
    }

    [Fact]
    public async Task T2838ReleaseDisposesProcessAndNextRunStartsFresh()
    {
        var runtime = Host();
        await using var _ = runtime;
        var owner = new object();

        var first = await runtime.RunAsync(runtime.Resolve(Request("set:a=5", owner)))
            .WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null(first.Error);

        await runtime.ReleaseAsync(owner);
        await runtime.ReleaseAsync(owner);

        var after = await runtime.RunAsync(runtime.Resolve(Request("get:a", owner)))
            .WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null(after.Error);
        Assert.Equal("absent", after.Value?.GetValue<string>());
    }

    [Fact]
    public async Task T2839ReportsWorkerExitWhenProcessDiesDuringEvaluationAndClearsState()
    {
        var runtime = Host();
        await using var _ = runtime;
        var owner = new object();

        await runtime.RunAsync(runtime.Resolve(Request("set:a=1", owner))).WaitAsync(TimeSpan.FromSeconds(10));
        var died = await runtime.RunAsync(runtime.Resolve(Request("sleep:50;exit:5", owner)))
            .WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(PtcFailureKind.WorkerExit, died.Error?.Kind);
        Assert.Contains("(5", died.Error?.Message);
        Assert.Contains("retained variables were cleared", died.Error?.Message);

        var next = await runtime.RunAsync(runtime.Resolve(Request("get:a", owner)))
            .WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("absent", next.Value?.GetValue<string>());
    }

    [Fact]
    public async Task T2840AttributesNativeOutputOnlyWhileEvaluationIsActive()
    {
        // 让路接缝给原生 stdout/stderr 读循环一个确定窗口，对齐上游 setImmediate 对排队的原生输出让路。
        var runtime = Host(childArgs: ["--idle-write", "idle-bytes"], afterExitFrames: () => Task.Delay(100));
        await using var _ = runtime;
        var owner = new object();

        var first = await runtime.RunAsync(runtime.Resolve(Request("raw:hello-out;rawe:hello-err;value:done1", owner)))
            .WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null(first.Error);
        Assert.Contains("hello-out", first.Logs);
        Assert.Contains("hello-err", first.Logs);
        Assert.DoesNotContain(first.Logs, log => log.Contains("idle-bytes", StringComparison.Ordinal));

        // 子进程在两次求值之间（首次 done 让路收口后）写原生输出；空闲期字节必须被忽略。
        await Task.Delay(400);
        var second = await runtime.RunAsync(runtime.Resolve(Request("value:done2", owner)))
            .WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null(second.Error);
        Assert.Equal("done2", second.Value?.GetValue<string>());
        Assert.DoesNotContain(second.Logs, log => log.Contains("idle-bytes", StringComparison.Ordinal));
    }

    [Fact]
    public async Task T2841RoundTripsBindingsAcrossPersistentEvaluations()
    {
        var runtime = Host();
        await using var _ = runtime;
        var owner = new object();
        var bindings = new[]
        {
            new PtcBindingNamespace("tools", new Dictionary<string, PtcBindingFunction>(StringComparer.Ordinal)
            {
                ["test"] = args => Task.FromResult<JsonNode?>(JsonValue.Create("pong:" + args?.GetValue<string>())),
            }),
        };

        var first = await runtime.RunAsync(runtime.Resolve(Request("call:tools:test:ping", owner, bindings)))
            .WaitAsync(TimeSpan.FromSeconds(10));
        var second = await runtime.RunAsync(runtime.Resolve(Request("call:tools:test:pong", owner, bindings)))
            .WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Null(first.Error);
        Assert.Null(second.Error);
        Assert.Contains("\"value\":[\"pong:ping\"]", first.Value?.GetValue<string>());
        Assert.Contains("\"value\":[\"pong:pong\"]", second.Value?.GetValue<string>());
    }

    [Fact]
    public async Task T2842TimeoutClearsRetainedState()
    {
        var runtime = Host();
        await using var _ = runtime;
        var owner = new object();

        await runtime.RunAsync(runtime.Resolve(Request("set:a=1", owner))).WaitAsync(TimeSpan.FromSeconds(10));
        var timedOut = await runtime.RunAsync(runtime.Resolve(Request("sleep:5000", owner, timeoutMs: 100)))
            .WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(PtcFailureKind.Timeout, timedOut.Error?.Kind);
        Assert.Contains("execution deadline reached (100ms)", timedOut.Error?.Message);
        Assert.Contains("retained variables were cleared", timedOut.Error?.Message);

        var next = await runtime.RunAsync(runtime.Resolve(Request("get:a", owner)))
            .WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("absent", next.Value?.GetValue<string>());
    }

    [Fact]
    public async Task T2843AbortClearsRetainedState()
    {
        var runtime = Host();
        await using var scope = runtime;
        var owner = new object();
        await runtime.RunAsync(runtime.Resolve(Request("set:a=1", owner))).WaitAsync(TimeSpan.FromSeconds(10));

        var controller = new AbortController();
        var run = runtime.RunAsync(runtime.Resolve(Request("sleep:5000", owner, signal: controller.Signal)));
        _ = Task.Delay(150).ContinueWith(_ => controller.Abort("caller cancelled"), TaskScheduler.Default);
        var aborted = await run.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(PtcFailureKind.Abort, aborted.Error?.Kind);
        Assert.Equal("execution canceled; retained variables were cleared", aborted.Error?.Message);

        var next = await runtime.RunAsync(runtime.Resolve(Request("get:a", owner)))
            .WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("absent", next.Value?.GetValue<string>());
    }

    [Fact]
    public async Task T2844RejectsConcurrentRunsForOneOwner()
    {
        var runtime = Host();
        await using var _ = runtime;
        var owner = new object();

        var slow = runtime.RunAsync(runtime.Resolve(Request("sleep:300;value:done", owner)));
        await Task.Delay(80);
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await runtime.RunAsync(runtime.Resolve(Request("value:second", owner))));

        var first = await slow.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null(first.Error);
        Assert.Equal("done", first.Value?.GetValue<string>());
    }

    [Fact]
    public async Task T2845DisposalAbortsInFlightRunAndUnregistersPolicy()
    {
        var processes = new FakeProcesses();
        var runtime = Host(processes: processes);
        var run = runtime.RunAsync(runtime.Resolve(Request("sleep:5000", new object())));

        await processes.WaitForRegistrationAsync();
        await runtime.DisposeAsync();

        var result = await run.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(PtcFailureKind.Abort, result.Error?.Kind);
        Assert.Equal("PTC environment disposed; retained variables were cleared", result.Error?.Message);
        // §1144 后运行前门（index.ts 的 live 登记）与内核（persistent.ts 的 Kernel 登记）各注销一次。
        Assert.Equal(2, processes.Unregistered);
    }

    [Fact]
    public async Task T2846RefusesEmbeddedLaunchAndRestrictedModeWithoutConfine()
    {
        Assert.Throws<InvalidOperationException>(() => PtcPersistentRuntime.CreateHosted(
            new Context(),
            new PtcHostRuntimeOptions(
                new PtcLaunchConfig.Embedded(Child),
                true,
                Child,
                new IdentityMapper(),
                (name, _) => Task.FromResult(name)),
            new NoWaitProcesses(),
            Cwd));

        var runtime = Host(noConfine: true);
        await using var _ = runtime;
        var result = await runtime.RunAsync(runtime.Resolve(Request("value:hi")))
            .WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(PtcFailureKind.SandboxUnavailable, result.Error?.Kind);
    }

    [Fact]
    public async Task T2847RejectsInvalidProcessTrafficAndStopsKernel()
    {
        var runtime = Host();
        await using var _ = runtime;
        var owner = new object();

        var result = await runtime.RunAsync(runtime.Resolve(Request("badframe;value:never", owner)))
            .WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(PtcFailureKind.Protocol, result.Error?.Kind);
        Assert.Contains("frame does not belong to the active PTC evaluation", result.Error?.Message);
        Assert.Contains("retained variables were cleared", result.Error?.Message);
    }

    [Fact]
    public async Task T2848OutputOverflowClearsRetainedState()
    {
        var runtime = Host();
        await using var _ = runtime;
        var owner = new object();

        await runtime.RunAsync(runtime.Resolve(Request("set:a=1", owner))).WaitAsync(TimeSpan.FromSeconds(10));
        var overflow = await runtime.RunAsync(runtime.Resolve(Request("overflow", owner)))
            .WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(PtcFailureKind.OutputLimit, overflow.Error?.Kind);

        var next = await runtime.RunAsync(runtime.Resolve(Request("get:a", owner)))
            .WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("absent", next.Value?.GetValue<string>());
    }

    private static PtcPersistentRuntime Host(
        string[]? childArgs = null,
        IPtcPolicyProcesses? processes = null,
        IReadOnlyDictionary<string, string?>? ambient = null,
        PtcNodeConfig? config = null,
        Func<IReadOnlyList<string>, SandboxExecutionPolicy, CancellationToken, Task<PtcConfinedArgv>>? confine = null,
        bool noConfine = false,
        Func<Task>? afterExitFrames = null)
    {
        var args = new List<string> { Child, "--persistent" };
        if (childArgs is not null) args.AddRange(childArgs);
        return PtcPersistentRuntime.CreateHosted(
            new Context(),
            new PtcHostRuntimeOptions(
                new PtcLaunchConfig.NodeScript(Child, Child),
                false,
                Child,
                new IdentityMapper(),
                (name, _) => Task.FromResult(name),
                noConfine ? null : confine ?? ((_, _, _) =>
                    Task.FromResult(new PtcConfinedArgv(args, SandboxEnforcement.Partial, [], []))),
                ambient ?? new Dictionary<string, string?>(StringComparer.Ordinal),
                AfterExitFrames: afterExitFrames),
            processes ?? new NoWaitProcesses(),
            Cwd,
            config ?? new PtcNodeConfig
            {
                ExecutionMode = PtcExecutionMode.PersistentInMemory,
                MaxOutputBytes = 4096,
                MaxMessageBytes = 1024 * 1024,
                MaxPendingCalls = 8,
                GraceMs = 200,
                TimeoutMs = 5_000,
                MaxTimeoutMs = 60_000,
            },
            SandboxMode.ReadOnly);
    }

    private static PtcRunRequest Request(
        string program,
        object? owner = null,
        IReadOnlyList<PtcBindingNamespace>? bindings = null,
        double? timeoutMs = null,
        AbortSignal? signal = null) =>
        new(
            program,
            bindings ?? [],
            owner,
            null,
            timeoutMs is null ? default : Optional<double?>.Of(timeoutMs),
            new SandboxExecutionPolicy(SandboxMode.ReadOnly, Cwd),
            signal);

    private sealed class IdentityMapper : IProcessPathMapper
    {
        public string? ProcessPathFromHostPath(string hostPath) => hostPath;
    }

    private sealed class NoWaitProcesses : IPtcPolicyProcesses
    {
        public Action Register(SandboxExecutionPolicy policy, Func<Task> release) => () => { };

        public Task WaitAsync(SessionId? sessionId) => Task.CompletedTask;
    }

    private sealed class FakeProcesses : IPtcPolicyProcesses
    {
        private int _unregistered;
        private readonly TaskCompletionSource<Func<Task>> _registered =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Unregistered => Volatile.Read(ref _unregistered);

        public Action Register(SandboxExecutionPolicy policy, Func<Task> release)
        {
            _registered.TrySetResult(release);
            return () => Interlocked.Increment(ref _unregistered);
        }

        public Task WaitAsync(SessionId? sessionId) => Task.CompletedTask;

        public Task<Func<Task>> WaitForRegistrationAsync() =>
            _registered.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }
}
