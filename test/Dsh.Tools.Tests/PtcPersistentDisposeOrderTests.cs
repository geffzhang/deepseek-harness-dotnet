namespace Dsh.Tools.Tests;

using Dsh.Cordis;
using Dsh.Ptc.Runtime;
using Dsh.Sandbox;
using Dsh.Session;

/// <summary>
/// 持久运行时卸载顺序判据（§1154，上游
/// <c>ptc-runtime-node/tests/persistent-host.spec.ts:426</c>「waits for another
/// environment to stop before reporting a failed cleanup」）：一个内核的清理失败
/// 必须等所有其余内核都停机后才由卸载抛出，期间不得提前完成或告警，也不得为被
/// 取消的待启动环境再启动进程。
/// </summary>
public sealed class PtcPersistentDisposeOrderTests
{
    private static readonly string Cwd = Path.GetFullPath(".");
    private static readonly string Child = PtcOsProcessTests.ChildExecutable;

    [Fact]
    public async Task T2902WaitsForAnotherEnvironmentToStopBeforeReportingFailedCleanup()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var closingReachedSecond = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resolves = 0;
        var spawns = 0;
        var warnings = new System.Collections.Concurrent.ConcurrentQueue<string>();

        var runtime = PtcPersistentRuntime.CreateHosted(
            new Context(),
            new PtcHostRuntimeOptions(
                new PtcLaunchConfig.NodeScript(Child, Child),
                false,
                Child,
                new IdentityMapper(),
                async (_, cancellationToken) =>
                {
                    if (Interlocked.Increment(ref resolves) == 1) return Child;
                    // 对齐上游 mockImplementationOnce：忽略中止信号，只由显式放行收口；
                    // 但用同一令牌观测卸载是否已触及第二个内核（StopAsync 的 controller.Abort）。
                    using var closingRegistration = cancellationToken.Register(
                        () => closingReachedSecond.TrySetResult());
                    entered.TrySetResult();
                    await release.Task.ConfigureAwait(false);
                    return Child;
                },
                (_, _, _) => Task.FromResult(new PtcConfinedArgv(
                    [Child, "--persistent"], SandboxEnforcement.Partial, [], [])),
                new Dictionary<string, string?>(StringComparer.Ordinal),
                Warn: warnings.Enqueue),
            new NoWaitProcesses(),
            Cwd,
            new PtcNodeConfig
            {
                ExecutionMode = PtcExecutionMode.PersistentInMemory,
                MaxOutputBytes = 4096,
                MaxMessageBytes = 1024 * 1024,
                MaxPendingCalls = 8,
                GraceMs = 200,
                TimeoutMs = 5_000,
                MaxTimeoutMs = 60_000,
            },
            SandboxMode.ReadOnly,
            spawn: options =>
            {
                Interlocked.Increment(ref spawns);
                var real = PtcOsProcess.Start(options);
                return spawns == 1
                    ? new FailingExitProcess(real, () => Task.FromException(
                        new IOException("first environment cleanup failed")))
                    : real;
            });

        var first = await runtime.RunAsync(runtime.Resolve(Request("value:ok", new object())))
            .WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null(first.Error);
        Assert.Equal(1, spawns);

        // 第二个归属者停在可执行解析中（尚未 spawn），同时触发卸载：
        // 第一个内核的清理失败不得在第二个环境停机前完成或告警。
        var pending = runtime.RunAsync(runtime.Resolve(Request("value:second", new object())));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var closing = runtime.DisposeAsync();
        await closingReachedSecond.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(closing.IsCompleted, $"status={closing.Status} resolves={resolves} spawns={spawns} error={closing.Exception?.InnerException?.Message}");
        Assert.Empty(warnings);

        release.TrySetResult();
        var failure = await Assert.ThrowsAsync<IOException>(() => closing.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal("first environment cleanup failed", failure.Message);
        Assert.Empty(warnings);

        var aborted = await pending.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(aborted.Error?.Kind == PtcFailureKind.Abort,
            $"kind={aborted.Error?.Kind} value={aborted.Value} error={aborted.Error?.Message} spawns={spawns} resolves={resolves} warnings={string.Join("|", warnings)}");
        Assert.Equal(1, spawns);
        Assert.Equal(2, resolves);
    }

    private static PtcRunRequest Request(string program, object? owner = null) =>
        new(
            program,
            [],
            owner,
            null,
            default,
            new SandboxExecutionPolicy(SandboxMode.ReadOnly, Cwd),
            null);

    private sealed class IdentityMapper : IProcessPathMapper
    {
        public string? ProcessPathFromHostPath(string hostPath) => hostPath;
    }

    private sealed class NoWaitProcesses : IPtcPolicyProcesses
    {
        public Action Register(SandboxExecutionPolicy policy, Func<Task> release) => () => { };

        public Task WaitAsync(SessionId? sessionId) => Task.CompletedTask;
    }

    private sealed class FailingExitProcess(IPtcHostProcess inner, Func<Task> waitForExit)
        : IPtcHostProcess, IDisposable
    {
        public IJsonChannelTransport? Control => inner.Control;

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
}
