namespace Dsh.Tools.Tests;

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using Dsh.Cordis;
using Dsh.Cosmokit;
using Dsh.Infra;
using Dsh.Ptc.Runtime;
using Dsh.Sandbox;
using Dsh.Session;

/// <summary>
/// §1161 C313 真实 Node 单次进程判据：以真 <c>node</c> 启动上游已构建的
/// <c>process.js</c>（每次调用全新进程），验证可擦除 TypeScript、目录与环境、
/// 绑定值与类型化拒绝、原生 stdout/stderr、程序失败、无序输出拒绝与输出上限。
/// </summary>
public sealed class PtcRealNodeProgramTests
{
    private static readonly string Cwd = Path.GetFullPath(".");

    [Fact]
    public async Task T2924RealNodeProgramRunsErasableTypeScriptInResolvedDirectoryWithEmptyEnvironment()
    {
        var root = Path.Combine(Path.GetTempPath(), "dsh-ptc-program-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var runtime = Runtime(root: root);
            var result = await RunAsync(runtime, root,
                "const n: number = 6; console.log(\"ready\"); return { n: n * 7, cwd: process.cwd(), env: { ...process.env } };")
                .WaitAsync(TimeSpan.FromSeconds(30));

            Assert.Null(result.Error);
            Assert.Equal(["ready"], result.Logs);
            Assert.Equal(Dsh.Session.SandboxMode.DangerFullAccess, result.Sandbox?.Mode);
            Assert.False(result.Sandbox?.Denied ?? true);
            var value = Assert.IsType<JsonObject>(result.Value);
            Assert.Equal(42, value["n"]!.GetValue<int>());
            Assert.True(
                string.Equals(Path.GetFullPath(value["cwd"]!.GetValue<string>()), root, StringComparison.OrdinalIgnoreCase),
                $"expected cwd {root}, got {value["cwd"]}");
            Assert.Empty(Assert.IsType<JsonObject>(value["env"]));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task T2925RealNodeProgramReturnsBindingValuesAndPreservesTypedRejection()
    {
        var bindings = new[]
        {
            new PtcBindingNamespace(
                "tools",
                new Dictionary<string, PtcBindingFunction>(StringComparer.Ordinal)
                {
                    ["echo"] = args => Task.FromResult<JsonNode?>(args?.DeepClone()),
                    ["fail"] = _ => Task.FromException<JsonNode?>(new InvalidOperationException("denied")),
                },
                new PtcBindingErrorClass("ToolCallError", "toolName")),
        };
        await using var runtime = Runtime();
        var result = await RunAsync(runtime, Cwd,
            "const value = await tools.echo({ n: 42 }); let rejected; try { await tools.fail({}) } catch (e) { rejected = [e instanceof ToolCallError, e.name, e.toolName, e.message]; } return {value,rejected};",
            bindings).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Null(result.Error);
        var value = Assert.IsType<JsonObject>(result.Value);
        Assert.Equal(42, value["value"]?["n"]?.GetValue<int>());
        var rejected = Assert.IsType<JsonArray>(value["rejected"]);
        Assert.Equal(4, rejected.Count);
        Assert.True(rejected[0]!.GetValue<bool>());
        Assert.Equal("ToolCallError", rejected[1]!.GetValue<string>());
        Assert.Equal("fail", rejected[2]!.GetValue<string>());
        Assert.Equal("denied", rejected[3]!.GetValue<string>());
    }

    [Fact]
    public async Task T2926RealNodeProgramKeepsRawNativeStdoutAndStderrSeparateFromControlFrames()
    {
        await using var runtime = Runtime();
        var result = await RunAsync(runtime, Cwd,
            "const fs = await import(\"node:fs\"); fs.writeSync(1,\"native-out你好\"); fs.writeSync(2,\"native-err🙂\"); return 42;")
            .WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Null(result.Error);
        Assert.Equal(42, result.Value?.GetValue<int>());
        var logs = string.Concat(result.Logs);
        Assert.Contains("native-out你好", logs, StringComparison.Ordinal);
        Assert.Contains("native-err🙂", logs, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("throw new Error(\"broken\")")]
    [InlineData("enum E { A }")]
    public async Task T2927RealNodeProgramReportsFailureForThrownErrorAndNonErasableSyntax(string program)
    {
        await using var runtime = Runtime();
        var result = await RunAsync(runtime, Cwd, program).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(PtcFailureKind.Exception, result.Error?.Kind);
    }

    [Fact]
    public async Task T2928RealNodeProgramRejectsLossyProgramOutput()
    {
        await using var runtime = Runtime();
        var result = await RunAsync(runtime, Cwd, "return { value: undefined }").WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(PtcFailureKind.InvalidOutput, result.Error?.Kind);
    }

    [Fact]
    public async Task T2929RealNodeProgramEnforcesCombinedOutputCap()
    {
        await using var runtime = Runtime(new PtcNodeConfig
        {
            MaxOutputBytes = 80,
            MaxMessageBytes = 1024 * 1024,
            MaxPendingCalls = 8,
            GraceMs = 500,
            TimeoutMs = 15_000,
            MaxTimeoutMs = 60_000,
        });
        var result = await RunAsync(runtime, Cwd, "console.log(\"x\".repeat(500)); return 42;")
            .WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(PtcFailureKind.OutputLimit, result.Error?.Kind);
        var bytes = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(result.Logs)) +
                    Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(result.Error!.Message));
        Assert.True(bytes <= 80, $"expected bounded diagnostics <= 80 bytes, got {bytes}");
    }

    [Fact]
    public async Task T2933RealNodeProgramUsesDefaultDeadlineAndCapsExplicitRequests()
    {
        await using var runtime = Runtime(new PtcNodeConfig());
        Assert.Equal(120_000, runtime.Timeout.DefaultMs);
        Assert.Equal(600_000, runtime.Timeout.MaxMs);
        Assert.Contains("body of an async TypeScript function", runtime.ExecutionInstructions);
        Assert.Equal(120_000, runtime.Resolve(ProgramRequest("")).TimeoutMs);
        Assert.Equal(600_000, runtime.Resolve(ProgramRequest("", timeoutMs: Optional<double?>.Of(900_000d))).TimeoutMs);
        Assert.Null(runtime.Resolve(ProgramRequest("", timeoutMs: Optional<double?>.Of(null))).TimeoutMs);
        foreach (var bad in new[] { 0d, -1d, double.NaN, double.PositiveInfinity })
        {
            Assert.Throws<InvalidOperationException>(() =>
                runtime.Resolve(ProgramRequest("", timeoutMs: Optional<double?>.Of(bad))));
        }

        var unresolved = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            runtime.RunAsync(new PtcRunSpec(
                new PtcRunRequest("42", [], null, null, default, null), Cwd, null)));
        Assert.Contains("sandbox policy", unresolved.Message);
    }

    [Fact]
    public async Task T2934RealNodeProgramAdvertisesCappedDefaultWhenDeploymentMaximumIsLower()
    {
        await using var runtime = Runtime(new PtcNodeConfig
        {
            TimeoutMs = 2000,
            MaxTimeoutMs = 1000,
            MaxOutputBytes = 64 * 1024,
            MaxMessageBytes = 1024 * 1024,
            MaxPendingCalls = 8,
            GraceMs = 500,
        });
        Assert.Equal(1000, runtime.Timeout.DefaultMs);
        Assert.Equal(1000, runtime.Timeout.MaxMs);
        Assert.Equal(1000, runtime.Resolve(ProgramRequest("")).TimeoutMs);
    }

    [Theory]
    [InlineData("for (;;) {}")]
    [InlineData("await new Promise(() => {})")]
    public async Task T2935RealNodeProgramEndsUnfinishedProgramAtElapsedDeadline(string program)
    {
        await using var runtime = Runtime(new PtcNodeConfig
        {
            TimeoutMs = 600,
            GraceMs = 50,
            MaxOutputBytes = 64 * 1024,
            MaxMessageBytes = 1024 * 1024,
            MaxPendingCalls = 8,
            MaxTimeoutMs = 60_000,
        });
        var result = await RunAsync(runtime, Cwd, program).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(PtcFailureKind.Timeout, result.Error?.Kind);
    }

    [Fact]
    public async Task T2936RealNodeProgramRetainsConsoleOutputBeforeNonYieldingProgram()
    {
        await using var runtime = Runtime(new PtcNodeConfig
        {
            TimeoutMs = 1000,
            GraceMs = 50,
            MaxOutputBytes = 64 * 1024,
            MaxMessageBytes = 1024 * 1024,
            MaxPendingCalls = 8,
            MaxTimeoutMs = 60_000,
        });
        var result = await RunAsync(runtime, Cwd, "console.log(\"before hot loop\"); for (;;) {}")
            .WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(PtcFailureKind.Timeout, result.Error?.Kind);
        Assert.Equal(["before hot loop"], result.Logs);
    }

    [Fact]
    public async Task T2937RealNodeProgramDoesNotPauseDeadlineWhileBindingIsPending()
    {
        var bindings = new[]
        {
            new PtcBindingNamespace("tools", new Dictionary<string, PtcBindingFunction>(StringComparer.Ordinal)
            {
                ["wait"] = _ => new TaskCompletionSource<JsonNode?>().Task,
            }),
        };
        await using var runtime = Runtime(new PtcNodeConfig
        {
            TimeoutMs = 1000,
            GraceMs = 50,
            MaxOutputBytes = 64 * 1024,
            MaxMessageBytes = 1024 * 1024,
            MaxPendingCalls = 8,
            MaxTimeoutMs = 60_000,
        });
        var result = await RunAsync(runtime, Cwd, "void tools.wait({}); for (;;) {}", bindings)
            .WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(PtcFailureKind.Timeout, result.Error?.Kind);
    }

    [Fact]
    public async Task T2940RealNodeProgramAppliesConfiguredV8OldGenerationCeiling()
    {
        var limits = new List<double>();
        foreach (var mb in new[] { 32, 64 })
        {
            await using var runtime = Runtime(new PtcNodeConfig
            {
                MaxOldGenerationSizeMb = mb,
                MaxOutputBytes = 64 * 1024,
                MaxMessageBytes = 1024 * 1024,
                MaxPendingCalls = 8,
                GraceMs = 500,
                TimeoutMs = 15_000,
                MaxTimeoutMs = 60_000,
            });
            var result = await RunAsync(runtime, Cwd,
                "return (await import(\"node:v8\")).getHeapStatistics().heap_size_limit;")
                .WaitAsync(TimeSpan.FromSeconds(30));

            Assert.Null(result.Error);
            limits.Add(Assert.IsAssignableFrom<JsonValue>(result.Value).GetValue<double>());
        }

        Assert.Equal(32 * 1024 * 1024, limits[1] - limits[0]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task T2941RealNodeProgramDisposesActiveProgramAndRejectsLaterExecution(bool explicitNullTimeout)
    {
        var ctx = new Context();
        await using var runtime = CreateRuntime(ctx);
        var timeout = explicitNullTimeout ? Optional<double?>.Of(null) : default;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var bindings = new[]
        {
            new PtcBindingNamespace("tools", new Dictionary<string, PtcBindingFunction>(StringComparer.Ordinal)
            {
                ["enter"] = _ =>
                {
                    entered.TrySetResult();
                    return Task.FromResult<JsonNode?>(null);
                },
            }),
        };
        var spec = runtime.Resolve(ProgramRequest("", timeoutMs: timeout));
        var active = runtime.RunAsync(runtime.Resolve(ProgramRequest(
            "await tools.enter({}); await new Promise(() => {})", bindings, timeoutMs: timeout)));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(20));

        await ctx.Fiber.DisposeAsync();
        var disposed = await active.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(PtcFailureKind.Abort, disposed.Error?.Kind);
        await Assert.ThrowsAsync<InvalidOperationException>(() => runtime.RunAsync(spec));
        Assert.Throws<InvalidOperationException>(() => runtime.Resolve(ProgramRequest("")));
        Assert.Equal("process", runtime.Isolation);
    }

    [Fact]
    public async Task T2943RealNodeProgramPreservesEmptyConsoleEntries()
    {
        await using var runtime = Runtime(new PtcNodeConfig
        {
            MaxOutputBytes = 100,
            MaxMessageBytes = 1024 * 1024,
            MaxPendingCalls = 8,
            GraceMs = 500,
            TimeoutMs = 15_000,
            MaxTimeoutMs = 60_000,
        });
        var result = await RunAsync(runtime, Cwd,
            "console.log(\"a\"); console.log(\"\"); console.log(\"b\")").WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Null(result.Error);
        Assert.Equal(["a", "", "b"], result.Logs);
    }

    [Fact]
    public async Task T2944RealNodeProgramBoundsNativeOutputOverflow()
    {
        await using var runtime = Runtime(new PtcNodeConfig
        {
            MaxOutputBytes = 100,
            MaxMessageBytes = 1024 * 1024,
            MaxPendingCalls = 8,
            GraceMs = 500,
            TimeoutMs = 15_000,
            MaxTimeoutMs = 60_000,
        });
        var result = await RunAsync(runtime, Cwd,
            "const fs=await import(\"node:fs\"); fs.writeSync(1,\"HEAD-\"+\"x\".repeat(100000));")
            .WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(PtcFailureKind.OutputLimit, result.Error?.Kind);
        Assert.Contains("HEAD-", string.Concat(result.Logs), StringComparison.Ordinal);
        var bytes = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(result.Logs)) +
                    Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(result.Error!.Message));
        Assert.True(bytes <= 100, $"expected bounded diagnostics <= 100 bytes, got {bytes}");
    }

    [Theory]
    [InlineData(SandboxMode.ReadOnly)]
    [InlineData(SandboxMode.WorkspaceWrite)]
    public async Task T2945RealNodeProgramRequiresOsConfinementBackendForRestrictedModes(SandboxMode mode)
    {
        // 上游 runtime.spec.ts:245/:260/:270 为 skipIf(!sandboxUsable)（:260 另跳过 win32）；
        // 本仓未接 OS 沙箱后端时受限模式必须 fail-closed，不能静默以 danger-full-access 执行。
        await using var runtime = Runtime();
        await Assert.ThrowsAsync<SandboxUnavailableError>(async () =>
            await RunAsync(runtime, Cwd, "return 1", policy: new SandboxExecutionPolicy(mode, Cwd)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task T2949RealNodeProgramCancelEndsActiveProgramAndClosesManagedProcess(bool explicitNullTimeout)
    {
        // 上游 runtime.spec.ts:168：取消在跑程序（默认死线或显式 null 死线）报 abort 并关闭受管进程。
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var bindings = new[]
        {
            new PtcBindingNamespace(
                "tools",
                new Dictionary<string, PtcBindingFunction>(StringComparer.Ordinal)
                {
                    ["enter"] = _ => { entered.TrySetResult(); return Task.FromResult<JsonNode?>(null); },
                }),
        };
        await using var runtime = Runtime();
        var controller = new AbortController();
        var request = new PtcRunRequest(
            "void tools.enter({}); for (;;) {}",
            bindings,
            null,
            null,
            explicitNullTimeout ? Optional<double?>.Of(null) : default,
            new SandboxExecutionPolicy(Dsh.Session.SandboxMode.DangerFullAccess, Cwd),
            controller.Signal);
        var active = runtime.RunAsync(runtime.Resolve(request));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.True(controller.Abort("stop"));

        var result = await active.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(PtcFailureKind.Abort, result.Error?.Kind);
        Assert.Equal("stop", result.Error?.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task T2950RealNodeProgramStartsFreshStateForEachCallInPerCallMode(bool explicitPerCall)
    {
        // 上游 execution-mode.spec.ts:5：默认或显式 per-call 配置下每次调用全新状态，
        // 元数据为 function-body / danger-full-access，保留变量不跨调用。
        var config = explicitPerCall
            ? new PtcNodeConfig
            {
                ExecutionMode = PtcExecutionMode.PerCall,
                MaxOutputBytes = 64 * 1024,
                MaxMessageBytes = 1024 * 1024,
                MaxPendingCalls = 8,
                GraceMs = 500,
                TimeoutMs = 15_000,
                MaxTimeoutMs = 60_000,
            }
            : new PtcNodeConfig
            {
                MaxOutputBytes = 64 * 1024,
                MaxMessageBytes = 1024 * 1024,
                MaxPendingCalls = 8,
                GraceMs = 500,
                TimeoutMs = 15_000,
                MaxTimeoutMs = 60_000,
            };
        await using var runtime = Runtime(config);
        var stateOwner = new object();
        var first = await runtime.RunAsync(runtime.Resolve(
                ProgramRequest("globalThis.retained = 17; return retained;") with { StateOwner = stateOwner }))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(first.Error);
        Assert.Equal(17, first.Value!.GetValue<int>());
        var second = await runtime.RunAsync(runtime.Resolve(
                ProgramRequest("return typeof retained;") with { StateOwner = stateOwner }))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(second.Error);
        Assert.Equal("undefined", second.Value!.GetValue<string>());
        Assert.Equal("function-body", runtime.ProgramFormat);
        Assert.Equal(Dsh.Session.SandboxMode.DangerFullAccess, runtime.SandboxMode);
        await runtime.ReleaseAsync(stateOwner);
    }

    [Theory]
    [InlineData(PtcExecutionMode.PerCall)]
    [InlineData(PtcExecutionMode.PersistentInMemory)]
    public async Task T2952RuntimeResolvesOmittedCwdFromConfiguredWorkspace(PtcExecutionMode mode)
    {
        // 上游 execution-mode.spec.ts:42：省略 cwd 时从配置的 workspace 解析，显式 cwd 优先。
        var root = Path.Combine(Path.GetTempPath(), "dsh-ptc-workspace-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var ctx = new Context();
            var persistent = mode == PtcExecutionMode.PersistentInMemory;
            var host = PtcRealNodeProvider.CreateHostRuntime(persistent: persistent);
            var config = new PtcNodeConfig { ExecutionMode = mode };
            PtcRuntime runtime = persistent
                ? PtcPersistentRuntime.CreateHosted(ctx, host, new FakeProcesses(), root, config)
                : NodePtcRuntime.CreateHosted(ctx, host, new FakeProcesses(), root, config);
            try
            {
                var request = new PtcRunRequest("", [], null, null, default, null);
                var resolved = runtime.Resolve(request);
                Assert.Equal(root, resolved.Cwd);
                Assert.Equal(root, resolved.Request.SandboxPolicy!.WorkspaceRoot);
                Assert.Equal(120_000, resolved.TimeoutMs);

                var explicitCwd = runtime.Resolve(request with { Cwd = Cwd });
                Assert.Equal(Cwd, explicitCwd.Cwd);
            }
            finally
            {
                if (runtime is NodePtcRuntime perCall) await perCall.DisposeAsync();
                else await ((PtcPersistentRuntime)runtime).DisposeAsync();
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static PtcRunRequest ProgramRequest(
        string program,
        IReadOnlyList<PtcBindingNamespace>? bindings = null,
        Optional<double?> timeoutMs = default,
        SandboxExecutionPolicy? policy = null,
        string? root = null) =>
        new(program, bindings ?? [], null, null, timeoutMs,
            policy ?? new SandboxExecutionPolicy(Dsh.Session.SandboxMode.DangerFullAccess, root ?? Cwd));

    private static NodePtcRuntime Runtime(PtcNodeConfig? config = null, string? root = null) =>
        CreateRuntime(new Context(), config, root);

    private static NodePtcRuntime CreateRuntime(Context ctx, PtcNodeConfig? config = null, string? root = null) =>
        NodePtcRuntime.CreateHosted(
            ctx,
            PtcRealNodeProvider.CreateHostRuntime(persistent: false),
            new FakeProcesses(),
            root ?? Cwd,
            config ?? new PtcNodeConfig
            {
                MaxOutputBytes = 64 * 1024,
                MaxMessageBytes = 1024 * 1024,
                MaxPendingCalls = 8,
                GraceMs = 500,
                TimeoutMs = 15_000,
                MaxTimeoutMs = 60_000,
            },
            Dsh.Session.SandboxMode.DangerFullAccess);

    private static Task<PtcRunResult> RunAsync(
        NodePtcRuntime runtime,
        string root,
        string program,
        IReadOnlyList<PtcBindingNamespace>? bindings = null,
        SandboxExecutionPolicy? policy = null) =>
        runtime.RunAsync(runtime.Resolve(new PtcRunRequest(
            program,
            bindings ?? [],
            null,
            null,
            default,
            policy ?? new SandboxExecutionPolicy(Dsh.Session.SandboxMode.DangerFullAccess, root))));

    private sealed class FakeProcesses : IPtcPolicyProcesses
    {
        public Action Register(SandboxExecutionPolicy policy, Func<Task> release) => () => { };

        public Task WaitAsync(SessionId? sessionId) => Task.CompletedTask;
    }
}
