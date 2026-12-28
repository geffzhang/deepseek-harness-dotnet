namespace Dsh.Tools.Tests;

using System.Text.Json.Nodes;

using Dsh.Cordis;
using Dsh.Cosmokit;
using Dsh.Infra;
using Dsh.Ptc.Runtime;
using Dsh.Sandbox;
using Dsh.Sandbox.Policy;
using Dsh.Session;
using Dsh.Session.Projection;

/// <summary>
/// §1144 持久运行策略准入门与绑定调用上下文保持判据（上游
/// <c>ptc-runtime-node/src/index.ts</c> 的 <c>run</c> 前门与
/// <c>tests/persistent-sandbox.spec.ts</c>）：先登记再等旧策略进程收口、等待期间策略切换中止且不启动进程、
/// 临时扩权与常设状态分离、同步策略变更取消在飞求值、以及复用 REPL 中绑定的
/// <see cref="AsyncLocal{T}"/> 上下文保持。
/// </summary>
public sealed class PtcPersistentPolicyAdmissionTests
{
    private static readonly string Cwd = Path.GetFullPath(".");
    private static readonly string Child = PtcOsProcessTests.ChildExecutable;

    [Fact]
    public async Task T2863PolicyReleaseAbortsActivePersistentRunAndUnregistersAdmission()
    {
        var processes = new FakeProcesses();
        var factory = new FakeKernelFactory();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        AbortSignal? admittedSignal = null;
        factory.OnRun = async (_, spec) =>
        {
            admittedSignal = spec.Request.Signal;
            entered.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, spec.Request.Signal!.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 上游执行体在 abort 时结算结果，不把取消当异常抛出。
            }

            return new PtcRunResult([], Error: new PtcRunFailure(PtcFailureKind.Abort, "execution canceled"));
        };
        var runtime = Host(processes, factory);
        await using var _ = runtime;
        var owner = new object();
        var policy = Policy(SandboxMode.ReadOnly, new SessionId("s-active"));

        var run = runtime.RunAsync(runtime.Resolve(Request("await tools.ready({})", owner, policy)));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Single(processes.Registrations);
        Assert.Same(policy, processes.Registrations[0].Policy);

        var release = processes.Registrations[0].Release();
        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        await release.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(PtcFailureKind.Abort, result.Error?.Kind);
        Assert.Contains("sandbox mode changed", admittedSignal?.Reason?.ToString());
        Assert.True(processes.Unregistered);
        Assert.Single(factory.Kernels);
    }

    [Fact]
    public async Task T2864WaitsForInvalidatedPolicyProcessesBeforeCreatingKernel()
    {
        var waitGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var processes = new FakeProcesses { WaitGate = waitGate.Task };
        var factory = new FakeKernelFactory();
        var runtime = Host(processes, factory);
        await using var _ = runtime;
        var owner = new object();
        var session = new SessionId("s-wait");

        var run = runtime.RunAsync(runtime.Resolve(Request("1", owner, Policy(SandboxMode.ReadOnly, session))));
        await processes.WaitEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Single(processes.Registrations);
        Assert.Empty(factory.Kernels);
        Assert.Equal(session, processes.LastWaited);

        waitGate.SetResult();
        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Null(result.Error);
        Assert.Single(factory.Kernels);
        Assert.True(processes.Unregistered);
    }

    [Fact]
    public async Task T2865PolicyChangeDuringWaitAbortsWithoutSpawningAnyProcess()
    {
        var waitGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var processes = new FakeProcesses { WaitGate = waitGate.Task };
        var spawns = 0;
        var runtime = RealHost(processes, options =>
        {
            Interlocked.Increment(ref spawns);
            return PtcOsProcess.Start(options);
        });
        await using var _ = runtime;
        var owner = new object();
        var policy = Policy(SandboxMode.ReadOnly, new SessionId("s-switch"));

        var run = runtime.RunAsync(runtime.Resolve(Request("value:ok", owner, policy)));
        await processes.WaitEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var release = processes.Registrations[0].Release();
        waitGate.SetResult();

        var result = await run.WaitAsync(TimeSpan.FromSeconds(10));
        await release.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(PtcFailureKind.Abort, result.Error?.Kind);
        Assert.Equal(0, spawns);
        Assert.True(processes.Unregistered);
    }

    [Fact]
    public async Task T2866DisposalDuringPolicyWaitRejectsAdmissionWithoutCreatingKernel()
    {
        var waitGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var processes = new FakeProcesses { WaitGate = waitGate.Task };
        var factory = new FakeKernelFactory();
        var runtime = Host(processes, factory);

        var run = runtime.RunAsync(runtime.Resolve(Request("1", Policy(SandboxMode.ReadOnly, new SessionId("s-dispose")))));
        await processes.WaitEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await runtime.DisposeAsync();
        waitGate.SetResult();

        await Assert.ThrowsAsync<InvalidOperationException>(() => run.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Empty(factory.Kernels);
        Assert.True(processes.Unregistered);
    }

    [Fact]
    public async Task T2867OneShotWiderPolicyUsesSeparateKernelAndLeavesStandingStateUntouched()
    {
        var processes = new FakeProcesses();
        var factory = new FakeKernelFactory();
        var runtime = Host(processes, factory);
        await using var _ = runtime;
        var owner = new object();
        var standing = Policy(SandboxMode.ReadOnly, new SessionId("s-standing"));

        var first = await runtime.RunAsync(runtime.Resolve(Request("const retained = 7;", owner, standing)))
            .WaitAsync(TimeSpan.FromSeconds(5));
        var temporary = await runtime.RunAsync(runtime.Resolve(Request(
            "const temporary = 9;", policy: standing with { Mode = SandboxMode.DangerFullAccess })))
            .WaitAsync(TimeSpan.FromSeconds(5));
        var after = await runtime.RunAsync(runtime.Resolve(Request("({ retained, temporary: typeof temporary })", owner, standing)))
            .WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Null(first.Error);
        Assert.Null(temporary.Error);
        Assert.Null(after.Error);
        Assert.Equal(2, factory.Kernels.Count);
        Assert.Equal(["const retained = 7;", "({ retained, temporary: typeof temporary })"], factory.Kernels[0].Codes);
        Assert.Equal(["const temporary = 9;"], factory.Kernels[1].Codes);
        Assert.Equal(
            [SandboxMode.ReadOnly, SandboxMode.DangerFullAccess, SandboxMode.ReadOnly],
            processes.Registrations.Select(static entry => entry.Policy.Mode));
        Assert.Equal(3, processes.UnregisterCount);
    }

    [Fact]
    public async Task T2868BindingCallbacksPreserveCallerAsyncLocalAcrossReusedPersistentEvaluations()
    {
        var local = new AsyncLocal<string>();
        var bindings = new[]
        {
            new PtcBindingNamespace("tools", new Dictionary<string, PtcBindingFunction>(StringComparer.Ordinal)
            {
                ["current"] = _ => Task.FromResult<JsonNode?>(JsonValue.Create(local.Value ?? "none")),
            }),
        };
        var runtime = RealHost(new NoWaitProcesses());
        await using var _ = runtime;
        var owner = new object();

        local.Value = "first";
        var first = await runtime.RunAsync(runtime.Resolve(Request("call:tools:current:x", owner, bindings: bindings)))
            .WaitAsync(TimeSpan.FromSeconds(10));
        local.Value = "second";
        var second = await runtime.RunAsync(runtime.Resolve(Request("call:tools:current:x", owner, bindings: bindings)))
            .WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Null(first.Error);
        Assert.Null(second.Error);
        Assert.Contains("first", first.Value?.GetValue<string>());
        Assert.DoesNotContain("second", first.Value?.GetValue<string>());
        Assert.Contains("second", second.Value?.GetValue<string>());
        Assert.DoesNotContain("first", second.Value?.GetValue<string>());
    }

    [Fact]
    public async Task T2869RealPolicyProcessesSetSandboxModeCancelsActivePersistentRun()
    {
        var ctx = new Context();
        await ctx.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();
        await ctx.Plugin(SandboxPolicyService.Plugin, new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["mode"] = SandboxModes.ToWire(SandboxMode.WorkspaceWrite),
            ["workspaceRoot"] = Cwd,
        }).AwaitAsync();
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
        try
        {
            var store = ctx.Get<SessionStore>(SessionStore.ServiceName);
            Assert.NotNull(store);
            var session = store.Create(id: new SessionId("persistent-active-policy"));
            var policy = new SandboxExecutionPolicy(SandboxMode.WorkspaceWrite, Cwd, session.Id);
            var processes = new PolicyProcessesAdapter(new PolicyProcesses(ctx));
            var spawned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var runtime = RealHost(ctx, processes, options =>
            {
                var process = PtcOsProcess.Start(options);
                spawned.TrySetResult();
                return process;
            });
            await using var __ = runtime;
            var resolver = ctx.Get<SandboxPolicyService>(SandboxPolicyService.ServiceName);
            Assert.NotNull(resolver);
            var owner = new object();

            var run = runtime.RunAsync(runtime.Resolve(Request("sleep:5000", owner, policy)));
            await spawned.Task.WaitAsync(TimeSpan.FromSeconds(10));
            SandboxPolicyService.SetSandboxMode(session, SandboxMode.ReadOnly);

            var result = await run.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(PtcFailureKind.Abort, result.Error?.Kind);
            Assert.Equal(SandboxMode.ReadOnly, resolver.Resolve(new SandboxPolicyRequest(session)).Mode);
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Theory]
    [InlineData(PtcExecutionMode.PerCall)]
    [InlineData(PtcExecutionMode.PersistentInMemory)]
    public async Task T2955CanceledCallStaysAbortedWhenPolicyChangesBackDuringEarlierCleanup(PtcExecutionMode mode)
    {
        // 上游 persistent-host.spec.ts:145：旧策略清理未收口期间策略切回再切，两个调用都 abort 且不额外启动进程。
        var (ctx, _, session, _) = await AdmissionContextAsync(new SessionId("s-cleanup-back-" + mode));
        try
        {
            var gate = new AdmissionGate();
            var processes = new GatedProcesses(new PolicyProcesses(ctx), gate);
            var runtime = GatedRuntime(ctx, mode, processes, gate);
            try
            {
                var first = runtime.RunAsync(runtime.Resolve(Request(
                    "await tools.ready({})", new object(), Policy(SandboxMode.WorkspaceWrite, session.Id))));
                await gate.Spawned.Task.WaitAsync(TimeSpan.FromSeconds(5));

                SandboxPolicyService.SetSandboxMode(session, SandboxMode.ReadOnly);
                await gate.ReleaseEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

                var waiting = runtime.RunAsync(runtime.Resolve(Request(
                    "42", new object(), Policy(SandboxMode.ReadOnly, session.Id))));
                SandboxPolicyService.SetSandboxMode(session, SandboxMode.DangerFullAccess);
                SandboxPolicyService.SetSandboxMode(session, SandboxMode.ReadOnly);
                Assert.Equal(1, gate.Executions);

                gate.CleanupGate.SetResult();
                Assert.Equal(PtcFailureKind.Abort, (await first.WaitAsync(TimeSpan.FromSeconds(5))).Error?.Kind);
                Assert.Equal(PtcFailureKind.Abort, (await waiting.WaitAsync(TimeSpan.FromSeconds(5))).Error?.Kind);
                Assert.Equal(1, gate.Executions);
            }
            finally
            {
                gate.CleanupGate.TrySetResult();
                await DisposeRuntimeAsync(runtime);
            }
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Theory]
    [InlineData(PtcExecutionMode.PerCall)]
    [InlineData(PtcExecutionMode.PersistentInMemory)]
    public async Task T2956ProviderUnloadDuringEarlierCleanupRejectsRetainedCall(PtcExecutionMode mode)
    {
        // 上游 persistent-host.spec.ts:177：provider 在旧策略清理期间卸载，等候准入的归属者调用被拒绝且不额外启动进程。
        var (ctx, _, session, _) = await AdmissionContextAsync(new SessionId("s-unload-cleanup-" + mode));
        try
        {
            var gate = new AdmissionGate();
            var processes = new GatedProcesses(new PolicyProcesses(ctx), gate);
            var runtime = GatedRuntime(ctx, mode, processes, gate);
            try
            {
                var first = runtime.RunAsync(runtime.Resolve(Request(
                    "await tools.ready({})", new object(), Policy(SandboxMode.WorkspaceWrite, session.Id))));
                await gate.Spawned.Task.WaitAsync(TimeSpan.FromSeconds(5));

                SandboxPolicyService.SetSandboxMode(session, SandboxMode.ReadOnly);
                await gate.ReleaseEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

                var pending = runtime.RunAsync(runtime.Resolve(Request(
                    "42", new object(), Policy(SandboxMode.ReadOnly, session.Id))));
                var closing = DisposeRuntimeAsync(runtime);

                gate.CleanupGate.SetResult();
                Assert.Equal(PtcFailureKind.Abort, (await first.WaitAsync(TimeSpan.FromSeconds(5))).Error?.Kind);
                var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => pending.WaitAsync(TimeSpan.FromSeconds(5)));
                Assert.Contains("run after disposal", thrown.Message);
                await closing.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal(1, gate.Executions);
            }
            finally
            {
                gate.CleanupGate.TrySetResult();
                await DisposeRuntimeAsync(runtime);
            }
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Theory]
    [InlineData(PtcExecutionMode.PerCall)]
    [InlineData(PtcExecutionMode.PersistentInMemory)]
    public async Task T2957RealPolicyChangeCancelsActiveExecutionInBothModes(PtcExecutionMode mode)
    {
        // 上游 persistent-sandbox.spec.ts:141：同步策略切换后取消在飞执行（per-call 与 persistent-in-memory）。
        var (ctx, _, session, resolver) = await AdmissionContextAsync(new SessionId("s-active-" + mode));
        try
        {
            var gate = new AdmissionGate { HonorAbortDuringCleanup = true };
            var processes = new GatedProcesses(new PolicyProcesses(ctx), gate);
            var runtime = GatedRuntime(ctx, mode, processes, gate);
            try
            {
                var standing = new SandboxExecutionPolicy(SandboxMode.WorkspaceWrite, Cwd, session.Id);
                var pending = runtime.RunAsync(runtime.Resolve(Request("await tools.ready({})", new object(), standing)));
                await gate.Spawned.Task.WaitAsync(TimeSpan.FromSeconds(5));

                SandboxPolicyService.SetSandboxMode(session, SandboxMode.ReadOnly);
                Assert.Equal(SandboxMode.ReadOnly, resolver.Resolve(new SandboxPolicyRequest(session)).Mode);
                Assert.Equal(PtcFailureKind.Abort, (await pending.WaitAsync(TimeSpan.FromSeconds(5))).Error?.Kind);
                Assert.Equal(1, gate.Executions);
            }
            finally
            {
                gate.CleanupGate.TrySetResult();
                await DisposeRuntimeAsync(runtime);
            }
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Theory]
    [InlineData(PtcExecutionMode.PerCall)]
    [InlineData(PtcExecutionMode.PersistentInMemory)]
    public async Task T2958RealPolicyChangeBeforeLaunchAbortsWithoutSpawning(PtcExecutionMode mode)
    {
        // 上游 persistent-host.spec.ts:97：进程启动前会话策略变更取消调用且不启动进程。
        var (ctx, _, session, resolver) = await AdmissionContextAsync(new SessionId("s-before-launch-" + mode));
        try
        {
            var gate = new AdmissionGate { WaitForBeforeSpawn = true };
            var processes = new GatedProcesses(new PolicyProcesses(ctx), gate);
            var runtime = GatedRuntime(ctx, mode, processes, gate);
            try
            {
                var pending = runtime.RunAsync(runtime.Resolve(Request(
                    "return 1", new object(), Policy(SandboxMode.DangerFullAccess, session.Id))));
                SandboxPolicyService.SetSandboxMode(session, SandboxMode.ReadOnly);
                gate.BeforeSpawn.SetResult();

                Assert.Equal(SandboxMode.ReadOnly, resolver.Resolve(new SandboxPolicyRequest(session)).Mode);
                Assert.Equal(PtcFailureKind.Abort, (await pending.WaitAsync(TimeSpan.FromSeconds(5))).Error?.Kind);
                Assert.Equal(0, gate.Executions);
            }
            finally
            {
                gate.BeforeSpawn.TrySetResult();
                gate.CleanupGate.TrySetResult();
                await DisposeRuntimeAsync(runtime);
            }
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Theory]
    [InlineData(PtcExecutionMode.PerCall)]
    [InlineData(PtcExecutionMode.PersistentInMemory)]
    public async Task T2959ApprovedWiderPolicySurvivesUnchangedStandingMode(PtcExecutionMode mode)
    {
        // 上游 persistent-host.spec.ts:123：常设模式不变时保留已批准的临时扩权调用。
        var (ctx, _, session, resolver) = await AdmissionContextAsync(new SessionId("s-wider-" + mode));
        try
        {
            SandboxPolicyService.SetSandboxMode(session, SandboxMode.ReadOnly);
            var gate = new AdmissionGate { CompleteImmediately = true };
            var processes = new GatedProcesses(new PolicyProcesses(ctx), gate);
            var runtime = GatedRuntime(ctx, mode, processes, gate);
            try
            {
                var pending = runtime.RunAsync(runtime.Resolve(Request(
                    "return 1", new object(), Policy(SandboxMode.DangerFullAccess, session.Id))));
                await gate.Spawned.Task.WaitAsync(TimeSpan.FromSeconds(5));

                SandboxPolicyService.SetSandboxMode(session, SandboxMode.ReadOnly);
                gate.Proceed.SetResult();

                var result = await pending.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Null(result.Error);
                Assert.Equal(1, result.Value?.GetValue<int>());
                Assert.Equal(1, gate.Executions);
                Assert.False(gate.ReleaseEntered.Task.IsCompleted);
                Assert.Equal(SandboxMode.ReadOnly, resolver.Resolve(new SandboxPolicyRequest(session)).Mode);
            }
            finally
            {
                gate.Proceed.TrySetResult();
                await DisposeRuntimeAsync(runtime);
            }
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    private static async Task<(Context Ctx, SessionStore Store, Session Session, SandboxPolicyService Resolver)> AdmissionContextAsync(SessionId id)
    {
        var ctx = new Context();
        await ctx.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();
        await ctx.Plugin(SandboxPolicyService.Plugin, new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["mode"] = SandboxModes.ToWire(SandboxMode.WorkspaceWrite),
            ["workspaceRoot"] = Cwd,
        }).AwaitAsync();
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
        var store = ctx.Get<SessionStore>(SessionStore.ServiceName);
        var resolver = ctx.Get<SandboxPolicyService>(SandboxPolicyService.ServiceName);
        Assert.NotNull(store);
        Assert.NotNull(resolver);
        return (ctx, store, store.Create(id: id), resolver);
    }

    private static PtcRuntime GatedRuntime(Context ctx, PtcExecutionMode mode, IPtcPolicyProcesses processes, AdmissionGate gate) =>
        mode == PtcExecutionMode.PerCall
            ? new NodePtcRuntime(ctx, new NodePtcRuntimeOptions(
                new PtcNodeConfig { ExecutionMode = PtcExecutionMode.PerCall },
                new PtcLaunchConfig.Embedded("ptc-gated-host"),
                SandboxMode.DangerFullAccess,
                Cwd,
                processes,
                new GatedExecutor(gate)))
            : new PtcPersistentRuntime(ctx, new PtcPersistentRuntimeOptions(
                new PtcNodeConfig { ExecutionMode = PtcExecutionMode.PersistentInMemory },
                SandboxMode.DangerFullAccess,
                Cwd,
                processes,
                new GatedKernelFactory(gate)));

    private static Task DisposeRuntimeAsync(PtcRuntime runtime) =>
        runtime is NodePtcRuntime perCall ? perCall.DisposeAsync() : ((PtcPersistentRuntime)runtime).DisposeAsync();

    private static PtcPersistentRuntime Host(IPtcPolicyProcesses processes, FakeKernelFactory factory) =>
        new(new Context(), new PtcPersistentRuntimeOptions(
            new PtcNodeConfig { ExecutionMode = PtcExecutionMode.PersistentInMemory },
            SandboxMode.DangerFullAccess,
            Cwd,
            processes,
            factory));

    private static PtcPersistentRuntime RealHost(
        IPtcPolicyProcesses processes,
        Func<PtcOsProcessOptions, IPtcHostProcess>? spawn = null) =>
        RealHost(new Context(), processes, spawn);

    private static PtcPersistentRuntime RealHost(
        Context ctx,
        IPtcPolicyProcesses processes,
        Func<PtcOsProcessOptions, IPtcHostProcess>? spawn) =>
        PtcPersistentRuntime.CreateHosted(
            ctx,
            new PtcHostRuntimeOptions(
                new PtcLaunchConfig.NodeScript(Child, Child),
                false,
                Child,
                new IdentityMapper(),
                (name, _) => Task.FromResult(name),
                (_, _, _) => Task.FromResult(new PtcConfinedArgv([Child, "--persistent"], SandboxEnforcement.Partial, [], []))),
            processes,
            Cwd,
            new PtcNodeConfig
            {
                ExecutionMode = PtcExecutionMode.PersistentInMemory,
                MaxOutputBytes = 4096,
                MaxMessageBytes = 1024 * 1024,
                MaxPendingCalls = 8,
                GraceMs = 200,
                TimeoutMs = 10_000,
                MaxTimeoutMs = 60_000,
            },
            SandboxMode.ReadOnly,
            spawn: spawn);

    private static PtcRunRequest Request(
        string program,
        object? owner = null,
        SandboxExecutionPolicy? policy = null,
        IReadOnlyList<PtcBindingNamespace>? bindings = null) =>
        new(program, bindings ?? [], owner, null, default, policy ?? Policy());

    private static SandboxExecutionPolicy Policy(
        SandboxMode mode = SandboxMode.ReadOnly,
        SessionId? session = null) =>
        new(mode, Cwd, session);

    private sealed class IdentityMapper : IProcessPathMapper
    {
        public string? ProcessPathFromHostPath(string hostPath) => hostPath;
    }

    private sealed class FakeKernelFactory : IPtcPersistentKernelFactory
    {
        public List<FakeKernel> Kernels { get; } = [];

        public Func<FakeKernel, PtcRunSpec, Task<PtcRunResult>>? OnRun { get; set; }

        public IPtcPersistentKernel Create(
            PtcRunSpec spec,
            SandboxExecutionPolicy policy,
            IPtcPolicyProcesses processes)
        {
            var kernel = new FakeKernel(policy, OnRun);
            Kernels.Add(kernel);
            return kernel;
        }
    }

    private sealed class FakeKernel(
        SandboxExecutionPolicy policy,
        Func<FakeKernel, PtcRunSpec, Task<PtcRunResult>>? onRun) : IPtcPersistentKernel
    {
        public SandboxExecutionPolicy Policy { get; } = policy;

        public bool Closed { get; private set; }

        public List<string> Codes { get; } = [];

        public void AssertIdle() { }

        public Task<PtcRunResult> RunAsync(
            PtcRunSpec spec,
            IReadOnlyDictionary<string, PtcBindingNamespace> bindings,
            string code)
        {
            Codes.Add(code);
            return onRun is null
                ? Task.FromResult(new PtcRunResult([], JsonValue.Create(1)))
                : onRun(this, spec);
        }

        public Task DisposeAsync()
        {
            Closed = true;
            return Task.CompletedTask;
        }
    }

    private sealed class PolicyProcessesAdapter(PolicyProcesses inner) : IPtcPolicyProcesses
    {
        public Action Register(SandboxExecutionPolicy policy, Func<Task> release) =>
            inner.Register(policy, release);

        public Task WaitAsync(SessionId? sessionId) => inner.WaitAsync(sessionId);
    }

    private sealed class NoWaitProcesses : IPtcPolicyProcesses
    {
        public Action Register(SandboxExecutionPolicy policy, Func<Task> release) => static () => { };

        public Task WaitAsync(SessionId? sessionId) => Task.CompletedTask;
    }

    private sealed class FakeProcesses : IPtcPolicyProcesses
    {
        private int _unregistered;

        public List<(SandboxExecutionPolicy Policy, Func<Task> Release)> Registrations { get; } = [];

        public SessionId? LastWaited { get; private set; }

        public Task? WaitGate { get; set; }

        public TaskCompletionSource WaitEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int UnregisterCount => Volatile.Read(ref _unregistered);

        public bool Unregistered => UnregisterCount > 0;

        public Action Register(SandboxExecutionPolicy policy, Func<Task> release)
        {
            Registrations.Add((policy, release));
            return () => Interlocked.Increment(ref _unregistered);
        }

        public async Task WaitAsync(SessionId? sessionId)
        {
            LastWaited = sessionId;
            WaitEntered.TrySetResult();
            if (WaitGate is { } gate) await gate.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
    }

    private sealed class AdmissionGate
    {
        private int _executions;

        public TaskCompletionSource Spawned { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource ReleaseEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource CleanupGate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Proceed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool CompleteImmediately { get; init; }

        public bool HonorAbortDuringCleanup { get; init; }

        public bool WaitForBeforeSpawn { get; init; }

        public TaskCompletionSource BeforeSpawn { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Executions => Volatile.Read(ref _executions);

        public async Task<PtcRunResult> EnterAsync(AbortSignal? signal)
        {
            if (WaitForBeforeSpawn) await BeforeSpawn.Task.ConfigureAwait(false);
            if (signal?.Token.IsCancellationRequested == true)
            {
                return new PtcRunResult([], Error: new PtcRunFailure(PtcFailureKind.Abort, "execution canceled"));
            }

            if (Interlocked.Increment(ref _executions) != 1)
            {
                return new PtcRunResult([], JsonValue.Create(42));
            }

            Spawned.TrySetResult();
            if (CompleteImmediately)
            {
                await Proceed.Task.ConfigureAwait(false);
                return signal?.Token.IsCancellationRequested == true
                    ? new PtcRunResult([], Error: new PtcRunFailure(PtcFailureKind.Abort, "execution canceled"))
                    : new PtcRunResult([], JsonValue.Create(1));
            }

            try
            {
                if (HonorAbortDuringCleanup && signal is { } active)
                {
                    var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    using var _ = active.Token.Register(() => canceled.TrySetResult());
                    await Task.WhenAny(CleanupGate.Task, canceled.Task).ConfigureAwait(false);
                }
                else
                {
                    await CleanupGate.Task.ConfigureAwait(false);
                }
            }
            catch (TaskCanceledException)
            {
                // 卸载时清理门可能被测试收口逻辑取消。
            }

            return new PtcRunResult([], Error: new PtcRunFailure(PtcFailureKind.Abort, "execution canceled"));
        }
    }

    private sealed class GatedProcesses(PolicyProcesses inner, AdmissionGate gate) : IPtcPolicyProcesses
    {
        public Action Register(SandboxExecutionPolicy policy, Func<Task> release) =>
            inner.Register(policy, async () =>
            {
                gate.ReleaseEntered.TrySetResult();
                await release().ConfigureAwait(false);
            });

        public Task WaitAsync(SessionId? sessionId) => inner.WaitAsync(sessionId);
    }

    private sealed class GatedExecutor(AdmissionGate gate) : IPtcProgramExecutor
    {
        public Task<PtcRunResult> ExecuteAsync(PtcHostExecutionOptions options) => gate.EnterAsync(options.Signal);
    }

    private sealed class GatedKernelFactory(AdmissionGate gate) : IPtcPersistentKernelFactory
    {
        public IPtcPersistentKernel Create(PtcRunSpec spec, SandboxExecutionPolicy policy, IPtcPolicyProcesses processes) =>
            new GatedKernel(gate, policy);
    }

    private sealed class GatedKernel(AdmissionGate gate, SandboxExecutionPolicy policy) : IPtcPersistentKernel
    {
        public SandboxExecutionPolicy Policy { get; } = policy;

        public bool Closed { get; private set; }

        public void AssertIdle() { }

        public Task<PtcRunResult> RunAsync(
            PtcRunSpec spec,
            IReadOnlyDictionary<string, PtcBindingNamespace> bindings,
            string code) => gate.EnterAsync(spec.Request.Signal);

        public Task DisposeAsync()
        {
            Closed = true;
            return Task.CompletedTask;
        }
    }
}
