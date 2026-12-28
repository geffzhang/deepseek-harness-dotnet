namespace Dsh.Tools.Tests;

using System.Collections.Concurrent;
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

    [Fact]
    public async Task T2873IdleCrashWarnsBoundedStderrTailAndReleasesOwner()
    {
        var warnings = new ConcurrentQueue<string>();
        var runtime = Host(
            childArgs: ["--stderr", new string('x', 200) + "idle fatal diagnostic"],
            warn: warnings.Enqueue,
            maxOutputBytes: 100);
        await using var _ = runtime;
        var owner = new object();

        // 首次求值结算后，子进程在空闲期延迟退出并写出超长 stderr，告警只保留有界尾窗。
        var first = await runtime.RunAsync(runtime.Resolve(Request("value:ok;late-exit:9:200", owner)))
            .WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null(first.Error);

        await WaitUntilAsync(() => warnings.Count >= 1);
        Assert.Equal($"Node process exited (9, signal null): {new string('x', 79)}idle fatal diagnostic",
            Assert.Single(warnings));
        await runtime.ReleaseAsync(owner).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Single(warnings);

        var next = await runtime.RunAsync(runtime.Resolve(Request("get:a", owner)))
            .WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null(next.Error);
        Assert.Equal("absent", next.Value?.GetValue<string>());
    }

    [Fact]
    public async Task T2874ReleaseWarnsWhenOutputPipeDidNotDrainAndIsIdempotent()
    {
        var warnings = new ConcurrentQueue<string>();
        var runtime = Host(warn: warnings.Enqueue, spawn: options =>
        {
            var real = PtcOsProcess.Start(options);
            return new DrainFaultProcess(real, new DestroyedStream(real.Stdout!));
        });
        await using var _ = runtime;
        var owner = new object();

        var first = await runtime.RunAsync(runtime.Resolve(Request("log:captured;value:42", owner)))
            .WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null(first.Error);
        Assert.Contains("captured", first.Logs);

        await runtime.ReleaseAsync(owner).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("persistent Node process exited but its output did not drain cleanly",
            Assert.Single(warnings));
        await runtime.ReleaseAsync(owner).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Single(warnings);
    }

    [Fact]
    public async Task T2875TemporaryProcessPipeDrainFailurePreservesLogs()
    {
        var runtime = Host(spawn: options =>
        {
            var real = PtcOsProcess.Start(options);
            return new DrainFaultProcess(real, new DestroyedStream(real.Stdout!));
        });
        await using var _ = runtime;

        var result = await runtime.RunAsync(runtime.Resolve(Request("log:captured before cleanup;value:42")))
            .WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(["captured before cleanup"], result.Logs);
        Assert.Equal(PtcFailureKind.WorkerExit, result.Error?.Kind);
        Assert.Equal("managed process exited but its output did not drain cleanly", result.Error?.Message);
    }

    [Fact]
    public async Task T2876RetriesProcessObservationBeforeReleasingOwnerAfterCleanupFailure()
    {
        var attempts = 0;
        var warnings = new ConcurrentQueue<string>();
        var runtime = Host(warn: warnings.Enqueue, spawn: options =>
        {
            var real = PtcOsProcess.Start(options);
            return new FailingExitProcess(real, () => ++attempts == 1
                ? Task.FromException(new IOException("release cleanup failed"))
                : real.WaitForExitAsync());
        });
        await using var _ = runtime;
        var owner = new object();

        var first = await runtime.RunAsync(runtime.Resolve(Request("value:ok", owner)))
            .WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null(first.Error);

        var failure = await Assert.ThrowsAsync<IOException>(async () =>
            await runtime.ReleaseAsync(owner).WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal("release cleanup failed", failure.Message);
        Assert.Equal(1, attempts);

        var rejected = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await runtime.RunAsync(runtime.Resolve(Request("value:again", owner)))
                .WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Contains("cleanup is incomplete", rejected.Message);

        await runtime.ReleaseAsync(owner).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(2, attempts);
        Assert.DoesNotContain("release cleanup failed", warnings);
        await runtime.DisposeAsync();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task T2880ClassifiesConfinedSpawnFailureWithRunnerEvidence(bool runnerFailure)
    {
        const string runner = "/missing-ptc-sandbox-runner";
        var runtime = Host(
            confine: (_, _, _) => Task.FromResult(new PtcConfinedArgv(
                [runner], SandboxEnforcement.Partial, [], [])),
            spawn: options => throw new PtcRunnerSpawnException("spawn failed",
                new RunnerSpawnError("ENOENT", runnerFailure ? runner : "/other",
                    runnerFailure ? $"spawn {runner}" : "spawn")));
        await using var scope = runtime;

        var result = await runtime.RunAsync(runtime.Resolve(Request("value:hi")))
            .WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(
            runnerFailure ? PtcFailureKind.SandboxUnavailable : PtcFailureKind.WorkerExit,
            result.Error?.Kind);
        Assert.Equal(SandboxMode.ReadOnly, result.Sandbox?.Mode);
        Assert.Equal(SandboxEnforcement.Partial, result.Sandbox?.Enforcement);
        Assert.False(result.Sandbox?.Denied);
    }

    [Fact]
    public async Task T2881ReportsSandboxRunnerRefusalBeforeReplReady()
    {
        var runtime = Host(
            confine: (_, _, _) => Task.FromResult(new PtcConfinedArgv(
                [Child, "--persistent", "--skip-open", "1", "--stderr-now", "1", "--exit", "127", "--stderr", "sandbox runner rejected the file policy"],
                SandboxEnforcement.Full,
                [new RunnerFailureRule([127], ["sandbox runner rejected"])], [])));
        await using var scope = runtime;

        var result = await runtime.RunAsync(runtime.Resolve(Request("value:hi")))
            .WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(PtcFailureKind.SandboxUnavailable, result.Error?.Kind);
        Assert.Contains("127", result.Error?.Message);
        Assert.Contains("sandbox runner rejected the file policy", result.Error?.Message);
        Assert.Equal(new PtcRunSandbox(SandboxMode.ReadOnly, false, SandboxEnforcement.Full), result.Sandbox);
    }

    [Fact]
    public async Task T2882MarksDeniedWhenDenialSignatureMatchesNonSandboxUnavailableFailure()
    {
        var runtime = Host(
            confine: (_, _, _) => Task.FromResult(new PtcConfinedArgv(
                [Child, "--persistent", "--skip-open", "1", "--stderr-now", "1", "--exit", "127", "--stderr", "sandbox runner rejected the file policy"],
                SandboxEnforcement.Full, [], ["sandbox runner rejected"])));
        await using var scope = runtime;

        var result = await runtime.RunAsync(runtime.Resolve(Request("value:hi")))
            .WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(PtcFailureKind.WorkerExit, result.Error?.Kind);
        Assert.Contains("sandbox runner rejected the file policy", result.Error?.Message);
        Assert.Equal(new PtcRunSandbox(SandboxMode.ReadOnly, true, SandboxEnforcement.Full), result.Sandbox);
    }

    [Fact]
    public async Task T2885TerminatesWhenBindingResultExceedsControlWriteBudget()
    {
        var runtime = Host(maxMessageBytes: 1024);
        await using var scope = runtime;
        var bindings = new[]
        {
            new PtcBindingNamespace("tools", new Dictionary<string, PtcBindingFunction>(StringComparer.Ordinal)
            {
                ["test"] = _ => Task.FromResult<JsonNode?>(JsonValue.Create(new string('x', 2000))),
            }),
        };

        var result = await runtime.RunAsync(runtime.Resolve(Request("call:tools:test:ping", bindings: bindings)))
            .WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(PtcFailureKind.Protocol, result.Error?.Kind);
        Assert.Contains("control output exceeds", result.Error?.Message);
    }

    [Theory]
    [InlineData("exit")]
    [InlineData("abort")]
    [InlineData("cleanup")]
    public async Task T2886DoesNotDispatchToExitedIdleProcessDuringHandling(string outcome)
    {
        var spawns = 0;
        var terminates = 0;
        var waits = 0;
        var runFrames = 0;
        // 对应上游 setImmediate：退出结论已写、空闲自动停机尚未启动时发起下一次求值。
        var exitObserved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exitGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gateExitFrames = false;
        var gatedYields = 0;
        var controller = new AbortController();
        var runtime = Host(
            childArgs: ["--stderr", "idle fatal diagnostic"],
            afterExitFrames: () =>
            {
                if (!Volatile.Read(ref gateExitFrames)) return Task.CompletedTask;
                // 第一次门控让路来自控制通道 IO 失败的 YieldThenAsync，第二次才是
                // ObserveExitAsync 写完 _exitOutcome 后的 YieldFramesAsync。
                if (Interlocked.Increment(ref gatedYields) >= 2) exitObserved.TrySetResult();
                return exitGate.Task;
            },
            spawn: options =>
            {
                Interlocked.Increment(ref spawns);
                var real = PtcOsProcess.Start(options);
                return new IdleExitProbeProcess(
                    real,
                    () => Interlocked.Increment(ref terminates),
                    () =>
                    {
                        var count = Interlocked.Increment(ref waits);
                        return outcome == "cleanup" && count == 1
                            ? Task.FromException(new IOException("exit cleanup failed"))
                            : real.WaitForExitAsync();
                    },
                    () => Interlocked.Increment(ref runFrames));
            });
        await using var _ = runtime;
        var owner = new object();

        try
        {
            var first = await runtime.RunAsync(runtime.Resolve(Request("value:ok;late-exit:9:50", owner)))
                .WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Null(first.Error);
            Volatile.Write(ref gateExitFrames, true);
            await exitObserved.Task.WaitAsync(TimeSpan.FromSeconds(10));
            if (outcome == "abort") controller.Abort("caller canceled");

            var result = await runtime.RunAsync(runtime.Resolve(Request("2", owner, signal: controller.Signal)))
                .WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(
                result.Error?.Kind == (outcome == "abort" ? PtcFailureKind.Abort : PtcFailureKind.WorkerExit),
                $"outcome={outcome}, kind={result.Error?.Kind}, message={result.Error?.Message}");
            Assert.Contains(
                outcome == "abort" ? "execution canceled" :
                outcome == "cleanup" ? "exit cleanup failed" : "exited (9, signal null)",
                result.Error?.Message);
            Assert.Equal(1, spawns);
            Assert.Equal(1, runFrames);
            Assert.Equal(1, terminates);
            Assert.Equal(1, waits);
        }
        finally
        {
            exitGate.TrySetResult();
        }
    }

    [Theory]
    [InlineData("owner release")]
    [InlineData("provider unload")]
    public async Task T2887KeepsIdleCrashCleanupTrackedThrough(string action)
    {
        var spawns = 0;
        var waits = 0;
        var cleanupStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var owner = new object();
        var runtime = Host(
            childArgs: ["--stderr", "idle fatal diagnostic"],
            spawn: options =>
            {
                Interlocked.Increment(ref spawns);
                var real = PtcOsProcess.Start(options);
                return new GatedExitProcess(real, () =>
                {
                    var count = Interlocked.Increment(ref waits);
                    if (count == 1) cleanupStarted.TrySetResult();
                    return stopped.Task;
                });
            });
        await using var _ = runtime;

        var first = await runtime.RunAsync(runtime.Resolve(Request("value:ok;late-exit:9:50", owner)))
            .WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null(first.Error);
        await cleanupStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var disposed = false;
        Task? closing = null;
        try
        {
            // 空闲崩溃清理未收口时，新求值被拒绝且不重开进程。
            var rejected = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await runtime.RunAsync(runtime.Resolve(Request("2", owner))).WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Contains("cleanup is incomplete", rejected.Message);
            Assert.Equal(1, spawns);

            closing = (action == "owner release"
                ? Task.WhenAll(runtime.ReleaseAsync(owner), runtime.ReleaseAsync(owner))
                : runtime.DisposeAsync()).ContinueWith(task => disposed = true, TaskScheduler.Default);
            await Task.Delay(50);
            Assert.False(disposed);
            if (action == "owner release")
            {
                var rejectedAgain = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                    await runtime.RunAsync(runtime.Resolve(Request("3", owner))).WaitAsync(TimeSpan.FromSeconds(5)));
                Assert.Contains("cleanup is incomplete", rejectedAgain.Message);
            }
        }
        finally
        {
            stopped.TrySetResult();
        }

        if (closing is not null) await closing.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(disposed);
        Assert.Equal(1, waits);
    }

    [Theory]
    [InlineData("stream")]
    [InlineData("exit")]
    [InlineData("rejection")]
    public async Task T2888ReportsStreamErrorsAndProcessFailuresWithoutRetainingState(string action)
    {
        var spawns = 0;
        var runtime = Host(
            spawn: options =>
            {
                var count = Interlocked.Increment(ref spawns);
                var real = PtcOsProcess.Start(options);
                if (count != 1) return real;
                return action switch
                {
                    "stream" => new FaultInjectProcess(
                        real,
                        stderr: new FaultingStream(real.Stderr!, "pipe failed")),
                    "rejection" => new FaultInjectProcess(real, done: FaultAfterDelayAsync),
                    _ => real,
                };
            });
        await using var _ = runtime;
        var owner = new object();

        var program = action == "exit" ? "set:a=1;sleep:30;exit:7" : "set:a=1;log:first;value:42";
        var result = await runtime.RunAsync(runtime.Resolve(Request(program, owner)))
            .WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(PtcFailureKind.WorkerExit, result.Error?.Kind);
        Assert.Empty(result.Logs);
        Assert.Contains(
            action == "stream" ? "pipe failed" :
            action == "exit" ? "exited (7, signal null)" : "process failed",
            result.Error?.Message);
        Assert.Contains("retained variables were cleared", result.Error?.Message);
        Assert.Equal(1, spawns);

        var next = await runtime.RunAsync(runtime.Resolve(Request("get:a", owner)))
            .WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null(next.Error);
        Assert.Equal("absent", next.Value?.GetValue<string>());
        Assert.Equal(2, spawns);
    }

    private static async Task FaultAfterDelayAsync()
    {
        await Task.Delay(150).ConfigureAwait(false);
        throw new IOException("process failed");
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(20);
        }

        Assert.True(condition());
    }

    private static PtcPersistentRuntime Host(
        string[]? childArgs = null,
        IPtcPolicyProcesses? processes = null,
        IReadOnlyDictionary<string, string?>? ambient = null,
        PtcNodeConfig? config = null,
        Func<IReadOnlyList<string>, SandboxExecutionPolicy, CancellationToken, Task<PtcConfinedArgv>>? confine = null,
        bool noConfine = false,
        Func<Task>? afterExitFrames = null,
        Action<string>? warn = null,
        Func<PtcOsProcessOptions, IPtcHostProcess>? spawn = null,
        int maxOutputBytes = 4096,
        int maxMessageBytes = 1024 * 1024)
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
                AfterExitFrames: afterExitFrames,
                Warn: warn),
            processes ?? new NoWaitProcesses(),
            Cwd,
            config ?? new PtcNodeConfig
            {
                ExecutionMode = PtcExecutionMode.PersistentInMemory,
                MaxOutputBytes = maxOutputBytes,
                MaxMessageBytes = maxMessageBytes,
                MaxPendingCalls = 8,
                GraceMs = 200,
                TimeoutMs = 5_000,
                MaxTimeoutMs = 60_000,
            },
            SandboxMode.ReadOnly,
            spawn: spawn);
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

    private sealed class DestroyedStream(IManagedRawOutputStream inner) : IManagedRawOutputStream
    {
        // 对应上游 h.stdout.destroy()：流在未读到 end 时被销毁，排空必须判 false。
        public bool ReadableEnded => false;

        public bool Destroyed => true;

        public event Action? End
        {
            add => inner.End += value;
            remove => inner.End -= value;
        }

        public event Action? Close
        {
            add => inner.Close += value;
            remove => inner.Close -= value;
        }

        public event Action<Exception>? Error
        {
            add => inner.Error += value;
            remove => inner.Error -= value;
        }

        public void Resume() => inner.Resume();

        public void Destroy() => inner.Destroy();

        public void Dispose() => inner.Dispose();
    }

    private sealed class DrainFaultProcess(IPtcHostProcess inner, IManagedRawOutputStream stdout)
        : IPtcHostProcess, IDisposable
    {
        public IJsonChannelTransport Control => inner.Control!;

        public IManagedRawOutputStream? Stdout => stdout;

        public IManagedRawOutputStream? Stderr => inner.Stderr;

        public int? ExitCode => inner.ExitCode;

        public Task Done => inner.Done;

        public event Action<byte[]>? StdoutData
        {
            add => inner.StdoutData += value;
            remove => inner.StdoutData -= value;
        }

        public event Action<byte[]>? StderrData
        {
            add => inner.StderrData += value;
            remove => inner.StderrData -= value;
        }

        public void Terminate() => inner.Terminate();

        public Task WaitForExitAsync() => inner.WaitForExitAsync();

        public void Dispose() => (inner as IDisposable)?.Dispose();
    }

    private sealed class FailingExitProcess(IPtcHostProcess inner, Func<Task> waitForExit)
        : IPtcHostProcess, IDisposable
    {
        public IJsonChannelTransport Control => inner.Control!;

        public IManagedRawOutputStream? Stdout => inner.Stdout;

        public IManagedRawOutputStream? Stderr => inner.Stderr;

        public int? ExitCode => inner.ExitCode;

        public Task Done => inner.Done;

        public event Action<byte[]>? StdoutData
        {
            add => inner.StdoutData += value;
            remove => inner.StdoutData -= value;
        }

        public event Action<byte[]>? StderrData
        {
            add => inner.StderrData += value;
            remove => inner.StderrData -= value;
        }

        public void Terminate() => inner.Terminate();

        public Task WaitForExitAsync() => waitForExit();

        public void Dispose() => (inner as IDisposable)?.Dispose();
    }

    private sealed class IdleExitProbeProcess(
        IPtcHostProcess inner,
        Action onTerminate,
        Func<Task> waitForExit,
        Action onRunFrame) : IPtcHostProcess, IDisposable
    {
        public IJsonChannelTransport Control { get; } = new CountingTransport(inner.Control!, onRunFrame);

        public IManagedRawOutputStream? Stdout => inner.Stdout;

        public IManagedRawOutputStream? Stderr => inner.Stderr;

        public int? ExitCode => inner.ExitCode;

        public Task Done => inner.Done;

        public event Action<byte[]>? StdoutData
        {
            add => inner.StdoutData += value;
            remove => inner.StdoutData -= value;
        }

        public event Action<byte[]>? StderrData
        {
            add => inner.StderrData += value;
            remove => inner.StderrData -= value;
        }

        public void Terminate()
        {
            onTerminate();
            inner.Terminate();
        }

        public Task WaitForExitAsync() => waitForExit();

        public void Dispose() => (inner as IDisposable)?.Dispose();
    }

    private sealed class CountingTransport(IJsonChannelTransport inner, Action onRunFrame) : IJsonChannelTransport
    {
        public void Attach(IJsonChannelSink sink) => inner.Attach(sink);

        public void Detach() => inner.Detach();

        public Task WriteAsync(ReadOnlyMemory<byte> frame)
        {
            var body = frame.Span.Length >= 4 ? frame.Span[4..] : ReadOnlySpan<byte>.Empty;
            if (body.IndexOf("\"type\":\"run\""u8) >= 0) onRunFrame();
            return inner.WriteAsync(frame);
        }

        public void Destroy() => inner.Destroy();
    }

    private sealed class GatedExitProcess(IPtcHostProcess inner, Func<Task> waitForExit)
        : IPtcHostProcess, IDisposable
    {
        public IJsonChannelTransport Control => inner.Control!;

        public IManagedRawOutputStream? Stdout => inner.Stdout;

        public IManagedRawOutputStream? Stderr => inner.Stderr;

        public int? ExitCode => inner.ExitCode;

        public Task Done => inner.Done;

        public event Action<byte[]>? StdoutData
        {
            add => inner.StdoutData += value;
            remove => inner.StdoutData -= value;
        }

        public event Action<byte[]>? StderrData
        {
            add => inner.StderrData += value;
            remove => inner.StderrData -= value;
        }

        public void Terminate() => inner.Terminate();

        public Task WaitForExitAsync() => waitForExit();

        public void Dispose() => (inner as IDisposable)?.Dispose();
    }

    private sealed class FaultInjectProcess(
        IPtcHostProcess inner,
        IManagedRawOutputStream? stderr = null,
        Func<Task>? done = null) : IPtcHostProcess, IDisposable
    {
        public IJsonChannelTransport Control => inner.Control!;

        public IManagedRawOutputStream? Stdout => inner.Stdout;

        public IManagedRawOutputStream? Stderr => stderr ?? inner.Stderr;

        public int? ExitCode => inner.ExitCode;

        public Task Done => done is null ? inner.Done : done();

        public event Action<byte[]>? StdoutData
        {
            add => inner.StdoutData += value;
            remove => inner.StdoutData -= value;
        }

        public event Action<byte[]>? StderrData
        {
            add => inner.StderrData += value;
            remove => inner.StderrData -= value;
        }

        public void Terminate() => inner.Terminate();

        public Task WaitForExitAsync() => inner.WaitForExitAsync();

        public void Dispose() => (inner as IDisposable)?.Dispose();
    }

    private sealed class FaultingStream : IManagedRawOutputStream
    {
        private readonly IManagedRawOutputStream _inner;
        private event Action<Exception>? _error;

        public FaultingStream(IManagedRawOutputStream inner, string message)
        {
            _inner = inner;
            _ = Task.Delay(150).ContinueWith(
                _ => _error?.Invoke(new IOException(message)),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        public bool ReadableEnded => _inner.ReadableEnded;

        public bool Destroyed => _inner.Destroyed;

        public event Action? End
        {
            add => _inner.End += value;
            remove => _inner.End -= value;
        }

        public event Action? Close
        {
            add => _inner.Close += value;
            remove => _inner.Close -= value;
        }

        public event Action<Exception>? Error
        {
            add => _error += value;
            remove => _error -= value;
        }

        public void Resume() => _inner.Resume();

        public void Destroy() => _inner.Destroy();

        public void Dispose() => _inner.Dispose();
    }
}
