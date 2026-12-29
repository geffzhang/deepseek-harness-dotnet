namespace Dsh.Tools.Tests;

using System.Text.Json.Nodes;

using Dsh.Cordis;
using Dsh.Cosmokit;
using Dsh.Ptc.Runtime;
using Dsh.Sandbox;
using Dsh.Session;

/// <summary>
/// 持久内存 REPL 外层生命周期与归属者门判据（§1140，上游 <c>persistent.spec.ts</c> 的
/// <c>InMemoryExecution</c> 面）：弱键归属者、保留/临时内核选择、并发与清理门、策略变更、
/// <c>release(owner)</c> 与卸载处置。
/// </summary>
public sealed class PtcPersistentRuntimeTests
{
    private static readonly string Cwd = Path.GetFullPath(".");
    [Fact]
    public void T2812MetadataMatchesUpstreamReplProvider()
    {
        var (runtime, _) = Host();

        Assert.Equal("repl", runtime.ProgramFormat);
        Assert.Equal("typescript", runtime.Language);
        Assert.Equal("process", runtime.Isolation);
        Assert.Equal(SandboxMode.DangerFullAccess, runtime.SandboxMode);
        Assert.Equal(new PtcRuntimeTimeout(120_000, 600_000), runtime.Timeout);
        Assert.StartsWith("The program contains TypeScript REPL statements;", runtime.ExecutionInstructions);
        Assert.Contains("Changing the session sandbox mode clears retained variables.", runtime.ExecutionInstructions);
        Assert.Contains("Await child-process completion before ending an evaluation;", runtime.ExecutionInstructions);
    }

    [Fact]
    public async Task T2813ResolveAppliesPolicyCwdAndTimeoutAndRefusesAfterDisposal()
    {
        var (runtime, _) = Host();

        var resolved = runtime.Resolve(Request("1", policy: Policy(SandboxMode.ReadOnly)));
        Assert.Equal(SandboxMode.ReadOnly, resolved.Request.SandboxPolicy?.Mode);
        Assert.Equal(Cwd, resolved.Cwd);
        Assert.Equal(120_000, resolved.TimeoutMs);

        Assert.Equal(42_000, runtime.Resolve(Request("1", timeoutMs: Optional<double?>.Of(42_000))).TimeoutMs);
        Assert.Equal(600_000, runtime.Resolve(Request("1", timeoutMs: Optional<double?>.Of(999_000))).TimeoutMs);
        Assert.Null(runtime.Resolve(Request("1", timeoutMs: Optional<double?>.Of(null))).TimeoutMs);
        Assert.Throws<InvalidOperationException>(() => runtime.Resolve(Request("1", cwd: "relative")));
        Assert.Throws<InvalidOperationException>(() => runtime.Resolve(Request("1", timeoutMs: Optional<double?>.Of(0))));

        await runtime.DisposeAsync();
        Assert.Throws<InvalidOperationException>(() => runtime.Resolve(Request("1")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => runtime.RunAsync(resolved));
    }

    [Fact]
    public async Task T2814RetainsOneKernelPerOwnerAcrossEvaluations()
    {
        var (runtime, factory) = Host();
        await using var _ = runtime;
        var owner = new object();

        var first = await runtime.RunAsync(runtime.Resolve(Request("let a = 1;", owner)));
        var second = await runtime.RunAsync(runtime.Resolve(Request("a + 1", owner)));

        Assert.Null(first.Error);
        Assert.Null(second.Error);
        Assert.Single(factory.Kernels);
        Assert.Equal(["let a = 1;", "a + 1"], factory.Kernels[0].Codes);
        Assert.Equal(0, factory.Kernels[0].DisposeCount);
    }

    [Fact]
    public async Task T2815IsolatesOwnersAndDropsOwnerlessKernels()
    {
        var (runtime, factory) = Host();
        await using var _ = runtime;
        var first = new object();
        var second = new object();

        await runtime.RunAsync(runtime.Resolve(Request("let a = 1;", first)));
        await runtime.RunAsync(runtime.Resolve(Request("let a = 2;", second)));
        await runtime.RunAsync(runtime.Resolve(Request("let t = 3;")));
        await runtime.RunAsync(runtime.Resolve(Request("typeof t")));

        Assert.Equal(4, factory.Kernels.Count);
        Assert.Equal(["let a = 1;"], factory.Kernels[0].Codes);
        Assert.Equal(["let a = 2;"], factory.Kernels[1].Codes);
        Assert.Equal(["let t = 3;"], factory.Kernels[2].Codes);
        Assert.Equal(["typeof t"], factory.Kernels[3].Codes);

        await runtime.ReleaseAsync(first);
        Assert.Equal(1, factory.Kernels[0].DisposeCount);
        Assert.Equal(0, factory.Kernels[1].DisposeCount);
        await runtime.RunAsync(runtime.Resolve(Request("a", second)));
        Assert.Equal(["let a = 2;", "a"], factory.Kernels[1].Codes);
    }

    [Fact]
    public async Task T2816ReleaseDisposesOwnerAndNextRunCreatesFreshKernel()
    {
        var (runtime, factory) = Host();
        await using var _ = runtime;
        var owner = new object();

        await runtime.RunAsync(runtime.Resolve(Request("let app = { ready: true };", owner)));
        await runtime.ReleaseAsync(owner);
        await runtime.ReleaseAsync(owner);

        Assert.Single(factory.Kernels);
        Assert.Equal(1, factory.Kernels[0].DisposeCount);
        Assert.True(factory.Kernels[0].Closed);

        await runtime.RunAsync(runtime.Resolve(Request("let app = { ready: true };", owner)));
        Assert.Equal(2, factory.Kernels.Count);
        Assert.Equal(["let app = { ready: true };"], factory.Kernels[1].Codes);
        Assert.Equal(1, factory.Kernels[0].DisposeCount);
    }

    [Fact]
    public async Task T2817RejectsOverlappingRunsForOneOwnerAndPermitsOtherOwners()
    {
        var (runtime, factory) = Host();
        await using var _ = runtime;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var proceed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blockFirst = true;
        factory.OnRun = async (_, _) =>
        {
            if (!blockFirst) return Ok(2);
            entered.TrySetResult();
            await proceed.Task;
            return Ok(1);
        };
        var owner = new object();

        var pending = runtime.RunAsync(runtime.Resolve(Request("await tools.value({})", owner)));
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

            var error = await Assert.ThrowsAsync<InvalidOperationException>(
                () => runtime.RunAsync(runtime.Resolve(Request("1", owner))).WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Contains("concurrent runs", error.Message);
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => runtime.RunAsync(runtime.Resolve(Request("const =", owner))).WaitAsync(TimeSpan.FromSeconds(5)));

            blockFirst = false;
            var other = await runtime.RunAsync(runtime.Resolve(Request("2", new object())))
                .WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Null(other.Error);
            Assert.Equal(2, factory.Kernels.Count);
        }
        finally
        {
            proceed.TrySetResult();
        }

        Assert.Null((await pending.WaitAsync(TimeSpan.FromSeconds(5))).Error);
    }

    [Fact]
    public async Task T2818RejectsRunWhileCleanupPending()
    {
        var (runtime, factory) = Host();
        await using var _ = runtime;
        var owner = new object();

        await runtime.RunAsync(runtime.Resolve(Request("let a = 1;", owner)));
        factory.Kernels[0].CleanupPending = true;

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => runtime.RunAsync(runtime.Resolve(Request("a", owner))));
        Assert.Contains("cleanup is incomplete", error.Message);
        Assert.Single(factory.Kernels);
    }

    [Fact]
    public async Task T2819RejectsPolicyChangeForRetainedOwner()
    {
        var (runtime, factory) = Host();
        await using var _ = runtime;
        var owner = new object();

        await runtime.RunAsync(runtime.Resolve(Request("let a = 1;", owner)));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => runtime.RunAsync(runtime.Resolve(Request("a", owner, policy: Policy(SandboxMode.ReadOnly)))));
        Assert.Contains("release the retained environment before changing its sandbox policy", error.Message);
        Assert.Single(factory.Kernels);

        var otherRoot = new SandboxExecutionPolicy(SandboxMode.DangerFullAccess, Path.GetFullPath("other"));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => runtime.RunAsync(runtime.Resolve(Request("a", owner, policy: otherRoot))));

        await runtime.ReleaseAsync(owner);
        Assert.Null((await runtime.RunAsync(
            runtime.Resolve(Request("2", owner, policy: Policy(SandboxMode.ReadOnly))))).Error);
        Assert.Equal(2, factory.Kernels.Count);
        Assert.Equal(SandboxMode.ReadOnly, factory.Kernels[1].Policy.Mode);
    }

    [Fact]
    public async Task T2820ReplacesClosedKernelOnNextRun()
    {
        var (runtime, factory) = Host();
        await using var _ = runtime;
        var owner = new object();

        await runtime.RunAsync(runtime.Resolve(Request("let a = 1;", owner)));
        factory.Kernels[0].MarkClosed();

        var result = await runtime.RunAsync(runtime.Resolve(Request("typeof a", owner)));
        Assert.Null(result.Error);
        Assert.Equal(2, factory.Kernels.Count);
        Assert.Equal(0, factory.Kernels[0].DisposeCount);
        await runtime.ReleaseAsync(owner);
        Assert.Equal(0, factory.Kernels[0].DisposeCount);
        Assert.Equal(1, factory.Kernels[1].DisposeCount);
    }

    [Fact]
    public async Task T2821DisposalDisposesAllKernelsAndClosesService()
    {
        var (runtime, factory) = Host();
        var first = new object();
        var second = new object();
        await runtime.RunAsync(runtime.Resolve(Request("let a = 1;", first)));
        await runtime.RunAsync(runtime.Resolve(Request("let b = 2;", second)));
        await runtime.RunAsync(runtime.Resolve(Request("let c = 3;")));

        await runtime.DisposeAsync();
        await runtime.DisposeAsync();

        Assert.Equal(3, factory.Kernels.Count);
        // 无归属者的临时内核在运行结束时已从跟踪集合摘除（上游 run() finally 的 kernels.delete）。
        Assert.Equal(1, factory.Kernels[0].DisposeCount);
        Assert.Equal(1, factory.Kernels[1].DisposeCount);
        Assert.Equal(0, factory.Kernels[2].DisposeCount);
        Assert.Throws<InvalidOperationException>(() => runtime.Resolve(Request("1")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => runtime.RunAsync(
            runtime.Resolve(Request("1", first))));
    }

    [Fact]
    public async Task T2822ValidatesBindingsAndStripProgramBeforeKernelCreation()
    {
        var (runtime, factory) = Host();
        await using var _ = runtime;
        var owner = new object();

        var reserved = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            runtime.RunAsync(runtime.Resolve(Request("1", owner, bindings:
                [new PtcBindingNamespace("console", new Dictionary<string, PtcBindingFunction>())]))));
        Assert.Contains("reserved", reserved.Message);
        Assert.Empty(factory.Kernels);

        var (stripRuntime, stripFactory) = Host(stripProgram: _ => throw new InvalidOperationException("bad syntax"));
        await using var __ = stripRuntime;
        var result = await stripRuntime.RunAsync(stripRuntime.Resolve(Request("const =", owner)));
        Assert.Equal(PtcFailureKind.Exception, result.Error?.Kind);
        Assert.Equal("bad syntax", result.Error?.Message);
        Assert.Empty(stripFactory.Kernels);
    }

    [Fact]
    public async Task T2823RunRequiresResolvedInputsAndRejectsInvalidTimeout()
    {
        var (runtime, factory) = Host();
        await using var _ = runtime;

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            runtime.RunAsync(new PtcRunSpec(Request("1"), Cwd, null)));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            runtime.RunAsync(new PtcRunSpec(Request("1", policy: Policy()), "relative", 1000)));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            runtime.RunAsync(new PtcRunSpec(Request("1", policy: Policy()), Cwd, 999_000)));
        Assert.Empty(factory.Kernels);
    }

    [Fact]
    public async Task T2877ParseOutputOverflowReservesOwnerUntilReleaseCompletes()
    {
        var disposeEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var (runtime, factory) = Host(
            config: new PtcNodeConfig
            {
                ExecutionMode = PtcExecutionMode.PersistentInMemory,
                MaxOutputBytes = 32,
            },
            stripProgram: program => program.Contains("trigger", StringComparison.Ordinal)
                ? throw new InvalidOperationException(new string('e', 100))
                : program);
        await using var scope = runtime;
        var owner = new object();

        var first = await runtime.RunAsync(runtime.Resolve(Request("ok", owner)))
            .WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Null(first.Error);
        Assert.Single(factory.Kernels);

        factory.Kernels[0].OnDispose = async () =>
        {
            disposeEntered.TrySetResult();
            await release.Task.ConfigureAwait(false);
        };

        try
        {
            var pending = runtime.RunAsync(runtime.Resolve(Request("trigger:return 1", owner)));
            await disposeEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var rejected = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await runtime.RunAsync(runtime.Resolve(Request("1", owner))).WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Contains("cleanup is incomplete", rejected.Message);
            Assert.Single(factory.Kernels);

            release.TrySetResult();
            var result = await pending.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(PtcFailureKind.OutputLimit, result.Error?.Kind);
            Assert.Equal(1, factory.Kernels[0].DisposeCount);
        }
        finally
        {
            // 失败提前退出时仍需放行 OnDispose，避免 await using 卸载等待未兑现的清理闸门。
            release.TrySetResult();
        }
    }

    [Fact]
    public async Task T2878ParseOutputOverflowReportsCleanupFailureWhenReleaseThrows()
    {
        var (runtime, factory) = Host(
            config: new PtcNodeConfig
            {
                ExecutionMode = PtcExecutionMode.PersistentInMemory,
                MaxOutputBytes = 256,
            },
            stripProgram: program => program.Contains("trigger", StringComparison.Ordinal)
                ? throw new InvalidOperationException(new string('e', 400))
                : program);
        await using var scope = runtime;
        var owner = new object();
        await runtime.RunAsync(runtime.Resolve(Request("ok", owner))).WaitAsync(TimeSpan.FromSeconds(5));
        var failures = 0;
        factory.Kernels[0].OnDispose = () => Interlocked.Increment(ref failures) == 1
            ? Task.FromException(new IOException("release cleanup failed"))
            : Task.CompletedTask;

        var result = await runtime.RunAsync(runtime.Resolve(Request("trigger:return 1", owner)))
            .WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PtcFailureKind.WorkerExit, result.Error?.Kind);
        Assert.Equal("managed process cleanup failed: release cleanup failed", result.Error?.Message);
        Assert.Equal(1, failures);
    }

    [Theory]
    [InlineData(38, PtcFailureKind.WorkerExit)]
    [InlineData(4, PtcFailureKind.OutputLimit)]
    public async Task T2977BoundsCleanupFailureDiagnosticAfterParseOutputOverflow(int maxOutputBytes, PtcFailureKind expectedKind)
    {
        // 上游 persistent-host.spec.ts:394：解析期溢出触发 release，清理失败诊断须按同一外层预算封顶。
        var (runtime, factory) = Host(
            config: new PtcNodeConfig
            {
                ExecutionMode = PtcExecutionMode.PersistentInMemory,
                MaxOutputBytes = maxOutputBytes,
            },
            stripProgram: program => program.Contains("return 1", StringComparison.Ordinal)
                ? throw new InvalidOperationException(new string('e', 100))
                : program);
        await using var scope = runtime;
        var owner = new object();
        var first = await runtime.RunAsync(runtime.Resolve(Request("ok", owner)))
            .WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Null(first.Error);
        Assert.Single(factory.Kernels);

        factory.Kernels[0].OnDispose = () => Task.FromException(new IOException("x"));

        var result = await runtime.RunAsync(runtime.Resolve(Request("return 1", owner)))
            .WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(expectedKind, result.Error?.Kind);
        if (expectedKind == PtcFailureKind.WorkerExit)
            Assert.Contains("cleanup failed: x", result.Error?.Message);
        Assert.True(PtcPersistentKernelControlTests.CombinedBytes(result) <= maxOutputBytes,
            $"budget {maxOutputBytes}: {PtcPersistentKernelControlTests.CombinedBytes(result)}");
        Assert.Equal(1, factory.Kernels[0].DisposeCount);

        var release = await Assert.ThrowsAsync<IOException>(() => runtime.ReleaseAsync(owner));
        Assert.Equal("x", release.Message);
        Assert.Equal(2, factory.Kernels[0].DisposeCount);
        // 放行测试收尾的 DisposeAsync，避免残留的失败钩子污染卸载。
        factory.Kernels[0].OnDispose = null;
    }

    [Fact]
    public async Task T2879ParseExceptionWithinBudgetLeavesOwnerRetained()
    {
        var (runtime, factory) = Host(
            config: new PtcNodeConfig
            {
                ExecutionMode = PtcExecutionMode.PersistentInMemory,
                MaxOutputBytes = 1024,
            },
            stripProgram: program => program.Contains("const =", StringComparison.Ordinal)
                ? throw new InvalidOperationException("bad syntax")
                : program);
        await using var scope = runtime;
        var owner = new object();
        await runtime.RunAsync(runtime.Resolve(Request("ok", owner))).WaitAsync(TimeSpan.FromSeconds(5));

        var result = await runtime.RunAsync(runtime.Resolve(Request("const =", owner)))
            .WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PtcFailureKind.Exception, result.Error?.Kind);
        Assert.Equal("bad syntax", result.Error?.Message);
        Assert.Equal(0, factory.Kernels[0].DisposeCount);

        var next = await runtime.RunAsync(runtime.Resolve(Request("1", owner)))
            .WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Null(next.Error);
        Assert.Single(factory.Kernels);
    }

    [Fact]
    public async Task T2953ProviderReloadWithAnotherExecutionModeClearsRetainedOwnerState()
    {
        // 上游 execution-mode.spec.ts:24：同一 Context 上重载 provider 切换执行模式后，
        // 同一归属者不再看到旧 provider 的 retained 状态。
        var ctx = new Context();
        var owner = new object();
        var firstFiber = ctx.Plugin(new Plugin((_, _) => Effect.None.Instance, name: "ptc-provider-reload"));
        var (memory, firstFactory) = Host(firstFiber.Ctx);
        try
        {
            var first = await memory.RunAsync(memory.Resolve(Request("let retained = 17;", owner)));
            Assert.Null(first.Error);
            Assert.Equal("repl", memory.ProgramFormat);
            Assert.Equal(SandboxMode.DangerFullAccess, memory.SandboxMode);
            Assert.Equal(["let retained = 17;"], Assert.Single(firstFactory.Kernels).Codes);
            await memory.DisposeAsync();
            Assert.Equal(1, firstFactory.Kernels[0].DisposeCount);
            Assert.Throws<InvalidOperationException>(() => memory.Resolve(Request("typeof retained", owner)));
        }
        finally
        {
            await memory.DisposeAsync();
            await firstFiber.DisposeAsync();
        }

        var secondFiber = ctx.Plugin(new Plugin((_, _) => Effect.None.Instance, name: "ptc-provider-reload"));
        var executor = new RecordingExecutor();
        var perCall = new NodePtcRuntime(secondFiber.Ctx, new NodePtcRuntimeOptions(
            new PtcNodeConfig { ExecutionMode = PtcExecutionMode.PerCall },
            new PtcLaunchConfig.Embedded("ptc-fake-host"),
            SandboxMode.DangerFullAccess,
            Cwd,
            new NoWaitProcesses(),
            executor));
        try
        {
            var result = await perCall.RunAsync(perCall.Resolve(Request("return typeof retained;", owner)));
            Assert.Null(result.Error);
            Assert.Equal("function-body", perCall.ProgramFormat);
            Assert.Equal(SandboxMode.DangerFullAccess, perCall.SandboxMode);
            Assert.Equal(["return typeof retained;"], executor.Codes);
        }
        finally
        {
            await perCall.DisposeAsync();
            await secondFiber.DisposeAsync();
        }

        var thirdFiber = ctx.Plugin(new Plugin((_, _) => Effect.None.Instance, name: "ptc-provider-reload"));
        var (resumed, secondFactory) = Host(thirdFiber.Ctx);
        try
        {
            var renewed = await resumed.RunAsync(resumed.Resolve(Request("typeof retained", owner)));
            Assert.Null(renewed.Error);
            Assert.Equal("repl", resumed.ProgramFormat);
            Assert.Equal(["typeof retained"], Assert.Single(secondFactory.Kernels).Codes);
            Assert.NotSame(firstFactory.Kernels[0], secondFactory.Kernels[0]);
        }
        finally
        {
            await resumed.DisposeAsync();
            await thirdFiber.DisposeAsync();
        }
    }

    [Theory]
    [InlineData(@"C:\work", true)]
    [InlineData(@"\\server\share\work", true)]
    [InlineData(@"\remote\work", true)]
    [InlineData("/unix/work", true)]
    [InlineData("work", false)]
    [InlineData("C:work", false)]
    public void T3019PersistentResolveValidatesCwdWithNodeIsAbsoluteSemantics(string cwd, bool accepted)
    {
        if (!OperatingSystem.IsWindows() && (cwd.StartsWith("C:", StringComparison.Ordinal) || cwd.StartsWith('\\')))
        {
            return;
        }

        var (runtime, _) = Host();
        if (accepted)
        {
            Assert.Equal(cwd, runtime.Resolve(Request("1", cwd: cwd)).Cwd);
        }
        else
        {
            Assert.Contains("cwd must be absolute",
                Assert.Throws<InvalidOperationException>(() => runtime.Resolve(Request("1", cwd: cwd))).Message!);
        }
    }

    [Theory]
    [InlineData("C:work", true)]
    [InlineData(@"\remote\work", false)]
    public async Task T3021PersistentRunRejectsDriveRelativeCwdAndAcceptsRootRelative(string cwd, bool rejected)
    {
        if (!OperatingSystem.IsWindows() && cwd.StartsWith('\\'))
        {
            return;
        }

        var (runtime, factory) = Host();
        await using var _ = runtime;
        string? seenCwd = null;
        factory.OnRun = (_, spec) =>
        {
            seenCwd = spec.Cwd;
            return Task.FromResult(Ok(1));
        };
        var spec = new PtcRunSpec(
            Request("1", policy: new SandboxExecutionPolicy(SandboxMode.DangerFullAccess, cwd), cwd: cwd),
            cwd, 1_000);
        if (rejected)
        {
            Assert.Contains("run requires resolved inputs",
                (await Assert.ThrowsAsync<InvalidOperationException>(() => runtime.RunAsync(spec))).Message);
            Assert.Empty(factory.Kernels);
        }
        else
        {
            await runtime.RunAsync(spec);
            Assert.Equal(cwd, seenCwd);
        }
    }

    private static (PtcPersistentRuntime Runtime, FakeKernelFactory Factory) Host(
        Context? ctx = null,
        Func<string, string>? stripProgram = null,
        PtcNodeConfig? config = null)
    {
        var factory = new FakeKernelFactory();
        var runtime = new PtcPersistentRuntime(
            ctx ?? new Context(),
            new PtcPersistentRuntimeOptions(
                config ?? new PtcNodeConfig { ExecutionMode = PtcExecutionMode.PersistentInMemory },
                SandboxMode.DangerFullAccess,
                Cwd,
                new NoWaitProcesses(),
                factory,
                stripProgram));
        return (runtime, factory);
    }

    private static PtcRunResult Ok(int value) => new([], JsonValue.Create(value));

    private static PtcRunRequest Request(
        string program,
        object? owner = null,
        IReadOnlyList<PtcBindingNamespace>? bindings = null,
        SandboxExecutionPolicy? policy = null,
        string? cwd = null,
        Optional<double?> timeoutMs = default) =>
        new(program, bindings ?? [], owner, cwd, timeoutMs, policy);

    private static SandboxExecutionPolicy Policy(SandboxMode mode = SandboxMode.DangerFullAccess) =>
        new(mode, Cwd);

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

        public bool Busy { get; private set; }

        public bool CleanupPending { get; set; }

        public List<string> Codes { get; } = [];

        public int DisposeCount { get; private set; }

        public Func<Task>? OnDispose { get; set; }

        public void MarkClosed() => Closed = true;

        public void AssertIdle()
        {
            if (Busy) throw new InvalidOperationException("persistent PTC does not accept concurrent runs for one state owner");
            if (CleanupPending) throw new InvalidOperationException("persistent PTC environment cleanup is incomplete; release the owner before running another program");
        }

        public async Task<PtcRunResult> RunAsync(
            PtcRunSpec spec,
            IReadOnlyDictionary<string, PtcBindingNamespace> bindings,
            string code)
        {
            Codes.Add(code);
            Busy = true;
            try
            {
                return onRun is null ? Ok(Codes.Count) : await onRun(this, spec).ConfigureAwait(false);
            }
            finally
            {
                Busy = false;
            }
        }

        public async Task DisposeAsync()
        {
            CleanupPending = true;
            Closed = true;
            DisposeCount++;
            try
            {
                if (OnDispose is not null) await OnDispose().ConfigureAwait(false);
            }
            finally
            {
                CleanupPending = false;
            }
        }
    }

    private sealed class NoWaitProcesses : IPtcPolicyProcesses
    {
        public Action Register(SandboxExecutionPolicy policy, Func<Task> release) => () => { };

        public Task WaitAsync(SessionId? sessionId) => Task.CompletedTask;
    }

    private sealed class RecordingExecutor : IPtcProgramExecutor
    {
        public List<string> Codes { get; } = [];

        public Task<PtcRunResult> ExecuteAsync(PtcHostExecutionOptions options)
        {
            Codes.Add(((PtcJsonString)options.BootData.Entries["code"]).Value);
            return Task.FromResult(new PtcRunResult([], JsonValue.Create("undefined")));
        }
    }
}
